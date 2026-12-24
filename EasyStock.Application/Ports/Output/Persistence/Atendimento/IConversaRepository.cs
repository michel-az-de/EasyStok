using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Domain.ValueObjects;

namespace EasyStock.Application.Ports.Output.Persistence.Atendimento;

/// <summary>Conversa com as ultimas N mensagens em ordem cronologica (a mais nova por ultimo).</summary>
public sealed record ConversaComMensagens(Conversa Conversa, IReadOnlyList<Mensagem> Mensagens);

/// <summary>
/// #3972: de onde veio a conversa, sem o que é sensível: o id de clique vira só <paramref name="TemIdClique"/>.
/// Nulo quando a conversa não guarda origem.
/// </summary>
public sealed record OrigemContato(
    string Plataforma, string Via, string? Fonte, string? Meio, string? Campanha, string? TituloAnuncio, bool TemIdClique)
{
    public static OrigemContato? De(OrigemAnuncio? o) => o is null ? null
        : new(o.Plataforma, o.Via, o.Fonte, o.Meio, o.Campanha, o.TituloAnuncio, o.TipoIdClique is not null);
}

/// <summary>
/// Linha da inbox do console (S07): as colunas da conversa que o resumo mostra, o texto da ultima mensagem,
/// quando houver, e o status do pedido em andamento. Sem o <c>ContextoJson</c> de proposito (#1575): a
/// inbox faz polling e nao mostra o contexto. <c>Assunto</c> (#1432) e o do ultimo e-mail recebido, so no canal E-mail.
/// </summary>
public sealed record ConversaInboxItem(
    Guid Id,
    Guid EmpresaId,
    CanalConversa Canal,
    string ContatoIdExterno,
    string? ContatoNome,
    Guid? ClienteId,
    SituacaoConversa Situacao,
    int NaoLidas,
    DateTime UltimaMensagemEm,
    DateTime? UltimaMensagemEntradaEm,
    Guid? PedidoEmAndamentoId,
    Guid? AssumidaPorUsuarioId,
    string? MotivoEscalada,
    string? UltimaMensagemTexto,
    bool AguardaResposta,
    string? AssumidaPorNome = null,
    string? PedidoStatus = null,
    long NumeroComanda = 0,
    string? Assunto = null,
    string? FotoClienteChave = null,
    long VinculoRevisao = 0,
    bool VinculoEmRevisao = false,
    bool? TemPedido = null,
    OrigemContato? Origem = null,
    DateTime? IniciadaEm = null,
    DateTime? UltimaPalavraEm = null,
    bool? PedidoDoSite = null,
    DateTime? PedidoLinkExpiraEm = null)
{
    /// <summary>Linha a partir da entidade carregada. Sem <paramref name="aguardaResposta"/> vale a regra do dominio.</summary>
    public static ConversaInboxItem De(Conversa c, string? ultimaMensagemTexto, bool? aguardaResposta = null, string? assumidaPorNome = null, string? pedidoStatus = null) => new(
        c.Id, c.EmpresaId, c.Canal, c.ContatoIdExterno, c.ContatoNome, c.ClienteId, c.Situacao, c.NaoLidas,
        c.UltimaMensagemEm, c.UltimaMensagemEntradaEm, c.PedidoEmAndamentoId, c.AssumidaPorUsuarioId, c.MotivoEscalada,
        ultimaMensagemTexto, aguardaResposta ?? c.AguardaResposta, assumidaPorNome, pedidoStatus, c.NumeroComanda, c.Assunto,
        VinculoRevisao: c.VinculoRevisao, VinculoEmRevisao: c.VinculoEmRevisao, Origem: OrigemContato.De(c.OrigemAnuncio), IniciadaEm: c.IniciadaEm);
}

/// <summary>Mensagem que não chegou ao cliente, com a conversa dela (S59).</summary>
public sealed record MensagemNaoEntregue(Conversa Conversa, Mensagem Mensagem);

/// <summary>Conversa aberta e parada candidata ao encerramento noturno (de qualquer empresa).</summary>
public sealed record ConversaVencida(Guid EmpresaId, Guid ConversaId);

