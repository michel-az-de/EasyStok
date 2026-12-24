using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;

namespace EasyStock.Application.UseCases.Atendimento.Inbox;

/// <summary>Linha da inbox do console (S07).</summary>
/// <param name="MotivoEscalada">Por que a conversa pede a equipe (#1238); nulo depois que alguém assume ou responde.</param>
/// <param name="UltimaMensagemEntradaEm">Última fala do cliente (#1427): de onde o SLA de primeira resposta conta.</param>
/// <param name="AguardaResposta">O cliente falou por último e a conversa segue aberta (#1427).</param>
/// <param name="SlaRespostaMinutos">SLA de primeira resposta da loja (#1427), o mesmo em toda linha: a rota é de
/// Operador e a configuração é de Admin, então é por aqui que todo atendente lê o prazo.</param>
/// <param name="PedidoStatus">Status canônico do pedido em andamento (#1575), o mesmo texto da rota do pedido; nulo sem pedido.</param>
public sealed record ConversaResumoResult(
    Guid Id,
    CanalConversa Canal,
    string ContatoIdExterno,
    string? ContatoNome,
    Guid? ClienteId,
    SituacaoConversa Situacao,
    int NaoLidas,
    DateTime UltimaMensagemEm,
    string? UltimaMensagemTexto,
    Guid? PedidoEmAndamentoId,
    Guid? AssumidaPorUsuarioId,
    bool DentroDaJanela,
    string? MotivoEscalada = null,
    DateTime? UltimaMensagemEntradaEm = null,
    bool AguardaResposta = false,
    int SlaRespostaMinutos = ConfiguracaoAtendimento.SlaRespostaPadraoMinutos,
    string? AssumidaPorNome = null,
    string? PedidoStatus = null,
    long NumeroComanda = 0,
    string? FotoUrl = null)
{
    /// <summary>#1432: assunto do último e-mail recebido (canal E-mail); nulo nos outros canais.</summary>
    public string? Assunto { get; init; }
    public long VinculoRevisao { get; init; }
    public bool VinculoEmRevisao { get; init; }
    /// <summary>#2461: o cliente vinculado já gerou pedido na empresa (#3538: cancelado e rascunho não); nulo sem cadastro.</summary>
    public bool? TemPedido { get; init; }
    /// <summary>#3972: de onde a pessoa veio (site, anúncio, Instagram...); nulo quando a conversa não guarda origem.</summary>
    public OrigemContato? Origem { get; init; }
    /// <summary>#3972: quando a conversa começou (1º contato do atendimento); o cabeçalho mostra a hora.</summary>
    public DateTime? IniciadaEm { get; init; }
    /// <summary>#4072: hora da última mensagem que conta (sem aviso automático nem falha); o relógio das 24 h. Nulo sem nenhuma.</summary>
    public DateTime? UltimaPalavraEm { get; init; }
    /// <summary>#4072: o pedido em andamento foi feito no site; nulo sem pedido.</summary>
    public bool? PedidoDoSite { get; init; }
    /// <summary>#4072: quando o link do pedido em andamento vence ou venceu; nulo sem link em aberto (pago, na entrega, cancelado).</summary>
    public DateTime? PedidoLinkExpiraEm { get; init; }

    internal static ConversaResumoResult De(ConversaInboxItem i, DateTime agora, int slaRespostaMinutos) => new(
        i.Id, i.Canal, i.ContatoIdExterno, i.ContatoNome, i.ClienteId, i.Situacao, i.NaoLidas,
        i.UltimaMensagemEm, i.UltimaMensagemTexto, i.PedidoEmAndamentoId, i.AssumidaPorUsuarioId,
        Conversa.DentroDaJanela(i.Canal, i.UltimaMensagemEntradaEm, agora),
        i.MotivoEscalada, i.UltimaMensagemEntradaEm, i.AguardaResposta, slaRespostaMinutos, i.AssumidaPorNome, i.PedidoStatus, i.NumeroComanda,
        i.ClienteId is { } clienteId ? EasyStock.Application.UseCases.Cliente.Foto.ClienteFotoUseCase.Url(i.EmpresaId, clienteId, i.FotoClienteChave) : null)
    { Assunto = i.Assunto, VinculoRevisao = i.VinculoRevisao, VinculoEmRevisao = i.VinculoEmRevisao, TemPedido = i.TemPedido, Origem = i.Origem, IniciadaEm = i.IniciadaEm, UltimaPalavraEm = i.UltimaPalavraEm,
        PedidoDoSite = i.PedidoDoSite, PedidoLinkExpiraEm = i.PedidoLinkExpiraEm };
}

