namespace EasyStock.Domain.Sales;

/// <summary>
/// Máquina de estados do agregado <see cref="Entities.Pedido"/>. Centraliza
/// em um lugar só: transições válidas, status considerados "abertos" (em curso),
/// status finais, e status que sinalizam estoque descontado.
///
/// <para>
/// Use <see cref="EnsureTransicaoValida"/> antes de mudar status no agregado.
/// Esse método garante que <see cref="TransicaoInvalidaException"/> seja lançada
/// na borda do agregado, não no meio da lógica de aplicação.
/// </para>
///
/// <para>
/// Reflete fielmente o comportamento atual do ERP (Casa da Baba em produção):
/// transições agora vivem no domínio em vez de uma matriz hardcoded dentro
/// de <c>AtualizarStatusPedidoUseCase</c>.
/// </para>
/// </summary>
public static class PedidoStateMachine
{
    /// <summary>
    /// Transições válidas: estado de origem → conjunto de destinos permitidos.
    ///
    /// <list type="bullet">
    ///   <item>Aguardando → {Preparando, Cancelado}</item>
    ///   <item>Preparando → {Pronto, Cancelado}</item>
    ///   <item>Pronto → {SaiuParaEntrega, Entregue, Cancelado}</item>
    ///   <item>SaiuParaEntrega → {Entregue, Cancelado}  (S12)</item>
    ///   <item>Entregue → {Cancelado}  (cancela pós-entrega devolve estoque)</item>
    ///   <item>Cancelado → ∅</item>
    ///   <item>Rascunho → {AguardandoPagamento, Cancelado}  (Storefront ADR-0014)</item>
    ///   <item>AguardandoPagamento → {Aguardando, AguardandoAprovacaoBaba, Cancelado}  (Storefront ADR-0014)</item>
    ///   <item>AguardandoAprovacaoBaba → {AprovadoBaba, Cancelado}  (Storefront TASK-EZ-APROVAR-001)</item>
    ///   <item>AprovadoBaba → {Preparando, Cancelado}  (Storefront: aprovação → fila ERP)</item>
    ///   <item>AguardandoAceiteCanal → {Aguardando, Cancelado}  (pedido de canal, iFood #3861)</item>
    /// </list>
    /// </summary>
    public static IReadOnlyDictionary<StatusPedido, IReadOnlySet<StatusPedido>> Transicoes { get; } =
        new Dictionary<StatusPedido, IReadOnlySet<StatusPedido>>
        {
            [StatusPedido.Aguardando] = new HashSet<StatusPedido> { StatusPedido.Preparando, StatusPedido.Cancelado },
            [StatusPedido.Preparando] = new HashSet<StatusPedido> { StatusPedido.Pronto, StatusPedido.Cancelado },
            [StatusPedido.Pronto] = new HashSet<StatusPedido>
            {
                StatusPedido.SaiuParaEntrega, StatusPedido.Entregue, StatusPedido.Cancelado,
            },
            [StatusPedido.SaiuParaEntrega] = new HashSet<StatusPedido> { StatusPedido.Entregue, StatusPedido.Cancelado },
            [StatusPedido.Entregue] = new HashSet<StatusPedido> { StatusPedido.Cancelado },
            [StatusPedido.Cancelado] = new HashSet<StatusPedido>(),
            // Storefront checkout flow (ADR-0014)
            [StatusPedido.Rascunho] = new HashSet<StatusPedido> { StatusPedido.AguardandoPagamento, StatusPedido.Cancelado },
            [StatusPedido.AguardandoPagamento] = new HashSet<StatusPedido>
            {
                StatusPedido.Aguardando, StatusPedido.AguardandoAprovacaoBaba, StatusPedido.Cancelado,
            },
            // Storefront approval flow (TASK-EZ-APROVAR-001)
            [StatusPedido.AguardandoAprovacaoBaba] = new HashSet<StatusPedido>
            {
                StatusPedido.AprovadoBaba, StatusPedido.Cancelado,
            },
            [StatusPedido.AprovadoBaba] = new HashSet<StatusPedido>
            {
                StatusPedido.Preparando, StatusPedido.Cancelado,
            },
            // Pedido de canal (iFood, #3861): o aceite leva à fila da cozinha; nada leva a este status depois de criado.
            [StatusPedido.AguardandoAceiteCanal] = new HashSet<StatusPedido>
            {
                StatusPedido.Aguardando, StatusPedido.Cancelado,
            },
        };