/// <summary>Filtro por responsavel da inbox (S41): <c>UsuarioId</c> nulo = conversas sem ninguem.</summary>
public sealed record FiltroResponsavel(Guid? UsuarioId)
{
    public static readonly FiltroResponsavel Ninguem = new((Guid?)null);
}

/// <summary>
/// Persistencia do agregado Conversa/Mensagem (S04, ADR-0050). Toda consulta recebe o
/// <c>empresaId</c> e o poe no WHERE alem do filtro global e do RLS (ADR-0010, defesa em
/// profundidade). O commit e do <see cref="IUnitOfWork"/>; aqui so se enfileira.
/// </summary>
public interface IConversaRepository
{
    Task<Guid?> ObterIdPorPedidoAsync(Guid empresaId, Guid pedidoId, CancellationToken ct = default);

    Task<Conversa?> ObterAbertaPorClienteNoCanalAsync(Guid empresaId, Guid clienteId, CanalConversa canal, CancellationToken ct = default);

    Task TravarContatoAsync(Guid empresaId, string contato, CancellationToken ct = default);

    Task<Conversa?> ObterPorIdAsync(Guid empresaId, Guid id, CancellationToken ct = default);

    /// <summary>Trava a linha e relê o estado atual para reabertura, antes de qualquer alteração. Exige transação explícita.</summary>
    Task<Conversa?> ObterPorIdComLockAsync(Guid empresaId, Guid id, CancellationToken ct = default);

    /// <summary>
    /// Trava a linha da conversa (<c>SELECT ... FOR UPDATE</c>) e devolve o <c>PedidoEmAndamentoId</c>
    /// lido do banco nesse instante, não o da entidade rastreada (#1238). Exige transação explícita
    /// aberta: o lock dura até o commit e serializa a geração de pedido da mesma conversa.
    /// </summary>
    Task<Guid?> TravarParaPedidoAsync(Guid empresaId, Guid id, CancellationToken ct = default);

    /// <summary>
    /// Situacao gravada no banco, sem tracking (nulo se a conversa nao existe). Quem envia rele
    /// antes: a dona pode ter assumido enquanto isso (#1288).
    /// </summary>
    Task<SituacaoConversa?> ObterSituacaoAsync(Guid empresaId, Guid id, CancellationToken ct = default);

    /// <summary>Conversa nao encerrada do contato no canal. O <paramref name="contatoIdExterno"/> e normalizado conforme o canal.</summary>
    Task<Conversa?> ObterAbertaPorContatoAsync(Guid empresaId, CanalConversa canal, string contatoIdExterno, CancellationToken ct = default);

    /// <summary>
    /// #1765-5: a conversa encerrada mais recente do contato no canal (mesmas grafias de <see cref="ObterAbertaPorContatoAsync"/>),
    /// para a entrada depois do encerramento voltar ao atendimento que ainda tem pedido em andamento.
    /// </summary>
    Task<Conversa?> ObterUltimaEncerradaPorContatoAsync(Guid empresaId, CanalConversa canal, string contatoIdExterno, CancellationToken ct = default);

    Task<ConversaComMensagens?> ObterComMensagensAsync(Guid empresaId, Guid id, int ultimasN, CancellationToken ct = default);

    /// <summary>Mais recentes primeiro (por <c>UltimaMensagemEm</c>), paginado.</summary>
    Task<IReadOnlyList<Conversa>> ListarAsync(
        Guid empresaId,
        SituacaoConversa? situacao,
        int pagina,
        int tamanhoPagina,
        CancellationToken ct = default);

    /// <summary>
    /// Inbox do console (S07): mais recentes primeiro, com o texto da ultima mensagem.
    /// <paramref name="busca"/> filtra por nome ou identificador do contato (sem diferenciar caixa).
    /// <paramref name="responsavel"/> nulo nao filtra (S41).
    /// </summary>
    Task<IReadOnlyList<ConversaInboxItem>> ListarInboxAsync(
        Guid empresaId,
        SituacaoConversa? situacao,
        string? busca,
        FiltroResponsavel? responsavel,
        int pagina,
        int tamanhoPagina,
        CancellationToken ct = default);

