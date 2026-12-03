using EasyStock.Api.Authorization;
using EasyStock.Application.UseCases.Operacao.Deck;
using Swashbuckle.AspNetCore.Annotations;

namespace EasyStock.Api.Controllers;

public sealed record CriarDeckMensagemRequest(string? Origem, string? Titulo, string? Texto, string? Nivel,
    string[]? Opcoes, int? ExpiraEmMinutos, string? ChaveIdempotencia);

public sealed record ResponderDeckMensagemRequest(string? Opcao);

public sealed record DeckMensagemCriadaResponse(Guid Id);

/// <summary>
/// Mensagens do deck (#3612): um agente de IA cria (até 3 opções), o deck lista, marca entrega e responde, e quem
/// enviou consulta. Duas chaves no header <c>X-Painel-Deck-Api-Key</c>: a do deck (lista, entrega, resposta) e a de
/// envio (cria e consulta). A empresa vem da configuração da chave, nunca da query. Nada aqui executa ação no sistema.
/// </summary>
[SwaggerTag("Mensagens do deck")]
[ApiController]
[Route("api/painel/deck/mensagens")]
public sealed class DeckMensagensController(DeckMensagemService mensagens, ICurrentUserAccessor currentUser) : EasyStockControllerBase
{
    [SwaggerOperation(Summary = "Create a deck message (send key): up to 3 options, 201 with the id; same chaveIdempotencia returns the same id")]
    [HttpPost]
    [Authorize(Policy = PainelDeckApiKeyAuthHandler.PolicyEnvio)]
    public async Task<IActionResult> Criar([FromBody] CriarDeckMensagemRequest? request, CancellationToken ct)
    {
        if (request is null) return DataBadRequest("Corpo obrigatório.");
        var r = await mensagens.CriarAsync(currentUser.EmpresaId,
            new CriarDeckMensagemInput(request.Origem, request.Titulo, request.Texto, request.Nivel, request.Opcoes,
                request.ExpiraEmMinutos, request.ChaveIdempotencia), ct);
        return r.Tipo switch
        {
            DeckResultadoTipo.Criada => DataCreated($"api/painel/deck/mensagens/{r.Valor}", new DeckMensagemCriadaResponse(r.Valor)),
            DeckResultadoTipo.Ok => DataOk(new DeckMensagemCriadaResponse(r.Valor)),
            _ => Falha(r.Tipo, r.Mensagem),
        };
    }

    [SwaggerOperation(Summary = "List open deck messages (deck key): pending and delivered, oldest first, up to 50")]
    [HttpGet]
    [Authorize(Policy = PainelDeckApiKeyAuthHandler.Policy)]
    public async Task<IActionResult> Listar(CancellationToken ct) =>
        DataOk(await mensagens.ListarAsync(currentUser.EmpresaId, ct));

    [SwaggerOperation(Summary = "State of one message (either key): pendente, entregue, respondida or expirada")]
    [HttpGet("{id:guid}")]
    [Authorize(Policy = PainelDeckApiKeyAuthHandler.PolicyConsulta)]
    public async Task<IActionResult> Obter(Guid id, CancellationToken ct) =>
        Resposta(await mensagens.ObterAsync(currentUser.EmpresaId, id, ct));

    [SwaggerOperation(Summary = "Mark a message as shown on the deck (deck key); idempotent, 410 when expired")]
    [HttpPost("{id:guid}/entrega")]
    [Authorize(Policy = PainelDeckApiKeyAuthHandler.Policy)]
    public async Task<IActionResult> Entregar(Guid id, CancellationToken ct) =>
        Resposta(await mensagens.EntregarAsync(currentUser.EmpresaId, id, ct));

    [SwaggerOperation(Summary = "Answer with one of the sent options (deck key); no options means just seen. 409 if already answered, 410 if expired")]
    [HttpPost("{id:guid}/resposta")]
    [Authorize(Policy = PainelDeckApiKeyAuthHandler.Policy)]
    public async Task<IActionResult> Responder(Guid id,
        [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] ResponderDeckMensagemRequest? request,
        CancellationToken ct) =>
        Resposta(await mensagens.ResponderAsync(currentUser.EmpresaId, id, request?.Opcao, ct));

    private IActionResult Resposta(DeckResultado<DeckMensagemDto> r) =>
        r.Sucesso ? DataOk(r.Valor!) : Falha(r.Tipo, r.Mensagem);

    private IActionResult Falha(DeckResultadoTipo tipo, string? mensagem) => tipo switch
    {
        DeckResultadoTipo.NaoEncontrada => DataNotFound(mensagem ?? "Mensagem não encontrada."),
        DeckResultadoTipo.Invalida => DataBadRequest(mensagem ?? "Pedido inválido."),
        DeckResultadoTipo.Conflito => DataConflict(mensagem ?? "Conflito."),
        DeckResultadoTipo.Vencida => StatusCode(StatusCodes.Status410Gone,
            new ApiErrorResponse(new ApiError("GONE", mensagem ?? "A mensagem venceu.", null, null))),
        _ => StatusCode(StatusCodes.Status429TooManyRequests,
            new ApiErrorResponse(new ApiError("TOO_MANY_REQUESTS", mensagem ?? "Limite de mensagens abertas.", null, null))),
    };
}
