using System.Globalization;
using EasyStock.Application.Ports.Output.Persistence.Pagamentos;
using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Domain.Entities.Storefront;
using EasyStock.Domain.Exceptions.Storefront;
using EasyStock.Domain.Sales;
using PedidoEntity = EasyStock.Domain.Entities.Pedido;

namespace EasyStock.Application.UseCases.Storefront.Pedidos;

/// <summary>
/// Lista os pedidos do cliente storefront autenticado dentro do tenant do
/// <see cref="Domain.Entities.Storefront.Storefront"/>, ordenados por
/// <c>CriadoEm DESC</c>. Consumido pelo endpoint <c>GET /api/storefront/{slug}/pedidos</c>.
///
/// <para>
/// <strong>Filtros aplicados:</strong>
/// </para>
/// <list type="bullet">
///   <item><c>EmpresaId = storefront.EmpresaId</c></item>
///   <item><c>ClienteId = input.ClienteId</c> (do cookie de sessão)</item>
///   <item><c>Origem = "storefront"</c></item>
///   <item><c>Status != "rascunho"</c> (pedido em rascunho ainda não é visível pro cliente)</item>
/// </list>
///
/// <para>
/// <strong>Anti-N+1:</strong> 3 queries totais — pedidos+itens (1 com Include),
/// avaliações por PedidoIds (1), vagas+janelas por PedidoIds (1).
/// </para>
///
/// <para>
/// <strong>Limitações conhecidas (MVP):</strong>
/// </para>
/// <list type="bullet">
///   <item><c>Endereco</c> sempre null — o checkout atual não snapshota endereço de entrega no Pedido (ver TASK-EZ-PEDIDOS-002).</item>
///   <item><c>InitPointUrl</c> null na listagem; o acompanhamento de um pedido traz o link pendente (#1865).</item>
/// </list>
/// </summary>
public sealed class ListarPedidosClienteUseCase(
    IStorefrontRepository storefrontRepository,
    IPedidoStorefrontRepository pedidoRepository,
    IPedidoAvaliacaoRepository avaliacaoRepository,
    IVagaOcupadaRepository vagaOcupadaRepository,
    ILogger<ListarPedidosClienteUseCase> logger,
    IContaReceberRepository? contas = null)
{
    private const int DefaultLimit = 20;
    private const int MaxLimit = 50;
    private const int MinLimit = 1;

    public async Task<ListarPedidosClienteResult> ExecuteAsync(
        ListarPedidosClienteInput input,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(input);

        if (input.ClienteId == Guid.Empty)
            throw new ArgumentException("ClienteId obrigatório.", nameof(input));

        var limit = ClampLimit(input.Limit);

        // ── Resolver storefront ───────────────────────────────────────────
        var storefront = await storefrontRepository.GetBySlugAsync(input.Slug, ct);
        if (storefront is null || !storefront.Ativo)
            throw new StorefrontNaoEncontradoException(input.Slug);

        // ── Carregar pedidos do cliente (+ itens) ─────────────────────────
        var pedidos = await pedidoRepository.ListarPorClienteAsync(
            storefront.EmpresaId, input.ClienteId, limit, ct);

        if (pedidos.Count == 0)
        {
            logger.LogInformation(
                "ListarPedidosCliente vazio empresaId={EmpresaId} clienteId={ClienteId}",
                storefront.EmpresaId, input.ClienteId);
            return new ListarPedidosClienteResult(Array.Empty<PedidoStorefrontDto>());
        }

        var pedidoIds = pedidos.Select(p => p.Id).ToArray();

        // ── Lookups em lote: avaliações + vagas+janelas (anti-N+1) ─────
        // Um depois do outro (#1725): os dois repositórios dividem o DbContext do escopo, que recusa duas
        // consultas ao mesmo tempo.
        var avaliacoes = await avaliacaoRepository.GetByPedidoIdsAsync(pedidoIds, ct);
        var vagas = await vagaOcupadaRepository.GetByPedidoIdsAsync(storefront.EmpresaId, pedidoIds, ct);

        // #3802: a baixa da conta a receber do pedido também paga; uma leitura para a página toda.
        var baixas = contas is null ? [] : await contas.RecebidoDasContasDosPedidosAsync(storefront.EmpresaId, pedidoIds, ct);

        // ── Montar DTOs ──────────────────────────────────────────────────
        var resultado = new List<PedidoStorefrontDto>(pedidos.Count);
        foreach (var pedido in pedidos)
        {
            avaliacoes.TryGetValue(pedido.Id, out var avaliacao);
            vagas.TryGetValue(pedido.Id, out var vagaInfo);

            resultado.Add(MapearParaDto(pedido, avaliacao, vagaInfo, recebidoDaConta: baixas.GetValueOrDefault(pedido.Id)));
        }

        logger.LogInformation(
            "ListarPedidosCliente ok empresaId={EmpresaId} clienteId={ClienteId} total={Total} limit={Limit}",
            storefront.EmpresaId, input.ClienteId, resultado.Count, limit);

        return new ListarPedidosClienteResult(resultado);
    }

    // ── Helpers ───────────────────────────────────────────────────────────

    private static int ClampLimit(int? raw)
    {
        if (raw is null || raw.Value <= 0) return DefaultLimit;
        return Math.Min(raw.Value, MaxLimit);
    }

    /// <summary>Link da cobrança online pendente e não vencida do pedido (#1865); null sem o que pagar.</summary>
    internal static async Task<string?> LinkPendenteAsync(ICobrancaPedidoRepository? cobrancas, PedidoEntity pedido,
        DateTime agora, CancellationToken ct)
    {
        if (cobrancas is null) return null;
        var lista = await cobrancas.ListarDoPedidoAsync(pedido.EmpresaId, pedido.Id, ct);
        return lista.LastOrDefault(c => c.EstaPendente && c.EhOnline && !c.Venceu(agora) && c.LinkPagamento is not null)?.LinkPagamento;
    }

    internal static PedidoStorefrontDto MapearParaDto(
        PedidoEntity pedido,
        PedidoAvaliacao? avaliacao,
        (VagaOcupada Vaga, JanelaEntrega Janela) vagaInfo,
        string? linkPagamento = null,
        decimal recebidoDaConta = 0m)
    {
        // Item de frete = PedidoItem.EhLinhaDeFrete (a única definição). Snapshot, então pode haver pedido legado sem
        // item de frete.
        var itemFrete = pedido.Itens.FirstOrDefault(i => i.EhLinhaDeFrete);

        var itensProdutos = pedido.Itens
            .Where(i => i != itemFrete)
            .Select(i => new PedidoStorefrontItemDto(
                Nome: i.Nome,
                Qtd: (int)Math.Round(i.Quantidade, MidpointRounding.AwayFromZero),
                PrecoCentavos: ToCentavos(i.PrecoUnitario),
                Descricao: i.VariacaoRotuloSnapshot,
                CardapioItemId: i.CardapioItemId))
            .ToList();

        var freteCentavos = itemFrete is null
            ? 0L
            : ToCentavos(itemFrete.Subtotal);

        var subtotalCentavos = itensProdutos.Sum(i => i.PrecoCentavos * i.Qtd);
        var totalCentavos = ToCentavos((decimal)pedido.Total);

        PedidoStorefrontJanelaDto? janelaDto = null;
        if (vagaInfo.Janela is not null)
        {
            janelaDto = new PedidoStorefrontJanelaDto(
                Data: vagaInfo.Vaga.DataEntrega,
                HoraInicio: vagaInfo.Janela.HoraInicio.ToString("HH:mm", CultureInfo.InvariantCulture),
                HoraFim: vagaInfo.Janela.HoraFim.ToString("HH:mm", CultureInfo.InvariantCulture),
                Label: vagaInfo.Janela.Label);
        }

        PedidoStorefrontAvaliacaoDto? avaliacaoDto = null;
        if (avaliacao is not null && !avaliacao.OcultadoEm.HasValue)
        {
            avaliacaoDto = new PedidoStorefrontAvaliacaoDto(
                Estrelas: avaliacao.Estrelas,
                Comentario: avaliacao.Comentario,
                Resultado: avaliacao.Resultado?.ToString().ToLowerInvariant());
        }

        // Motivo de cancelamento: prioriza mensagem ao cliente (texto humano),
        // fallback pra MotivoRecusa canônico ("estoque_insuficiente" etc).
        string? motivoCancelamento = null;
        if (StatusPedidoMapper.TryParse(pedido.Status, out var statusEnum)
            && statusEnum == StatusPedido.Cancelado)
        {
            motivoCancelamento = !string.IsNullOrWhiteSpace(pedido.MensagemRecusaCliente)
                ? pedido.MensagemRecusaCliente
                : pedido.MotivoRecusa;
        }

        // Pagamento confirmado: o mais antigo de Pedido.Pagamentos (Include no repo).
        // Sem Include / sem pagamento → coleção vazia → null (graceful).
        PedidoStorefrontPagamentoDto? pagamentoDto = null;
        var pagamento = pedido.Pagamentos.OrderBy(p => p.PagoEm).FirstOrDefault();
        if (pagamento is not null)
        {
            pagamentoDto = new PedidoStorefrontPagamentoDto(
                Metodo: pagamento.Metodo,
                ConfirmadoEm: DateTime.SpecifyKind(pagamento.PagoEm, DateTimeKind.Utc));
        }

        // Historico: stepKey -> primeiro OcorridoEm do evento que levou aquele marco.
        // Sem Include Eventos / sem eventos relevantes → null (graceful).
        IReadOnlyDictionary<string, DateTime>? historicoDto = null;
        if (pedido.Eventos.Count > 0)
        {
            var hist = new Dictionary<string, DateTime>(StringComparer.Ordinal);
            foreach (var ev in pedido.Eventos.OrderBy(e => e.OcorridoEm))
            {
                var stepKey = StepKeyDoStatus(ev.StatusNovo);
                if (stepKey is not null && !hist.ContainsKey(stepKey))
                    hist[stepKey] = DateTime.SpecifyKind(ev.OcorridoEm, DateTimeKind.Utc);
            }
            if (hist.Count > 0) historicoDto = hist;
        }

        return new PedidoStorefrontDto(
            PedidoId: pedido.Id,
            CriadoEm: DateTime.SpecifyKind(pedido.CriadoEm, DateTimeKind.Utc),
            Status: StatusToContract(pedido.Status),
            Itens: itensProdutos,
            SubtotalCentavos: subtotalCentavos,
            FreteCentavos: freteCentavos,
            TotalCentavos: totalCentavos,
            JanelaEntrega: janelaDto,
            Endereco: null,         // MVP: ver TASK-EZ-PEDIDOS-002
            Avaliacao: avaliacaoDto,
            InitPointUrl: linkPagamento,
            MotivoCancelamento: motivoCancelamento,
            Pagamento: pagamentoDto,
            Historico: historicoDto,
            // #2813: o quitado do histórico não tem pagamento. Pago é o total menos o que falta pela regra do domínio
            // (o site calcula o restante por TotalCentavos - PagoCentavos); o excedente deliberado segue valendo.
            PagoCentavos: ToCentavos(Math.Max(pedido.TotalPago, pedido.Total.Valor - Math.Max(0m, pedido.AReceberPelosPagamentos - recebidoDaConta))),
            DescontoCentavos: ToCentavos(pedido.Desconto));
    }

    /// <summary>
    /// Converte o status interno (string lowercase canônica do <see cref="StatusPedidoMapper"/>)
    /// para o PascalCase que o frontend casa via map (ver fixture
    /// <c>casa-da-baba/src/api/fixtures/meus-pedidos-sucesso.json</c>).
    /// </summary>
    internal static string StatusToContract(string statusInterno) =>
        // Deriva do vocabulário canônico (StatusPedidoVocabulario, issue 863) — fonte única
        // do contrato do cliente. String desconhecida passa crua pra não esconder bug.
        StatusPedidoMapper.TryParse(statusInterno, out var status)
            ? StatusPedidoVocabulario.ContratoCliente(status)
            : statusInterno;

    /// <summary>
    /// Mapeia o status interno (StatusNovo de um <c>PedidoEvento</c>) para a chave do passo
    /// da timeline do frontend. Null para status sem marco visível (rascunho,
    /// aguardando_pagamento, cancelado).
    /// </summary>
    internal static string? StepKeyDoStatus(string? statusInterno) => statusInterno switch
    {
        StatusPedidoMapper.AguardandoAprovacaoBaba => "pagamento",  // pagamento confirmado
        StatusPedidoMapper.AprovadoBaba => "aprovacao",             // a Baba confirmou
        StatusPedidoMapper.Aguardando => "preparo",
        StatusPedidoMapper.Preparando => "preparo",
        StatusPedidoMapper.Pronto => "finalizando",                 // o "Finalizando" do site (#1927)
        StatusPedidoMapper.SaiuParaEntrega => "entrega",            // saiu para entrega
        StatusPedidoMapper.Entregue => "entregue",
        _ => null,
    };

    /// <summary>Conversão decimal (BRL) → long (centavos). Round half-away (mesma regra do checkout).</summary>
    internal static long ToCentavos(decimal valor) =>
        (long)Math.Round(valor * 100m, MidpointRounding.AwayFromZero);
}