    /// <summary>
    /// Historico paginado para tras (S07): as <paramref name="limite"/> mensagens anteriores a
    /// <paramref name="antesDe"/> (ou as ultimas, sem cursor), em ordem cronologica.
    /// </summary>
    Task<IReadOnlyList<Mensagem>> ListarMensagensAsync(
        Guid empresaId,
        Guid conversaId,
        DateTime? antesDe,
        int limite,
        CancellationToken ct = default);

    /// <summary>Mensagens depois de <paramref name="depoisDe"/> (ou as primeiras, sem cursor), em ordem cronologica (S36).</summary>
    Task<IReadOnlyList<Mensagem>> ListarMensagensDepoisAsync(
        Guid empresaId,
        Guid conversaId,
        DateTime? depoisDe,
        int limite,
        CancellationToken ct = default);

    Task<IReadOnlyList<Conversa>> ListarPorClienteAsync(Guid empresaId, Guid clienteId, int max = 5, CancellationToken ct = default);

    /// <summary>Lookup pelo <c>wamid</c> (idempotencia do webhook e callbacks de status).</summary>
    Task<Mensagem?> ObterMensagemPorExternoIdAsync(Guid empresaId, string externoId, CancellationToken ct = default);

    /// <summary>Mensagem da conversa na empresa (mídia do console, #1287); de outra empresa ou conversa, nula.</summary>
    Task<Mensagem?> ObterMensagemAsync(Guid empresaId, Guid conversaId, Guid mensagemId, CancellationToken ct = default);

    /// <summary>
    /// #1599: trava a linha da mensagem (<c>FOR UPDATE</c>) e devolve o estado gravado agora, mesmo que a instância
    /// já esteja rastreada no escopo. Exige transação explícita.
    /// </summary>
    Task<Mensagem?> ObterMensagemComLockAsync(Guid empresaId, Guid conversaId, Guid mensagemId, CancellationToken ct = default);

    /// <summary>
    /// S57: trava (<c>FOR UPDATE SKIP LOCKED</c>) até <paramref name="limite"/> mensagens com reenvio vencido, de
    /// todas as empresas. Exige bypass de RLS e transação explícita.
    /// </summary>
    Task<IReadOnlyList<Mensagem>> ListarReenviosVencidosComLockAsync(DateTime agora, int limite, CancellationToken ct = default);

    /// <summary>
    /// #1562: trava (<c>FOR UPDATE SKIP LOCKED</c>) até <paramref name="limite"/> intenções de modelo aprovado que
    /// seguem pendentes e foram gravadas antes de <paramref name="gravadaAntesDe"/>, de todas as empresas. Exige
    /// bypass de RLS e transação explícita.
    /// </summary>
    Task<IReadOnlyList<Mensagem>> ListarIntencoesModeloSemDesfechoComLockAsync(DateTime gravadaAntesDe, int limite, CancellationToken ct = default);

    /// <summary>
    /// #1397: trava (<c>FOR UPDATE SKIP LOCKED</c>) até <paramref name="limite"/> mensagens com anexo ainda não
    /// baixado e tentativa vencida, de todas as empresas. Exige bypass de RLS e transação explícita.
    /// </summary>
    Task<IReadOnlyList<Mensagem>> ListarMidiasPendentesComLockAsync(DateTime agora, int limite, CancellationToken ct = default);

    /// <summary>
    /// S58: há mensagem esperando o cliente responder ao modelo de retomada desde <paramref name="desde"/>, do mesmo
    /// contato no canal ou do mesmo cliente (o WhatsApp grava o celular com e sem o nono dígito).
    /// </summary>
    Task<bool> ExisteAguardandoClienteAsync(
        Guid empresaId, CanalConversa canal, string contatoIdExterno, Guid? clienteId, DateTime desde, CancellationToken ct = default);