    /// <summary>
    /// Status que indicam pedido "em curso". Usado por
    /// <see cref="Application.Ports.Output.Persistence.IPedidoRepository.ExistemPedidosAbertosComProdutoAsync"/>
    /// pra bloquear inativação de produto que orfanaria itens em produção.
    /// Inclui estados do fluxo Storefront (ADR-0014) que ainda consomem capacidade.
    /// </summary>
    public static IReadOnlySet<StatusPedido> Abertos { get; } =
        new HashSet<StatusPedido>
        {
            StatusPedido.Aguardando, StatusPedido.Preparando, StatusPedido.Pronto,
            StatusPedido.SaiuParaEntrega, StatusPedido.Rascunho, StatusPedido.AguardandoPagamento,
            StatusPedido.AguardandoAprovacaoBaba, StatusPedido.AprovadoBaba, StatusPedido.AguardandoAceiteCanal,
        };

    /// <summary>
    /// Pedido de canal ainda em andamento: segura a troca e a desconexao da loja (B-6, #3985). Conjunto proprio, nao
    /// <see cref="Abertos"/>, que serve a outra regra. Status novo do enum precisa ser classificado no teste que percorre o enum.
    /// </summary>
    public static IReadOnlySet<StatusPedido> EmAndamentoNoCanal { get; } =
        new HashSet<StatusPedido>
        {
            StatusPedido.Aguardando, StatusPedido.Preparando, StatusPedido.Pronto,
            StatusPedido.SaiuParaEntrega, StatusPedido.AguardandoAceiteCanal,
        };

    /// <summary>
    /// Status em que um pedido pode nascer (#2174): o fluxo do ERP começa em Aguardando, o checkout
    /// pago do storefront em Rascunho (ADR-0014) e o cardápio guest em AguardandoAprovacaoBaba.
    /// </summary>
    public static IReadOnlySet<StatusPedido> Entradas { get; } =
        new HashSet<StatusPedido>
        {
            StatusPedido.Aguardando, StatusPedido.Rascunho, StatusPedido.AguardandoAprovacaoBaba,
            StatusPedido.AguardandoAceiteCanal,
        };

    /// <summary>Origens de pedido importado de canal externo: as únicas que podem nascer em <see cref="StatusPedido.AguardandoAceiteCanal"/>.</summary>
    public static IReadOnlySet<string> OrigensDeCanal { get; } =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { CanalDoPedido.Ifood };

    /// <summary>Status terminais — não há mais transição saindo.</summary>
    public static IReadOnlySet<StatusPedido> Finais { get; } =
        new HashSet<StatusPedido> { StatusPedido.Entregue, StatusPedido.Cancelado };

    /// <summary>
    /// Status nos quais o estoque do pedido já está descontado. Usado por
    /// <c>PedidoEstoqueIntegrationService</c> pra decidir entre desconto novo
    /// ou devolução na transição.
    /// </summary>
    public static IReadOnlySet<StatusPedido> ComEstoqueDescontado { get; } =
        new HashSet<StatusPedido> { StatusPedido.Pronto, StatusPedido.SaiuParaEntrega, StatusPedido.Entregue };

    /// <summary>
    /// Status "pré-operacionais": o pedido ainda não entrou na fila de trabalho — está
    /// sendo montado (<see cref="StatusPedido.Rascunho"/>), aguardando o pagamento online
    /// do checkout (<see cref="StatusPedido.AguardandoPagamento"/>) ou a confirmação da loja
    /// (<see cref="StatusPedido.AguardandoAprovacaoBaba"/>, do cardápio guest, que nem cobra
    /// online). Não se registra pagamento manual aqui: primeiro o pedido é aprovado/entra no
    /// fluxo, depois se recebe. Espelhado no cockpit (PRE_OPERACIONAL em pedidos-cockpit.js),
    /// issue 862.
    /// </summary>
    public static IReadOnlySet<StatusPedido> PreOperacionais { get; } =
        new HashSet<StatusPedido>
        {
            StatusPedido.Rascunho, StatusPedido.AguardandoPagamento, StatusPedido.AguardandoAprovacaoBaba,
            StatusPedido.AguardandoAceiteCanal,
        };

