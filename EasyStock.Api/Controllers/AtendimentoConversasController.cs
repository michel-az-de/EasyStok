using EasyStock.Api.Authentication;
using EasyStock.Application.Ports.Output.Atendimento;
using Microsoft.Extensions.Caching.Memory;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Services.Atendimento.Audio;
using EasyStock.Application.UseCases.Atendimento;
using EasyStock.Application.UseCases.Atendimento.Assistente;
using EasyStock.Application.UseCases.Atendimento.ClienteDaConversa;
using EasyStock.Application.UseCases.Atendimento.Inbox;
using EasyStock.Application.UseCases.Atendimento.Reenvio;
using EasyStock.Application.UseCases.ClienteCrm;
using EasyStock.Application.UseCases.Cliente.Dossie;
using EasyStock.Application.UseCases.Common;
using EasyStock.Domain.Enums.Atendimento;
using Swashbuckle.AspNetCore.Annotations;

namespace EasyStock.Api.Controllers;

/// <summary>
/// API da inbox do console de atendimento (S07, ADR-0050): a dona lê, responde, assume e encerra conversas. A tela é do console novo (outro repositório); aqui só a API.
/// Ações que mexem na conversa exigem <see cref="Permissao.AtenderConversas"/> (S41); ler basta a policy.
/// </summary>
[SwaggerTag("Attendance inbox (console)")]
[ApiController]
[Route("api/atendimento/conversas")]
[Authorize(Policy = "Operador")]
public class AtendimentoConversasController(
    ListarConversasAtendimentoUseCase listarUseCase,
    ListarMensagensConversaUseCase listarMensagensUseCase,
    EnviarMensagemConsoleUseCase enviarUseCase,
    ReenviarMensagemUseCase reenviarUseCase,
    ListarNaoEntreguesUseCase naoEntreguesUseCase,
    GerenciarConversaAtendimentoUseCase gerenciarUseCase,
    TransferirConversaUseCase transferirUseCase,
    ObterDossieClienteUseCase dossieUseCase,
    GerarLinkCardapioConversaUseCase linkCardapioUseCase,
    ICurrentUserAccessor currentUser) : EasyStockControllerBase
{
    private const int TamanhoMaximoImagem = 6 * 1024 * 1024;

    /// <summary>Limite de áudio da Cloud API (#1444) mais folga para o envelope do multipart.</summary>
    private const int TamanhoMaximoAudio = AudioParaWhatsApp.TamanhoMaximo + 64 * 1024;

    [SwaggerOperation(Summary = "List conversations (inbox)",
        Description = "responsavel: eu | ninguem | {usuarioId}. Sem o parâmetro, todas.")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [HttpGet]
    public async Task<IActionResult> Listar(
        [FromQuery] SituacaoConversa? situacao, [FromQuery] string? q, [FromQuery] string? responsavel,
        [FromQuery] int pagina = 1, [FromQuery] int limite = ListarConversasAtendimentoUseCase.LimitePadrao,
        CancellationToken ct = default)
    {
        FiltroResponsavel? filtro;
        switch (responsavel?.Trim().ToLowerInvariant())
        {
            case null or "": filtro = null; break;
            case "eu": filtro = new FiltroResponsavel(currentUser.UsuarioId); break;
            case "ninguem": filtro = FiltroResponsavel.Ninguem; break;
            default:
                if (!Guid.TryParse(responsavel, out var usuarioId))
                    return DataBadRequest("responsavel deve ser eu, ninguem ou o id de um usuário.");
                filtro = new FiltroResponsavel(usuarioId);
                break;
        }

        return DataOk(await listarUseCase.ExecuteAsync(
            new ListarConversasAtendimentoQuery(currentUser.EmpresaId, situacao, q, pagina, limite, filtro), ct));
    }

    [SwaggerOperation(Summary = "List messages of a conversation (backwards by antesDe)")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [HttpGet("{id:guid}/mensagens")]
    public Task<IActionResult> ListarMensagens(
        Guid id, [FromQuery] DateTime? antesDe,
        [FromQuery] int limite = ListarMensagensConversaUseCase.LimitePadrao, CancellationToken ct = default)
        => Tratar(async () => DataOk(await listarMensagensUseCase.ExecuteAsync(
            new ListarMensagensConversaQuery(currentUser.EmpresaId, id, antesDe, limite), ct)));

    /// <remarks>Use case por <c>[FromServices]</c>: o construtor fica como está para os testes que o montam.</remarks>
    [SwaggerOperation(Summary = "Media file of a message (private storage, #1287)",
        Description = "Mesma permissão de ler a conversa. 404 para mensagem de outra empresa, sem arquivo ou com o arquivo fora do storage.")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [HttpGet("{id:guid}/mensagens/{mensagemId:guid}/midia")]
    public async Task<IActionResult> Midia(
        Guid id, Guid mensagemId, [FromServices] ObterMidiaMensagemUseCase midiaUseCase, CancellationToken ct = default)
    {
        var midia = await midiaUseCase.ExecuteAsync(new ObterMidiaMensagemQuery(currentUser.EmpresaId, id, mensagemId), ct);
        return midia is null ? DataNotFound("Mídia não encontrada.") : File(midia.Conteudo, midia.Mime);
    }

    [SwaggerOperation(Summary = "Customer dossier beside the conversation (S25)",
        Description = "Mesma projeção de GET api/clientes/{id}/dossie. Conversa sem cliente vinculado devolve o dossiê mínimo: nome do perfil, telefone e `notas` (as desta conversa e as sem cadastro das outras conversas do mesmo contato no mesmo canal).")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [HttpGet("{id:guid}/dossie")]
    public async Task<IActionResult> Dossie(Guid id, CancellationToken ct = default)
    {
        var dossie = await dossieUseCase.ObterPorConversaAsync(currentUser.EmpresaId, id, ct);
        return dossie is null ? DataNotFound("Conversa não encontrada.") : DataOk(dossie);
    }

    /// <remarks>#4073: exige a permissão de atender conversas (403). Validação (400) e corpo iguais aos de POST api/clientes/{id}/notas.</remarks>
    [SwaggerOperation(Summary = "Add internal note to the conversation (#4073)",
        Description = "Com ou sem cliente cadastrado; a nota passa para o cliente quando a conversa é vinculada.")]
    [ProducesResponseType(StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [HttpPost("{id:guid}/notas")]
    public Task<IActionResult> AdicionarNota(
        Guid id, [FromBody] NotaConversaBody body,
        [FromServices] AdicionarNotaConversaUseCase adicionarNota, CancellationToken ct = default)
        => Atendendo(async () =>
        {
            try
            {
                var nota = await adicionarNota.ExecuteAsync(
                    currentUser.EmpresaId, id, body.Texto ?? string.Empty, User.AutorDaNota(currentUser.UsuarioId), ct);
                return DataCreated($"/api/atendimento/conversas/{id}/dossie", nota);
            }
            // Nas ações do handoff a regra de domínio é 409; aqui é texto inválido.
            catch (RegraDeDominioVioladaException ex) { return DataBadRequest(ex.Message); }
        });

    [SwaggerOperation(Summary = "AI summary of the customer for the attendant (#1839)",
        Description = "Uma ou duas frases sobre o cliente a partir do dossiê. Texto nulo com a IA desligada ou em falha.")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [HttpGet("{id:guid}/resumo-cliente")]
    public async Task<IActionResult> ResumoCliente(Guid id, [FromServices] ResumirClienteUseCase resumir, CancellationToken ct = default)
    {
        try { return DataOk(await resumir.ExecuteAsync(currentUser.EmpresaId, id, ct)); }
        catch (ConversaNaoEncontradaException) { return DataNotFound("Conversa não encontrada."); }
    }

    [SwaggerOperation(Summary = "Assistant draft for the conversation (#3900)",
        Description = "{ texto, em, persona }. texto e em nulos quando não há rascunho ou ele já foi superado por uma mensagem do cliente ou da equipe. O envio usa POST {id}/mensagens.")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [HttpGet("{id:guid}/rascunho-assistente")]
    public Task<IActionResult> RascunhoAssistente(Guid id, [FromServices] ObterRascunhoAssistenteUseCase useCase, CancellationToken ct = default)
        => Atendendo(async () => DataOk(await useCase.ExecuteAsync(currentUser.EmpresaId, id, ct)));

    [SwaggerOperation(Summary = "Discard the assistant draft (#3900)",
        Description = "Idempotente: sem estado ou sem rascunho também devolve 204. `em` (o do GET) limita o descarte àquele rascunho: se já há outro, nada é apagado.")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [HttpDelete("{id:guid}/rascunho-assistente")]
    public Task<IActionResult> DescartarRascunhoAssistente(Guid id, [FromServices] DescartarRascunhoAssistenteUseCase useCase, [FromQuery] DateTime? em = null, CancellationToken ct = default)
        => Atendendo(async () =>
        {
            await useCase.ExecuteAsync(currentUser.EmpresaId, id, em is { } e ? e.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(e, DateTimeKind.Utc) : e.ToUniversalTime() : null, ct);
            return NoContent();
        });

    [SwaggerOperation(Summary = "Send a text message as the owner (takes over the conversation)",
        Description = "Fora da janela de 24 h: 409 { erro: \"fora_da_janela_24h\", sugestao: \"template\" } e nada gravado.")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status502BadGateway)]
    [HttpPost("{id:guid}/mensagens")]
    public Task<IActionResult> EnviarMensagem(Guid id, [FromBody] EnviarMensagemConsoleBody body, CancellationToken ct = default)
        => Atendendo(async () => DataOk(await enviarUseCase.EnviarTextoAsync(
            new EnviarTextoConsoleCommand(currentUser.EmpresaId, currentUser.UsuarioId, id, body?.Texto ?? string.Empty,
                currentUser.Nivel, body?.Confirmar ?? false,
                HttpContext is { } http && http.Request.Headers.TryGetValue("Idempotency-Key", out var chave) ? chave.ToString() : null), ct)));

    [HttpGet("~/api/atendimento/modelos")]
    [ValidateEmpresaId]
    public Task<IActionResult> ListarModelos(
        [FromServices] ListarModelosAtendimentoUseCase useCase, [FromServices] IMemoryCache cache,
        [FromQuery] bool atualizar = false, CancellationToken ct = default)
        => Atendendo(async () =>
        {
            var chave = $"atendimento:modelos:{currentUser.EmpresaId}";
            if (atualizar) cache.Remove(chave);
            var modelos = await cache.GetOrCreateAsync(chave, async entry =>
            {
                entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(1);
                return await useCase.ExecuteAsync(currentUser.EmpresaId, ct);
            });
            return DataOk(modelos);
        });

    [HttpPost("{id:guid}/mensagens/modelo")]
    [ValidateEmpresaId]
    public Task<IActionResult> EnviarModelo(Guid id, [FromBody] EnviarModeloConversaBody body,
        [FromServices] EnviarModeloConversaUseCase useCase, CancellationToken ct = default)
        => Atendendo(async () => DataOk(await useCase.ExecuteAsync(new EnviarModeloConversaCommand(
            currentUser.EmpresaId, currentUser.UsuarioId, id, body.TentativaId, body.Nome, body.Idioma, body.Parametros, body.Confirmar), ct)));

    [SwaggerOperation(Summary = "Start a WhatsApp conversation with a registered client (#1408)",
        Description = "Abre (ou reaproveita) a conversa do telefone do cliente e envia um modelo aprovado. Sem a conexão do WhatsApp: 409 WHATSAPP_NAO_CONECTADO.")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [HttpPost("iniciar")]
    [ValidateEmpresaId]
    public Task<IActionResult> Iniciar([FromBody] IniciarConversaClienteBody body,
        [FromServices] IniciarConversaClienteUseCase useCase, CancellationToken ct = default)
        => Atendendo(async () => DataOk(await useCase.ExecuteAsync(new IniciarConversaClienteCommand(
            currentUser.EmpresaId, currentUser.UsuarioId, body.ClienteId, body.TentativaId, body.Nome, body.Idioma, body.Parametros,
            body.Confirmar), ct)));

    [SwaggerOperation(Summary = "Open the WhatsApp conversation of a registered client without sending (#2871)",
        Description = "Novo pedido pela Ficha, por Pedidos ou pelo Atendimento: abre (ou reaproveita) a conversa do celular do cliente, sem mandar mensagem. A comanda nasce nela.")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [HttpPost("do-cliente")]
    [ValidateEmpresaId]
    public Task<IActionResult> AbrirDoCliente([FromBody] AbrirConversaDoClienteBody body,
        [FromServices] AbrirConversaDoClienteUseCase useCase, CancellationToken ct = default)
        => Atendendo(async () => DataOk(await useCase.ExecuteAsync(
            new AbrirConversaDoClienteCommand(currentUser.EmpresaId, currentUser.UsuarioId, body.ClienteId, body.Celular), ct)));

    [SwaggerOperation(Summary = "Messages that did not reach the customer (S59)",
        Description = "Saída que falhou, mais recente primeiro: inclui a que espera o cliente responder ao modelo de retomada e a que saiu por SMS.")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [HttpGet("nao-entregues")]
    public async Task<IActionResult> NaoEntregues([FromQuery] int? limite, CancellationToken ct = default)
        => DataOk(await naoEntreguesUseCase.ExecuteAsync(currentUser.EmpresaId, limite, ct));

    [SwaggerOperation(Summary = "Resend a text message that failed (S57)",
        Description = "Fora da janela de 24 h não envia: devolve a mensagem com o motivo no erro.")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [HttpPost("{id:guid}/mensagens/{mensagemId:guid}/reenviar")]
    public Task<IActionResult> ReenviarMensagem(Guid id, Guid mensagemId, CancellationToken ct = default)
        => Atendendo(async () => DataOk(await reenviarUseCase.ExecuteAsync(currentUser.EmpresaId, id, mensagemId, ct)));

    [SwaggerOperation(Summary = "React to a message (#2833)",
        Description = "Emoji nulo ou vazio retira a reação. Sai pelo canal antes de gravar. Canal sem reação: 409 ACAO_NAO_SUPORTADA_NO_CANAL.")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status502BadGateway)]
    [HttpPost("{id:guid}/mensagens/{mensagemId:guid}/reacao")]
    public Task<IActionResult> Reagir(Guid id, Guid mensagemId, [FromBody] ReagirMensagemBody body,
        [FromServices] AcoesNaMensagemUseCase acoes, CancellationToken ct = default)
        => Atendendo(async () => DataOk(await acoes.ReagirAsync(
            new ReagirMensagemCommand(currentUser.EmpresaId, currentUser.UsuarioId, id, mensagemId, body?.Emoji), ct)));

    [SwaggerOperation(Summary = "Delete a store message for everyone (#2833)",
        Description = "Só mensagem enviada pela loja, até 48 h. O registro fica guardado como apagado, com quem e quando. " +
                      "A Cloud API da Meta não apaga: 409 ACAO_NAO_SUPORTADA_NO_CANAL.")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status502BadGateway)]
    [HttpDelete("{id:guid}/mensagens/{mensagemId:guid}")]
    public Task<IActionResult> ApagarMensagem(Guid id, Guid mensagemId,
        [FromServices] AcoesNaMensagemUseCase acoes, CancellationToken ct = default)
        => Atendendo(async () => DataOk(await acoes.ApagarParaTodosAsync(
            new ApagarMensagemCommand(currentUser.EmpresaId, currentUser.UsuarioId, id, mensagemId), ct)));

    [SwaggerOperation(Summary = "Send an image as the owner (multipart; takes over the conversation)")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status502BadGateway)]
    [RequestSizeLimit(TamanhoMaximoImagem)]
    [RequestFormLimits(MultipartBodyLengthLimit = TamanhoMaximoImagem)]
    [HttpPost("{id:guid}/mensagens/imagem")]
    public Task<IActionResult> EnviarImagem(Guid id, IFormFile file, [FromForm] string? legenda, [FromQuery] bool confirmar = false, CancellationToken ct = default)
        => Atendendo(async () =>
        {
            if (file is null || file.Length == 0)
                return DataBadRequest("Arquivo nao informado ou vazio.");
            if (file.Length > TamanhoMaximoImagem)
                return DataBadRequest("A imagem nao pode ser maior que 6 MB.");

            await using var memoria = new MemoryStream();
            await file.CopyToAsync(memoria, ct);
            return DataOk(await enviarUseCase.EnviarImagemAsync(new EnviarImagemConsoleCommand(
                currentUser.EmpresaId, currentUser.UsuarioId, id, file.FileName, file.ContentType, memoria.ToArray(), legenda, currentUser.Nivel, confirmar), ct));
        });

    [SwaggerOperation(Summary = "Send a recorded audio as the owner (multipart; takes over the conversation)",
        Description = "#1444: WebM/Opus do Chrome vira Ogg/Opus sem recodificar (a Meta não aceita WebM) e sai como nota de " +
                      "voz; Ogg/Opus, MP4, MP3, AAC e AMR passam como vieram. O formato vem dos bytes. Até 16 MB.")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status502BadGateway)]
    [RequestSizeLimit(TamanhoMaximoAudio)]
    [RequestFormLimits(MultipartBodyLengthLimit = TamanhoMaximoAudio)]
    [HttpPost("{id:guid}/mensagens/audio")]
    public Task<IActionResult> EnviarAudio(Guid id, IFormFile file, [FromQuery] bool confirmar = false, CancellationToken ct = default)
        => Atendendo(async () =>
        {
            if (file is null || file.Length == 0)
                return DataBadRequest("Áudio não informado ou vazio.");
            if (file.Length > AudioParaWhatsApp.TamanhoMaximo)
                return DataBadRequest("O áudio passa de 16 MB, o limite do WhatsApp.");

            await using var memoria = new MemoryStream();
            await file.CopyToAsync(memoria, ct);
            return DataOk(await enviarUseCase.EnviarAudioAsync(new EnviarAudioConsoleCommand(
                currentUser.EmpresaId, currentUser.UsuarioId, id, memoria.ToArray(), currentUser.Nivel, confirmar), ct));
        });

    /// <remarks>Use case por <c>[FromServices]</c>: o construtor fica como está para os testes que o montam.</remarks>
    [SwaggerOperation(Summary = "Send a menu gallery photo by item id (takes over the conversation)",
        Description = "#1437: o backend lê a foto do storage pela chave (independe do host gravado na URL), converte para " +
                      "JPEG e envia como a rota /imagem. indice segue a galeria do item; sem galeria, 0 é a capa. " +
                      "Item de outra empresa ou arquivo fora do storage: 404. Índice inválido: 400.")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status502BadGateway)]
    [HttpPost("{id:guid}/mensagens/imagem-cardapio")]
    public Task<IActionResult> EnviarImagemCardapio(
        Guid id, [FromBody] EnviarImagemCardapioBody body,
        [FromServices] EnviarImagemCardapioConsoleUseCase imagemCardapioUseCase, CancellationToken ct = default)
        => Atendendo(async () => DataOk(await imagemCardapioUseCase.ExecuteAsync(new EnviarImagemCardapioConsoleCommand(
            currentUser.EmpresaId, currentUser.UsuarioId, id, body?.CardapioItemId ?? Guid.Empty, body?.Indice ?? 0, body?.Legenda, currentUser.Nivel, body?.Confirmar ?? false), ct)));

    [SwaggerOperation(Summary = "Reopen a closed conversation in the human queue without renewing the channel window")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [HttpPost("{id:guid}/reabrir")]
    public Task<IActionResult> Reabrir(Guid id, [FromServices] ReabrirConversaUseCase reabrirUseCase, CancellationToken ct = default)
        => Atendendo(async () => DataOk(await reabrirUseCase.ExecuteAsync(Acao(id), ct)));

    [SwaggerOperation(Summary = "Take over the conversation without sending")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [HttpPost("{id:guid}/assumir")]
    public Task<IActionResult> Assumir(Guid id, [FromQuery] bool confirmar = false, CancellationToken ct = default)
        => Atendendo(async () => DataOk(await gerenciarUseCase.AssumirAsync(Acao(id) with { Confirmada = confirmar }, ct)));

    [SwaggerOperation(Summary = "Transfer the conversation to another attendant",
        Description = "O destino precisa ser usuário ativo da empresa com permissão de atender; senão 422.")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity)]
    [HttpPost("{id:guid}/transferir")]
    public Task<IActionResult> Transferir(Guid id, [FromBody] TransferirConversaBody body, CancellationToken ct = default)
        => Atendendo(async () => DataOk(await transferirUseCase.ExecuteAsync(
            new TransferirConversaCommand(currentUser.EmpresaId, currentUser.UsuarioId, id, body?.ParaUsuarioId ?? Guid.Empty, User.NomeExibicao(), body?.Confirmar ?? false), ct)));

    [SwaggerOperation(Summary = "Allow delivery outside the service area (S14)",
        Description = "Grava foraDeAreaLiberado=true e o motivo no contexto da conversa; o próximo pedido criado nela vai para aprovação.")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [HttpPost("{id:guid}/liberar-fora-de-area")]
    public Task<IActionResult> LiberarForaDeArea(Guid id, [FromBody] LiberarForaDeAreaBody? body, CancellationToken ct = default)
        => Atendendo(async () => DataOk(await gerenciarUseCase.LiberarForaDeAreaAsync(Acao(id), body?.Motivo, ct)));

    [SwaggerOperation(Summary = "Register the conversation's customer (name, phone, delivery address)",
        Description = "#1276. Sem cliente vinculado, o telefone é obrigatório: acha o cadastro pelo telefone ou cria, e vincula. " +
                      "E-mail opcional (#1430): só entra no cadastro que nasce aqui. Telefone informado pelo visitante do chat do " +
                      "site que já é de um cadastro: 409 TELEFONE_JA_CADASTRADO com o nome, sem ligar nada; repetir com " +
                      "confirmarVinculoExistente=true liga a conversa a esse cadastro, sem gravar e-mail nem consentimento nele. " +
                      "Com cliente, atualiza nome e telefone. Endereço com CEP vira o padrão de entrega; fora da área é gravado " +
                      "e volta dentroDaArea=false.")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [HttpPost("{id:guid}/cliente")]
    public Task<IActionResult> CadastrarCliente(
        Guid id, [FromBody] CadastrarClienteConversaBody body,
        [FromServices] CadastrarClienteDaConversaUseCase cadastrarUseCase, CancellationToken ct = default)
        => Atendendo(async () =>
        {
            if (body is null || body.ClienteId == Guid.Empty || body.VinculoRevisao is not { } revisao || revisao < 0)
                return DataBadRequest("Informe o cliente e a revisão da pessoa conferida na ficha.");
            return DataOk(await cadastrarUseCase.ExecuteAsync(
                new CadastrarClienteDaConversaCommand(currentUser.EmpresaId, id, body.ClienteId, revisao,
                    body.Nome, body.Telefone, body.Endereco, body.Email, body.ConfirmarVinculoExistente), ct));
        });

    [SwaggerOperation(Summary = "Close the conversation")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [HttpPost("{id:guid}/encerrar")]
    public Task<IActionResult> Encerrar(Guid id, CancellationToken ct = default)
        => Atendendo(async () => DataOk(await gerenciarUseCase.EncerrarAsync(Acao(id), ct)));

    [SwaggerOperation(Summary = "Mark the conversation as read (NaoLidas = 0)")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [HttpPost("{id:guid}/marcar-lida")]
    public Task<IActionResult> MarcarLida(Guid id, CancellationToken ct = default)
        => Tratar(async () => DataOk(await gerenciarUseCase.MarcarLidaAsync(Acao(id), ct)));

    [SwaggerOperation(Summary = "Store menu link tied to the conversation (same link the agent sends)",
        Description = "#1353: \"Enviar cardápio\" do console. Vale 24 h e um pedido. #3509: devolve o link vigente já enviado " +
                      "(reaproveitado=true) se faltam 2 h ou mais no mesmo dia; novo=true vence o anterior e gera outro.")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [HttpPost("{id:guid}/link-cardapio")]
    public Task<IActionResult> LinkCardapio(Guid id, [FromQuery] bool novo = false, CancellationToken ct = default)
        => Atendendo(async () => DataOk(await linkCardapioUseCase.ExecuteAsync(currentUser.EmpresaId, id, novo, ct)));

    [SwaggerOperation(Summary = "Current menu link of the conversation, to send the same one again",
        Description = "#3509: só lê. url vem apenas se o link já saiu em mensagem; motivo diz por que não dá para reenviar. Sem cache.")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [HttpGet("{id:guid}/link-cardapio")]
    public Task<IActionResult> LinkCardapioVigente(
        Guid id, [FromServices] ObterLinkCardapioConversaUseCase useCase, CancellationToken ct = default)
    {
        // A resposta leva o endereço com o token: nada de cache.
        Response.Headers.CacheControl = "no-store";
        return Atendendo(async () => DataOk(await useCase.ExecuteAsync(currentUser.EmpresaId, id, ct)));
    }

    private AcaoConversaCommand Acao(Guid id) => new(currentUser.EmpresaId, currentUser.UsuarioId, id, User.NomeExibicao());

    /// <summary>Ação que mexe na conversa: só quem atende (S41). Sem a permissão, 403 antes de tocar em nada.</summary>
    private Task<IActionResult> Atendendo(Func<Task<IActionResult>> acao)
        => currentUser.TemPermissao(Permissao.AtenderConversas) ? Tratar(acao) : Task.FromResult<IActionResult>(Forbid());

    /// <summary>Traduz as exceções do handoff para HTTP. O 409 de janela tem o corpo que o console espera.</summary>
    private async Task<IActionResult> Tratar(Func<Task<IActionResult>> acao)
    {
        try
        {
            return await acao();
        }
        catch (ConversaNaoEncontradaException)
        {
            return DataNotFound("Conversa não encontrada.");
        }
        catch (MensagemNaoEncontradaException)
        {
            return DataNotFound("Mensagem não encontrada.");
        }
        catch (FotoCardapioNaoEncontradaException ex)
        {
            return DataNotFound(ex.Message);
        }
        catch (ConversaAtribuidaOutraException ex)
        {
            return Conflict(new ApiErrorResponse(new ApiError(ConversaAtribuidaOutraException.Codigo, ex.Message, null, null)));
        }
        catch (DestinoNaoAtendenteException ex)
        {
            return UnprocessableEntity(new ApiErrorResponse(new ApiError("DESTINO_NAO_ATENDE", ex.Message, null, null)));
        }
        catch (AcaoNaoSuportadaWhatsAppException ex)
        {
            return Conflict(new ApiErrorResponse(new ApiError(AcaoNaoSuportadaWhatsAppException.Codigo, ex.Message, null, null)));
        }
        catch (ForaDaJanelaAtendimentoException)
        {
            return Conflict(new { erro = ForaDaJanelaAtendimentoException.Codigo, sugestao = ForaDaJanelaAtendimentoException.Sugestao });
        }
        catch (TelefoneJaCadastradoException ex)
        {
            return Conflict(new ApiErrorResponse(new ApiError(TelefoneJaCadastradoException.Codigo, ex.Message, null, null)
            {
                Details = new { clienteId = ex.ClienteId, nome = ex.Nome },
            }));
        }
        catch (UseCaseValidationException ex)
        {
            return DataBadRequest(ex);
        }
        catch (CadastroClienteConversaAlteradoException ex)
        {
            return Conflict(new ApiErrorResponse(new ApiError(CadastroClienteConversaAlteradoException.Codigo, ex.Message, null, null)));
        }
        catch (RegraDeDominioVioladaException ex)
        {
            return DataConflict(ex.Message);
        }
        catch (FalhaEnvioCanalException ex)
        {
            return StatusCode(StatusCodes.Status502BadGateway,
                new ApiErrorResponse(new ApiError("CANAL_FALHOU", "Falha ao enviar pelo canal.", ex.Message, null) { Details = ex.Mensagem }));
        }
        catch (CatalogoModelosException ex) when (ex.FaltaConexao)
        {
            // #1765-9: falta de conexão é da loja resolver em Integrações, não falha da Meta.
            return Conflict(new ApiErrorResponse(new ApiError("WHATSAPP_NAO_CONECTADO", ex.Message, null, null)));
        }
        catch (CatalogoModelosException ex)
        {
            return StatusCode(StatusCodes.Status502BadGateway,
                new ApiErrorResponse(new ApiError("MODELOS_INDISPONIVEIS", ex.Message, null, null)));
        }
    }
}

public sealed record NotaConversaBody(string? Texto);

public sealed record EnviarMensagemConsoleBody(string Texto, bool Confirmar = false);

public sealed record ReagirMensagemBody(string? Emoji);

public sealed record EnviarModeloConversaBody(Guid TentativaId, string Nome, string Idioma, IReadOnlyList<string> Parametros, Guid? EmpresaId = null, bool Confirmar = false);

public sealed record IniciarConversaClienteBody(
    Guid ClienteId, Guid TentativaId, string Nome, string Idioma, IReadOnlyList<string> Parametros, Guid? EmpresaId = null,
    bool Confirmar = false);

public sealed record AbrirConversaDoClienteBody(Guid ClienteId, Guid? EmpresaId = null, [property: MaxLength(32)] string? Celular = null);

public sealed record EnviarImagemCardapioBody(Guid CardapioItemId, int Indice, string? Legenda, bool Confirmar = false);

public sealed record TransferirConversaBody(Guid ParaUsuarioId, bool Confirmar = false);

public sealed record LiberarForaDeAreaBody(string? Motivo);

public sealed record CadastrarClienteConversaBody(
    [property: System.Text.Json.Serialization.JsonRequired] Guid? ClienteId,
    [property: System.Text.Json.Serialization.JsonRequired] long? VinculoRevisao,
    string? Nome, string? Telefone, EnderecoDaConversaInput? Endereco, string? Email = null, bool ConfirmarVinculoExistente = false);
