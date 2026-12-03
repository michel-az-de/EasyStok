using EasyStock.Application.Ports.Output.Persistence.Operacao;
using EasyStock.Domain.Entities.Operacao;
using EasyStock.Domain.Enums.Operacao;

namespace EasyStock.Application.UseCases.Operacao.Deck;

public sealed record CriarDeckMensagemInput(string? Origem, string? Titulo, string? Texto, string? Nivel,
    IReadOnlyList<string>? Opcoes, int? ExpiraEmMinutos, string? ChaveIdempotencia);

public sealed record DeckMensagemDto(Guid Id, string Origem, string Titulo, string Texto, string Nivel,
    IReadOnlyList<string> Opcoes, string Estado, string? OpcaoEscolhida, DateTime CriadaEm, DateTime ExpiraEm,
    DateTime? EntregueEm, DateTime? RespondidaEm);

/// <summary>Como o pedido terminou; o controller traduz para o status HTTP.</summary>
public enum DeckResultadoTipo { Ok, Criada, NaoEncontrada, Invalida, Conflito, Vencida, LimiteExcedido }

public sealed record DeckResultado<T>(DeckResultadoTipo Tipo, T? Valor = default, string? Mensagem = null)
{
    public bool Sucesso => Tipo is DeckResultadoTipo.Ok or DeckResultadoTipo.Criada;
}

/// <summary>
/// Mensagens do deck (#3612): o agente cria (até 3 opções), o deck lista, marca entrega e responde, e quem enviou
/// consulta. Resposta e entrega passam por UPDATE condicional no repositório (aberta e não vencida); aqui só se
/// decide o status de quem perdeu a corrida. Log só com id, origem e estado: nunca título, texto, opções nem chave.
/// </summary>
public sealed class DeckMensagemService(IDeckMensagemRepository repo, TimeProvider relogio, ILogger<DeckMensagemService> log)
{
    public const int LimiteAbertas = 50;

    public async Task<DeckResultado<Guid>> CriarAsync(Guid empresaId, CriarDeckMensagemInput input, CancellationToken ct = default)
    {
        var erro = DeckMensagem.Validar(input.Origem, input.Titulo, input.Texto, input.Opcoes, input.ExpiraEmMinutos, input.ChaveIdempotencia);
        if (erro is null && !TentarNivel(input.Nivel, out _)) erro = "nivel deve ser info, aviso ou urgente.";
        if (erro is not null) return new(DeckResultadoTipo.Invalida, Mensagem: erro);
        TentarNivel(input.Nivel, out var nivel);

        var agora = Agora();
        var chave = string.IsNullOrWhiteSpace(input.ChaveIdempotencia) ? null : input.ChaveIdempotencia.Trim();
        if (chave is not null && await repo.ObterPorChaveAsync(empresaId, chave, ct) is { } existente)
            return Replay(existente, input, nivel);

        if (await repo.ContarAbertasAsync(empresaId, agora, ct) >= LimiteAbertas)
            return new(DeckResultadoTipo.LimiteExcedido, Mensagem: $"No máximo {LimiteAbertas} mensagens abertas.");

        var nova = DeckMensagem.Criar(empresaId, input.Origem!, input.Titulo!, input.Texto!, nivel, input.Opcoes,
            input.ExpiraEmMinutos, chave, agora);
        if (!await repo.AdicionarAsync(nova, ct))
        {
            // Corrida: outra criação com a mesma chave gravou primeiro.
            var vencedora = chave is null ? null : await repo.ObterPorChaveAsync(empresaId, chave, ct);
            return vencedora is null
                ? new(DeckResultadoTipo.Conflito, Mensagem: "Chave de idempotência já usada.")
                : Replay(vencedora, input, nivel);
        }

        log.LogInformation("DeckMensagem criada Id={Id} Origem={Origem} Estado={Estado}", nova.Id, nova.Origem, nova.EstadoExibido(agora));
        return new(DeckResultadoTipo.Criada, nova.Id);
    }

    public async Task<IReadOnlyList<DeckMensagemDto>> ListarAsync(Guid empresaId, CancellationToken ct = default)
    {
        var agora = Agora();
        return (await repo.ListarAbertasAsync(empresaId, agora, LimiteAbertas, ct)).Select(m => Dto(m, agora)).ToList();
    }

    public async Task<DeckResultado<DeckMensagemDto>> ObterAsync(Guid empresaId, Guid id, CancellationToken ct = default)
    {
        var m = await repo.ObterAsync(empresaId, id, ct);
        return m is null ? NaoEncontrada() : new(DeckResultadoTipo.Ok, Dto(m, Agora()));
    }