    /// <summary>
    /// M2.5 (#1502): pedido firme que ainda vai consumir estoque. É o <see cref="Abertos"/> sem o
    /// que já descontou (<see cref="ComEstoqueDescontado"/>) e sem o pré-operacional. Entra na
    /// sugestão de produção como demanda.
    /// </summary>
    public static IReadOnlySet<StatusPedido> DemandaAConsumir { get; } =
        new HashSet<StatusPedido> { StatusPedido.Aguardando, StatusPedido.Preparando, StatusPedido.AprovadoBaba };

    /// <summary>
    /// Pode registrar pagamento manual? Só quando o pedido já é operacional — nunca em
    /// estado <see cref="PreOperacionais">pré-operacional</see> (montagem / pagamento-online
    /// pendente / aprovação do cardápio) nem em pedido cancelado, cujo valor o caixa ignora
    /// (#1506). Guarda de causa-raiz contra pagamento-fantasma.
    /// </summary>
    public static bool AceitaPagamento(StatusPedido status)
        => !PreOperacionais.Contains(status) && status != StatusPedido.Cancelado;

    /// <summary>
    /// Status em que um pagamento registrado à mão ainda pode ser desfeito (S11): o pedido está na
    /// fila e o preparo não começou. É uma compensação, fora de <see cref="Transicoes"/>: a troca de
    /// status genérica nunca devolve um pedido para <see cref="StatusPedido.AguardandoPagamento"/>.
    /// </summary>
    public static IReadOnlySet<StatusPedido> SemPreparoIniciado { get; } =
        new HashSet<StatusPedido> { StatusPedido.Aguardando, StatusPedido.AprovadoBaba };

    public static bool PodeDesfazerPagamento(StatusPedido status) => SemPreparoIniciado.Contains(status);

    public static bool PodeTransicionar(StatusPedido de, StatusPedido para)
        => Transicoes.TryGetValue(de, out var destinos) && destinos.Contains(para);

    /// <summary>
    /// Lança <see cref="TransicaoInvalidaException"/> se a transição não for
    /// permitida. Idempotência (de == para) NÃO é validada aqui — fica
    /// responsabilidade do caller decidir se trata como no-op ou erro.
    /// </summary>
    public static void EnsureTransicaoValida(StatusPedido de, StatusPedido para)
    {
        if (!PodeTransicionar(de, para))
            throw new TransicaoInvalidaException(de, para);
    }

    private static readonly StatusPedido[] LinhaDaCozinha = [StatusPedido.Preparando, StatusPedido.Pronto];

    /// <summary>
    /// Passos para levar o pedido de <paramref name="de"/> até <paramref name="para"/> quando quem pede
    /// só sabe o destino (#1543: o aparelho junta os toques feitos sem rede e manda só o último status).
    /// Atravessa apenas a linha da cozinha (<see cref="StatusPedido.Preparando"/>,
    /// <see cref="StatusPedido.Pronto"/>): pagamento e aprovação têm dono e nunca são pulados nem
    /// dados por feitos, então do pedido <see cref="PreOperacionais">pré-operacional</see> só sai o
    /// cancelamento. Vazio quando o pedido já está lá; <c>null</c> quando não há caminho.
    /// </summary>
    public static IReadOnlyList<StatusPedido>? CaminhoPelaCozinha(StatusPedido de, StatusPedido para)
    {
        if (de == para) return [];
        if (PreOperacionais.Contains(de) && para != StatusPedido.Cancelado) return null;

        var passos = new List<StatusPedido>();
        var atual = de;
        foreach (var meio in LinhaDaCozinha)
        {
            if (PodeTransicionar(atual, para)) break;
            if (!PodeTransicionar(atual, meio)) continue;
            passos.Add(meio);
            atual = meio;
        }
        if (!PodeTransicionar(atual, para)) return null;

        passos.Add(para);
        return passos;
    }

    public static bool EstaFinalizado(StatusPedido status) => Finais.Contains(status);
    public static bool DescontaEstoque(StatusPedido status) => ComEstoqueDescontado.Contains(status);
}