    /// <summary>
    /// S58: trava (<c>FOR UPDATE SKIP LOCKED</c>) mensagens que esperam o cliente e cujo contato (ou cliente) já
    /// escreveu depois da espera, de todas as empresas. Exige bypass de RLS e transação explícita.
    /// </summary>
    Task<IReadOnlyList<Mensagem>> ListarAguardandoComRespostaComLockAsync(int limite, CancellationToken ct = default);

    /// <summary>S59: mensagens de saída que falharam, mais recentes primeiro, com a conversa.</summary>
    Task<IReadOnlyList<MensagemNaoEntregue>> ListarNaoEntreguesAsync(Guid empresaId, int limite, CancellationToken ct = default);

    /// <summary>
    /// Encerramento noturno: conversas abertas, de todas as empresas, sem nenhuma mensagem (entrada ou saída) depois de
    /// <paramref name="semMensagemDesde"/> e sem pedido ainda em andamento. Se quem falou por último foi o cliente, só entra
    /// quando a última mensagem é anterior a <paramref name="clienteSemRespostaDesde"/>. Exige bypass de RLS; a regra é refeita sob trava.
    /// </summary>
    Task<IReadOnlyList<ConversaVencida>> ListarVencidasParaEncerrarAsync(DateTime semMensagemDesde, DateTime clienteSemRespostaDesde, int limite, CancellationToken ct = default);

    /// <summary>#4072: quando o cliente ou a loja falou por último, sem contar aviso automático; lê no tenant do escopo.</summary>
    Task<DateTime?> ObterUltimaPalavraEmAsync(Guid empresaId, Guid conversaId, CancellationToken ct = default);

    /// <summary>Quem falou por último foi o cliente? Lê no tenant do escopo.</summary>
    Task<bool> ClienteFalouPorUltimoAsync(Guid empresaId, Guid conversaId, CancellationToken ct = default);

    /// <summary>Mesma regra de "pedido em andamento segura a conversa" da listagem acima, para reler sob a trava (#3765).</summary>
    Task<bool> TemPedidoEmAndamentoAsync(Guid empresaId, Guid conversaId, CancellationToken ct = default);

    /// <summary>
    /// #3746: conversas <see cref="SituacaoConversa.Assumida"/> que pedem a equipe (cliente falou por último, pelo critério da inbox,
    /// ou sem responsável), como o <c>pulsoDoHall</c> do console. <c>Desde</c> é o instante mais antigo dessa espera; nulo se não há.
    /// </summary>
    Task<ConversasAguardando> ContarAguardandoAtendimentoAsync(Guid empresaId, CancellationToken ct = default);

    Task AddAsync(Conversa conversa, CancellationToken ct = default);

    Task AddMensagemAsync(Mensagem mensagem, CancellationToken ct = default);

    /// <summary>#3815: tira a linha do eco que o envio da própria mensagem absorveu; sai no mesmo commit que dá o id a ela.</summary>
    Task RemoverMensagemAsync(Mensagem mensagem, CancellationToken ct = default);

    /// <summary>
    /// #3838: a conversa tem alguma mensagem além de <paramref name="exceto"/>? Decide se a do eco ficou vazia. Considera as linhas
    /// pendentes do change tracker: a movida para esta conversa conta; a movida para outra ou a removida não conta, mesmo que o banco
    /// ainda a mostre aqui.
    /// </summary>
    Task<bool> ExisteOutraMensagemAsync(Guid empresaId, Guid conversaId, Guid exceto, CancellationToken ct = default);

    /// <summary>
    /// #3900: quando falou por último o cliente ou alguém da equipe (dona ou atendente) nesta conversa? Ignora nota de Sistema,
    /// agente e mensagem programada. Só o instante: não carrega a conversa. Nulo se ninguém falou. NÃO é
    /// <c>Conversa.UltimaMensagemEm</c>, que a escalada e a assunção também empurram.
    /// </summary>
    Task<DateTime?> ObterInstanteDaUltimaMensagemDePessoaAsync(Guid empresaId, Guid conversaId, CancellationToken ct = default);
}

/// <summary>#3746: quantas conversas esperam a equipe e desde quando a mais antiga espera.</summary>
public sealed record ConversasAguardando(int Quantidade, DateTime? Desde);