/// <summary>Mensagem como o console mostra. <c>MidiaChave</c> é interna: o arquivo é servido por endpoint autenticado.</summary>
public sealed record MensagemAtendimentoResult(
    Guid Id,
    DirecaoMensagem Direcao,
    AutorMensagem Autor,
    TipoConteudoMensagem TipoConteudo,
    string? Texto,
    string? BotaoId,
    string? MidiaChave,
    string? MidiaMime,
    StatusMensagem Status,
    string? Erro,
    string? ExternoId,
    DateTime EnviadaEm,
    Guid? EnviadaPorUsuarioId,
    DateTime? AguardaClienteDesde = null,
    DateTime? ReservaSmsEm = null,
    string? ErroMidia = null,
    bool MidiaFalhou = false,
    string? Transcricao = null,
    bool Programada = false,
    ModeloMensagem? Modelo = null)
{
    /// <summary>#1432: assunto do e-mail recebido; nulo nos outros canais e na saída.</summary>
    public string? Assunto { get; init; }
    public string? ChaveEnvio { get; init; }

    /// <summary>#2833: emoji com que a loja reagiu; nulo sem reação.</summary>
    public string? Reacao { get; init; }

    /// <summary>#2833: a loja apagou para todos. O texto segue no registro, como auditoria.</summary>
    public DateTime? ApagadaEm { get; init; }

    internal static MensagemAtendimentoResult De(Mensagem m) => new(
        m.Id, m.Direcao, m.Autor, m.TipoConteudo, m.Texto, m.BotaoId, m.MidiaChave, m.MidiaMime,
        m.Status, m.Erro, m.ExternoId, m.EnviadaEm, m.EnviadaPorUsuarioId, m.AguardaClienteDesde, m.ReservaSmsEm,
        m.ErroMidia, m.MidiaFalhou, m.Transcricao, m.Programada, m.Modelo)
    { Assunto = m.Assunto, ChaveEnvio = m.ChaveEnvio, Reacao = m.Reacao, ApagadaEm = m.ApagadaEm };
}

/// <summary>Estado da conversa depois de uma ação do console.</summary>
public sealed record ConversaSituacaoResult(Guid Id, SituacaoConversa Situacao, Guid? AssumidaPorUsuarioId, int NaoLidas,
    string? MotivoEscalada = null)
{
    internal static ConversaSituacaoResult De(Conversa c) => new(c.Id, c.Situacao, c.AssumidaPorUsuarioId, c.NaoLidas, c.MotivoEscalada);
}

/// <summary>Conversa inexistente ou de outra empresa: 404, sem vazar existência.</summary>
public sealed class ConversaNaoEncontradaException(Guid conversaId)
    : Exception($"Conversa {conversaId} não encontrada.")
{
    public Guid ConversaId { get; } = conversaId;
}

/// <summary>
/// Texto livre fora da janela de atendimento do canal (24 h no WhatsApp): o domínio recusou ou a Meta
/// devolveu 131047. Nada é gravado como enviado; o caminho é um modelo aprovado.
/// </summary>
public sealed class ForaDaJanelaAtendimentoException(string mensagem, Exception? inner = null)
    : Exception(mensagem, inner)
{
    public const string Codigo = "fora_da_janela_24h";
    public const string Sugestao = "template";
}

/// <summary>
/// O canal recusou ou falhou no envio por outro motivo (rede, token, erro da Meta). <see cref="Mensagem"/> é a
/// mensagem gravada como falhou (#1396), com o id que o console usa para reenviar.
/// </summary>
public sealed class FalhaEnvioCanalException(string mensagem, Exception inner, MensagemAtendimentoResult? gravada = null)
    : Exception(mensagem, inner)
{
    public MensagemAtendimentoResult? Mensagem { get; } = gravada;
}