    /// <summary>Idempotente: repetir não muda nada. Vencida e sem resposta: 410.</summary>
    public async Task<DeckResultado<DeckMensagemDto>> EntregarAsync(Guid empresaId, Guid id, CancellationToken ct = default)
    {
        var agora = Agora();
        var m = await repo.ObterAsync(empresaId, id, ct);
        if (m is null) return NaoEncontrada();
        if (m.Estado == EstadoDeckMensagem.Respondida) return new(DeckResultadoTipo.Ok, Dto(m, agora));
        if (m.Vencida(agora)) return Vencida();

        if (m.Estado == EstadoDeckMensagem.Pendente && await repo.MarcarEntregueAsync(empresaId, id, agora, ct))
            log.LogInformation("DeckMensagem entregue Id={Id} Origem={Origem} Estado={Estado}", m.Id, m.Origem, "entregue");

        var atual = await repo.ObterAsync(empresaId, id, ct);
        return atual is null ? NaoEncontrada() : new(DeckResultadoTipo.Ok, Dto(atual, agora));
    }

    public async Task<DeckResultado<DeckMensagemDto>> ResponderAsync(Guid empresaId, Guid id, string? opcao, CancellationToken ct = default)
    {
        var agora = Agora();
        var m = await repo.ObterAsync(empresaId, id, ct);
        if (m is null) return NaoEncontrada();
        if (m.Estado == EstadoDeckMensagem.Respondida) return Respondida();
        if (m.Vencida(agora)) return Vencida();

        var escolhida = string.IsNullOrWhiteSpace(opcao) ? null : opcao.Trim();
        if (m.Opcoes.Length == 0 ? escolhida is not null : !m.Opcoes.Contains(escolhida, StringComparer.Ordinal))
            return new(DeckResultadoTipo.Invalida, Mensagem: m.Opcoes.Length == 0
                ? "A mensagem não tem opções: responda sem opcao (visto)."
                : "opcao deve ser uma das opções enviadas.");

        if (!await repo.ResponderAsync(empresaId, id, escolhida, agora, ct))
        {
            // Perdeu a corrida: outra resposta entrou ou a mensagem venceu entre a leitura e o UPDATE.
            var atual = await repo.ObterAsync(empresaId, id, ct);
            return atual is null ? NaoEncontrada()
                : atual.Estado == EstadoDeckMensagem.Respondida ? Respondida()
                : Vencida();
        }

        log.LogInformation("DeckMensagem respondida Id={Id} Origem={Origem} Estado={Estado}", m.Id, m.Origem, "respondida");
        var resposta = await repo.ObterAsync(empresaId, id, ct);
        return resposta is null ? NaoEncontrada() : new(DeckResultadoTipo.Ok, Dto(resposta, agora));
    }

    private DeckResultado<Guid> Replay(DeckMensagem existente, CriarDeckMensagemInput input, NivelDeckMensagem nivel) =>
        existente.MesmoConteudo(input.Origem!, input.Titulo!, input.Texto!, nivel, input.Opcoes)
            ? new(DeckResultadoTipo.Ok, existente.Id)
            : new(DeckResultadoTipo.Conflito, Mensagem: "chaveIdempotencia já usada com outro conteúdo.");

    private DateTime Agora() => relogio.GetUtcNow().UtcDateTime;

    private static bool TentarNivel(string? texto, out NivelDeckMensagem nivel)
    {
        nivel = NivelDeckMensagem.Info;
        switch (texto?.Trim().ToLowerInvariant())
        {
            case null or "" or "info": return true;
            case "aviso": nivel = NivelDeckMensagem.Aviso; return true;
            case "urgente": nivel = NivelDeckMensagem.Urgente; return true;
            default: return false;
        }
    }

    private static DeckMensagemDto Dto(DeckMensagem m, DateTime agora) =>
        new(m.Id, m.Origem, m.Titulo, m.Texto, m.Nivel.ToString().ToLowerInvariant(), m.Opcoes, m.EstadoExibido(agora),
            m.OpcaoEscolhida, m.CriadaEm, m.ExpiraEm, m.EntregueEm, m.RespondidaEm);

    private static DeckResultado<DeckMensagemDto> NaoEncontrada() => new(DeckResultadoTipo.NaoEncontrada, Mensagem: "Mensagem não encontrada.");
    private static DeckResultado<DeckMensagemDto> Vencida() => new(DeckResultadoTipo.Vencida, Mensagem: "A mensagem venceu.");
    private static DeckResultado<DeckMensagemDto> Respondida() => new(DeckResultadoTipo.Conflito, Mensagem: "A mensagem já foi respondida.");
}
