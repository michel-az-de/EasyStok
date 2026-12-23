using EasyStock.Domain.Enums.Financeiro;
using EasyStock.Domain.Sales;
using EasyStock.Application.Common;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Domain.Defaults;
using EasyStock.Infra.Postgre.Data;
using Microsoft.Extensions.Caching.Distributed;
using System.Linq.Expressions;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace EasyStock.Infra.Postgre.Repositories;

/// <summary>Consultas de analytics para dashboard e movimentações.</summary>
internal sealed class DashboardAnalyticsQueries(EasyStockDbContext dbContext, IDistributedCache? cache = null)
{
    private Expression<Func<MovimentacaoEstoque, bool>> NaoEstornadaNemDeVendaCancelada =>
        MovimentacaoAnalyticsFiltros.NaoEstornadaNemDeVendaCancelada(dbContext);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private async Task<T?> GetCachedAsync<T>(string key)
    {
        if (cache is null) return default;
        var raw = await cache.GetStringAsync(key);
        return string.IsNullOrEmpty(raw) ? default : JsonSerializer.Deserialize<T>(raw, JsonOptions);
    }

    private async Task SetCachedAsync<T>(string key, T value, TimeSpan ttl)
    {
        if (cache is null) return;
        var serialized = JsonSerializer.Serialize(value, JsonOptions);
        await cache.SetStringAsync(key, serialized, new DistributedCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow = ttl
        });
    }

    // BUG-007 (#457): TTL reduzido de 5min -> 60s para minimizar a janela em que o
    // dashboard fica defasado apos uma entrada/saida de estoque (auditoria viu 50 un.
    // no dashboard apos +5). Mitigacao de baixo risco; a invalidacao por evento
    // (publicar na entrada e um handler limpar a chave analytics:dashboard:*) fica
    // como follow-up por exigir acoplamento cache<->use case.
    private static readonly TimeSpan DashboardTtl = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan MovimentacaoTtl = TimeSpan.FromMinutes(5);

    public async Task<DashboardResumo> GetDashboardResumoAsync(Guid empresaId, int periodoDias = 30, Guid? lojaId = null)
    {
        var cacheKey = $"analytics:dashboard:v3:{empresaId}:{periodoDias}:{lojaId}";
        var cached = await GetCachedAsync<DashboardResumo>(cacheKey);
        if (cached is not null) return cached;

        var ate = DateTime.UtcNow;
        var de = ate.AddDays(-periodoDias);

        // Estoque
        var estoqueQuery = dbContext.ItensEstoque
            .AsNoTracking()
            .Where(i => i.EmpresaId == empresaId && i.Status != StatusItemEstoque.Vencido);
        if (lojaId.HasValue)
            estoqueQuery = estoqueQuery.Where(i => i.LojaId == lojaId.Value);

        // BUG-05 (QA v1.10 #674): "estoque critico" = precisa repor = Critical + Esgotado (qty 0).
        // Antes contava qty<minima (incluia "Atencao"/Warn), divergindo do filtro /estoque?status=critico
        // (Critical-only, 4 itens) enquanto somava os Esgotados (6 no dashboard). Agora a contagem casa
        // com o filtro, que passa a incluir Esgotado (ver ItemEstoqueRepository.GetItensEstoquePaginadosAsync).
        var estoqueData = await estoqueQuery.GroupBy(_ => 1).Select(g => new
        {
            TotalSkus = g.Select(i => i.ProdutoId).Distinct().Count(),
            Quantidade = g.Sum(i => (decimal)i.QuantidadeAtual),
            ValorCusto = g.Sum(i => (decimal)i.CustoUnitario * (decimal)i.QuantidadeAtual),
            ValorVenda = g.Sum(i => ((decimal?)i.PrecoVendaSugerido ?? (decimal)i.CustoUnitario * OperacionalDefaults.FallbackMargemPrecoSugerido) * (decimal)i.QuantidadeAtual),
            AlertasBaixo = g.Count(i => StatusCriticos.Contains(i.Status))
        }).SingleOrDefaultAsync();

        var totalSkus = estoqueData?.TotalSkus ?? 0;
        var totalQtd = estoqueData?.Quantidade ?? 0;
        var valorCusto = estoqueData?.ValorCusto ?? 0m;
        var valorVenda = estoqueData?.ValorVenda ?? 0m;
        var alertasBaixo = estoqueData?.AlertasBaixo ?? 0;

        // Alertas de validade — janela canonica DiasVencimentoProximo (7d), a mesma do
        // filtro "Vencendo" do Estoque (ItemEstoqueRepository.AplicarFiltroVencendo) e do
        // realce vermelho da coluna Validade, pra contagem do card bater com a lista.
        // BUG-010 (#459): "vencendo" nao inclui lotes JA vencidos (Status==Vencido).
        // qty>0: so lotes acionaveis (com saldo), igual ao predicado do filtro.
        var cutoffValidade = DateTime.UtcNow.AddDays(OperacionalDefaults.DiasVencimentoProximo);
        var validadeQuery = dbContext.ItensEstoque.AsNoTracking()
            .Where(i => i.EmpresaId == empresaId && i.Status != StatusItemEstoque.Vencido
                && i.ValidadeEm != null && (DateTime?)i.ValidadeEm <= cutoffValidade
                && (decimal)i.QuantidadeAtual > 0);
        if (lojaId.HasValue)
            validadeQuery = validadeQuery.Where(i => i.LojaId == lojaId.Value);
        var alertasValidade = await validadeQuery.CountAsync();

        // Alertas de itens parados (30 dias sem movimento)
        var cutoffParado = DateTime.UtcNow.AddDays(-30);
        var paradosQuery = dbContext.ItensEstoque.AsNoTracking()
            .Where(i => i.EmpresaId == empresaId &&
                        (decimal)i.QuantidadeAtual > 0 &&
                        (i.UltimaMovimentacaoEm ?? i.EntradaEm) < cutoffParado);
        if (lojaId.HasValue)
            paradosQuery = paradosQuery.Where(i => i.LojaId == lojaId.Value);
        var alertasParados = await paradosQuery.CountAsync();

        // Alerta sanitario (#541, RDC 727): lotes JA vencidos (Status==Vencido) com saldo > 0.
        // Diferente do "vencendo" acima (ainda nao vencido); aqui o risco e vender produto
        // vencido. Nao afeta a valoracao (estoqueQuery ja exclui Vencido) — so vira alerta.
        var vencidosQuery = dbContext.ItensEstoque.AsNoTracking()
            .Where(i => i.EmpresaId == empresaId && i.Status == StatusItemEstoque.Vencido
                && (decimal)i.QuantidadeAtual > 0);
        if (lojaId.HasValue)
            vencidosQuery = vencidosQuery.Where(i => i.LojaId == lojaId.Value);
        var alertasVencidos = await vencidosQuery.CountAsync();

        // #3792: dias civis de Brasilia, hoje incluido, como no resumo do dia.
        var (faturadoDe, faturadoAte) = HorarioBrasil.JanelaUltimosDiasUtc(periodoDias);
        var receitaEstimada = (await dbContext.FaturamentoAsync(empresaId, faturadoDe, faturadoAte, lojaId)).Total();

        // Unidades vendidas no período — filtra Natureza=Venda para excluir Perda,
        // Prejuizo, Vencimento, Doacao e UsoInterno da média diária.
        var movQuery = dbContext.MovimentacoesEstoque
            .AsNoTracking()
            .Where(m => m.EmpresaId == empresaId &&
                m.Tipo == TipoMovimentacaoEstoque.Saida &&
                m.Natureza == NaturezaMovimentacaoEstoque.Venda &&
                m.DataMovimentacao >= de &&
                m.DataMovimentacao <= ate)
            .Where(NaoEstornadaNemDeVendaCancelada);
        if (lojaId.HasValue)
            movQuery = movQuery.Where(m => m.ItemEstoque != null && m.ItemEstoque.LojaId == lojaId.Value);

        var totalSaidasQtd = await movQuery.SumAsync(m => (decimal)m.Quantidade);
        var dias = Math.Max(1, periodoDias);
        var mediaVendasDiaria = (decimal)totalSaidasQtd / dias;

        var result = new DashboardResumo(
            EmpresaId: empresaId,
            Periodo: periodoDias,
            TotalSkus: totalSkus,
            QuantidadeTotalEmEstoque: totalQtd,
            ValorTotalEstoque: Math.Round(valorVenda, 2),
            ValorCustoEstoque: Math.Round(valorCusto, 2),
            MediaVendasDiaria: Math.Round(mediaVendasDiaria, 2),
            // Arredondamento explicito AwayFromZero — default ToEven (banker's) seria
            // contraintuitivo num KPI de projeção de vendas para o usuário final.
            ProjecaoVendasPeriodo: Math.Round(mediaVendasDiaria * periodoDias, 0, MidpointRounding.AwayFromZero),
            ReceitaEstimadaPeriodo: Math.Round(receitaEstimada, 2),
            AlertasEstoqueBaixo: alertasBaixo,
            AlertasVencimento: alertasValidade,
            AlertasItensParados: alertasParados,
            AlertasVencidos: alertasVencidos);

        await SetCachedAsync(cacheKey, result, DashboardTtl);
        return result;
    }

    public async Task<DashboardKpis> GetDashboardKpisAsync(Guid empresaId, DateTime de, DateTime ate, Guid? lojaId = null)
    {
        de = DateTime.SpecifyKind(de, DateTimeKind.Utc);
        ate = DateTime.SpecifyKind(ate, DateTimeKind.Utc);
        var periodoDias = Math.Max(1, (int)(ate - de).TotalDays);

        var faturamento = await dbContext.FaturamentoAsync(empresaId, de, ate, lojaId); // #3792
        var receita = faturamento.Total();
        var ticketMedio = faturamento.TicketMedio();

        // Custo via MovimentacoesEstoque (entradas no período para COGS aproximado)
        var custoQuery = dbContext.MovimentacoesEstoque.AsNoTracking()
            .Where(m => m.EmpresaId == empresaId &&
                m.Tipo == TipoMovimentacaoEstoque.Saida &&
                m.Natureza == NaturezaMovimentacaoEstoque.Venda &&
                m.DataMovimentacao >= de && m.DataMovimentacao <= ate)
            .Where(NaoEstornadaNemDeVendaCancelada); // #3754
        if (lojaId.HasValue)
        {
            var lotesDaLoja = dbContext.ItensEstoque.Where(i => i.EmpresaId == empresaId).DaLoja(dbContext, empresaId, lojaId);
            custoQuery = custoQuery.Where(m => lotesDaLoja.Any(i => i.Id == m.ItemEstoqueId));
        }

        var custoVendas = await custoQuery
            .Where(m => m.ItemEstoque != null)
            .SumAsync(m => (decimal)m.ItemEstoque!.CustoUnitario * (decimal)m.Quantidade);

        // null = "margem nao calculavel" (sem receita OU sem custo informado nas movimentacoes).
        // Antes: custoVendas == 0 produzia margem 100% confiante mas falsa.
        decimal? margemBruta = (receita > 0 && custoVendas > 0)
            ? Math.Round((receita - custoVendas) / receita * 100m, 1)
            : null;

        // Pedidos
        var pedidosQuery = dbContext.Pedidos.AsNoTracking().DaLoja(dbContext, empresaId, lojaId)
            .Where(p => p.EmpresaId == empresaId && p.CriadoEm >= de && p.CriadoEm <= ate
                && p.Status != "cancelado" && p.Status != "rascunho" && p.Status != StatusPedidoMapper.AguardandoAceiteCanal); // #3758; #3962: so pedido que vale (como Clientes ativos)

        var pedidosData = await pedidosQuery.Select(p => new { p.Status }).ToListAsync();
        var pedidosTotal = pedidosData.Count;
        var pedidosEntregues = pedidosData.Count(p => p.Status == "entregue");
        var pedidosPendentes = pedidosData.Count(p => p.Status != "entregue"); // cancelado e rascunho ja saem na consulta

        // Estoque (snapshot atual, não histórico). Filtra QuantidadeAtual > 0
        // pra alinhar com a base usada pelo GetEstoqueStatusDistribuicaoAsync
        // (donut "Situação do estoque" + insight "X% do estoque está crítico").
        // Antes esta query incluía lotes vazios (qty == 0) e podia dar 100%
        // crítico enquanto o donut mostrava 88% — duas verdades diferentes.
        var estoqueQuery = EstoqueVivo(dbContext.ItensEstoque.AsNoTracking().Where(i => i.EmpresaId == empresaId));
        if (lojaId.HasValue)
            estoqueQuery = estoqueQuery.Where(i => i.LojaId == lojaId.Value);

        var estoqueAgg = await estoqueQuery.GroupBy(_ => 1).Select(g => new
        {
            Total = g.Sum(i => (decimal)i.QuantidadeAtual),
            Custo = g.Sum(i => (decimal)i.CustoUnitario * (decimal)i.QuantidadeAtual),
            Critico = g.Count(i => StatusCriticos.Contains(i.Status)),
            Count = g.Count()
        }).SingleOrDefaultAsync();

        var itensEmEstoque = estoqueAgg?.Total ?? 0;
        var custoEstoque = Math.Round(estoqueAgg?.Custo ?? 0m, 2);
        var pctCritico = estoqueAgg?.Count > 0
            ? Math.Round((decimal)(estoqueAgg.Critico) / estoqueAgg.Count * 100m, 1) : 0m;

        // Lotes finalizados
        var lotesQuery = dbContext.Lotes.AsNoTracking()
            .Where(l => l.EmpresaId == empresaId && l.Status == "finalizado" && l.DataProducao >= de && l.DataProducao <= ate);
        if (lojaId.HasValue)
            lotesQuery = lotesQuery.Where(l => l.LojaId == lojaId.Value);
        var lotesProduzidos = await lotesQuery.CountAsync();

        // Clientes ativos
        var clientesAtivos = await dbContext.Pedidos.AsNoTracking()
            .Where(p => p.EmpresaId == empresaId && p.CriadoEm >= de && p.CriadoEm <= ate && p.Status != "cancelado" && p.Status != StatusPedidoMapper.AguardandoAceiteCanal && p.ClienteId != null)
            .Select(p => p.ClienteId)
            .Distinct()
            .CountAsync();

        return new DashboardKpis(
            Receita: Math.Round(receita, 2),
            TicketMedio: ticketMedio,
            Pedidos: pedidosTotal,
            PedidosEntregues: pedidosEntregues,
            PedidosPendentes: pedidosPendentes,
            ItensEmEstoque: itensEmEstoque,
            CustoEstoque: custoEstoque,
            MargemBruta: margemBruta,
            LotesProduzidos: lotesProduzidos,
            ClientesAtivos: clientesAtivos,
            PercentualCritico: pctCritico,
            LotesAtivos: estoqueAgg?.Count ?? 0);
    }

    // #3758 relatorios-9: "estoque critico" = Critical + Esgotado, em dois contratos de proposito.
    // Card (AlertasBaixo): tudo que nao venceu, para casar com o filtro "critico" da listagem (BUG-05, #674).
    // KPI e donut: fatia do estoque vivo (sem vencido nem descartado, COM saldo), a mesma base entre si;
    // o lote esgotado fica fora, senao volta o 100% critico dos lotes vazios. Abaixo da minima e "atencao".
    private static readonly StatusItemEstoque[] StatusCriticos = [StatusItemEstoque.Critical, StatusItemEstoque.Esgotado];

    private static IQueryable<ItemEstoque> EstoqueVivo(IQueryable<ItemEstoque> query) =>
        query.Where(i => i.Status != StatusItemEstoque.Vencido
            && i.Status != StatusItemEstoque.Descartado
            && (decimal)i.QuantidadeAtual > 0);

    public async Task<EstoqueStatusDistribuicao> GetEstoqueStatusDistribuicaoAsync(Guid empresaId, Guid? lojaId = null)
    {
        var query = EstoqueVivo(dbContext.ItensEstoque.AsNoTracking().Where(i => i.EmpresaId == empresaId));
        if (lojaId.HasValue)
            query = query.Where(i => i.LojaId == lojaId.Value);

        var data = await query.GroupBy(i => i.Status).Select(g => new
        {
            Status = g.Key,
            Count = g.Count()
        }).ToListAsync();

        var ok = data.Where(d => d.Status == StatusItemEstoque.Ok).Sum(d => d.Count);
        var atencao = data.Where(d => d.Status == StatusItemEstoque.Warn).Sum(d => d.Count);
        var critico = data.Where(d => StatusCriticos.Contains(d.Status)).Sum(d => d.Count);
        var parado = data.Where(d => d.Status == StatusItemEstoque.Slow).Sum(d => d.Count);
        var total = data.Sum(d => d.Count);

        return new EstoqueStatusDistribuicao(ok, atencao, critico, parado, total);
    }

    public async Task<IReadOnlyList<PedidoPendenteResumo>> GetPedidosPendentesAsync(
        Guid empresaId, int periodoDias = 30, Guid? lojaId = null, int pageSize = 50)
    {
        var de = DateTime.UtcNow.AddDays(-periodoDias);
        // #2813: o entregue quitado pelo histórico não deve nada (marca, sem pagamento). O filtro vai no SQL, antes do
        // Take(200): Pedido.QuitadoHistorico (calculada) não traduz e o importado não pode ocupar as vagas dos pendentes.
        var query = dbContext.Pedidos.AsNoTracking()
            .Include(p => p.Itens)
            .Include(p => p.Pagamentos)
            .Where(p => p.EmpresaId == empresaId && p.CriadoEm >= de && p.Status != "cancelado" && p.QuitadoHistoricoEm == null);
        if (lojaId.HasValue)
            query = query.Where(p => p.LojaId == lojaId.Value);

        // #3758: pendente = soma dos pagamentos menor que o total, filtrado no SQL: so a pagina vem do banco.
        // #3802: a baixa da conta a receber do pedido (mesma empresa, parcela nao cancelada) tambem abate o saldo.
        var pendentes = await query
            .Where(p => p.Status != "rascunho" && p.Status != StatusPedidoMapper.AguardandoAceiteCanal)
            .Select(p => new
            {
                Pedido = p,
                DaConta = dbContext.ParcelasReceber.Where(x => x.EmpresaId == empresaId && x.Status != StatusParcela.Cancelada
                        && dbContext.ContasReceber.Any(c => c.Id == x.ContaReceberId && c.EmpresaId == empresaId
                            && c.Origem == OrigemContaFinanceira.Pedido && c.OrigemRefId == p.Id))
                    .Sum(x => (decimal?)x.ValorPago) ?? 0m
            })
            .Where(x => (x.Pedido.Pagamentos.Sum(g => (decimal?)g.Valor) ?? 0m) + x.DaConta < (decimal)x.Pedido.Total)
            .OrderByDescending(x => x.Pedido.CriadoEm).ThenBy(x => x.Pedido.Id)
            .Take(pageSize)
            .ToListAsync();

        return pendentes
            .Select(x => new PedidoPendenteResumo(
                Id: x.Pedido.Id,
                ClienteNome: x.Pedido.ClienteNome,
                ItensResumo: string.Join(", ", x.Pedido.Itens.Take(3).Select(i => i.Nome)) + (x.Pedido.Itens.Count > 3 ? $" +{x.Pedido.Itens.Count - 3}" : ""),
                Total: (decimal)x.Pedido.Total,
                TotalPago: x.Pedido.TotalPago + x.DaConta,
                EmAberto: (decimal)x.Pedido.Total - x.Pedido.TotalPago - x.DaConta,
                CriadoEm: x.Pedido.CriadoEm,
                Status: x.Pedido.Status))
            .ToList();
    }

    public async Task<int> GetEntreguesSemVendaCountAsync(Guid empresaId, int periodoDias = 30, Guid? lojaId = null)
    {
        var de = DateTime.UtcNow.AddDays(-periodoDias);
        // #2813: o entregue do histórico nunca tem venda, por desenho: não é um entregue sem venda.
        var query = dbContext.Pedidos.AsNoTracking()
            .Where(p => p.EmpresaId == empresaId && p.Status == "entregue" && p.VendaId == null
                && p.QuitadoHistoricoEm == null && p.CriadoEm >= de);
        if (lojaId.HasValue)
            query = query.Where(p => p.LojaId == lojaId.Value);
        return await query.CountAsync();
    }

    public async Task<int> GetLotesFinalizadosCountAsync(Guid empresaId, int periodoDias = 30, Guid? lojaId = null)
    {
        var de = DateTime.UtcNow.AddDays(-periodoDias);
        var query = dbContext.Lotes.AsNoTracking()
            .Where(l => l.EmpresaId == empresaId && l.Status == "finalizado" && l.DataProducao >= de);
        if (lojaId.HasValue)
            query = query.Where(l => l.LojaId == lojaId.Value);
        return await query.CountAsync();
    }

    public async Task<int> GetClientesAtivosCountAsync(Guid empresaId, int periodoDias = 30, Guid? lojaId = null)
    {
        var de = DateTime.UtcNow.AddDays(-periodoDias);
        var query = dbContext.Pedidos.AsNoTracking()
            .Where(p => p.EmpresaId == empresaId && p.CriadoEm >= de && p.Status != "cancelado" && p.Status != StatusPedidoMapper.AguardandoAceiteCanal && p.ClienteId != null);
        if (lojaId.HasValue)
            query = query.Where(p => p.LojaId == lojaId.Value);
        return await query.Select(p => p.ClienteId).Distinct().CountAsync();
    }

    public async Task<IReadOnlyList<AlertaEstoqueResumo>> GetItensCriticosResumoAsync(
        Guid empresaId, int top = 20, Guid? lojaId = null)
    {
        var query = dbContext.ItensEstoque.AsNoTracking()
            .Include(i => i.Produto)
            .Where(i => i.EmpresaId == empresaId &&
                (i.Status == StatusItemEstoque.Critical ||
                 i.Status == StatusItemEstoque.Esgotado ||
                 (decimal)i.QuantidadeAtual <= i.QuantidadeMinima));
        if (lojaId.HasValue)
            query = query.Where(i => i.LojaId == lojaId.Value);

        var itens = await query
            .OrderBy(i => (decimal)i.QuantidadeAtual)
            .Take(top)
            .Select(i => new
            {
                i.Id,
                ProdutoId = i.ProdutoId,
                NomeProduto = i.Produto != null ? i.Produto.Nome : null,
                Quantidade = (decimal)i.QuantidadeAtual,
            })
            .ToListAsync();

        return itens.Select(i => new AlertaEstoqueResumo(
            ItemEstoqueId: i.Id,
            ProdutoId: i.ProdutoId,
            NomeProduto: i.NomeProduto,
            Tipo: "critico",
            Quantidade: i.Quantidade,
            Dias: 0))
            .ToList();
    }

    public async Task<IReadOnlyList<ReceitaCustoDia>> GetReceitaCustoSerieAsync(
        Guid empresaId, DateTime de, DateTime ate, Guid? lojaId = null, int timezoneOffsetMinutes = 0)
    {
        de = DateTime.SpecifyKind(de, DateTimeKind.Utc);
        ate = DateTime.SpecifyKind(ate, DateTimeKind.Utc);
        var periodoDias = Math.Max(1, (int)(ate - de).TotalDays);
        var porDia = periodoDias <= 30;

        var cacheKey = $"analytics:receita-custo:{empresaId}:{de:yyyyMMdd}:{ate:yyyyMMdd}:{lojaId}:{timezoneOffsetMinutes}";
        var cached = await GetCachedAsync<List<ReceitaCustoDia>>(cacheKey);
        if (cached is not null) return cached;

        // Receita por dia ou mês
        var lancamentos = await dbContext.LancamentosDeFaturamentoAsync(empresaId, de, ate, lojaId); // #3792

        // Custo (entradas de estoque no período)
        var custoQuery = dbContext.MovimentacoesEstoque.AsNoTracking()
            .Where(m => m.EmpresaId == empresaId &&
                m.Tipo == TipoMovimentacaoEstoque.Entrada &&
                m.Natureza != NaturezaMovimentacaoEstoque.Estorno && // #3754: estorno de venda nao e compra
                m.DataMovimentacao >= de && m.DataMovimentacao <= ate);
        if (lojaId.HasValue)
        {
            // #3792: a mesma regra da loja unica da receita acima e do custo da margem.
            var lotesDaLoja = dbContext.ItensEstoque.Where(i => i.EmpresaId == empresaId).DaLoja(dbContext, empresaId, lojaId);
            custoQuery = custoQuery.Where(m => lotesDaLoja.Any(i => i.Id == m.ItemEstoqueId));
        }

        var custoRaw = await custoQuery
            .Select(m => new { m.DataMovimentacao, Valor = (decimal?)m.ValorTotal ?? 0m })
            .ToListAsync();

        // Buckets indexados por DateTime para ordenacao cronologica correta.
        // Antes usava SortedDictionary<string,...> com chave "dd/MM" — ordenacao
        // alfabetica colocava 01/05 antes de 15/04 e o grafico mostrava abril
        // depois de maio no eixo X.
        //
        // tzOffset: minutos retornados por Date.getTimezoneOffset() do cliente.
        // Positivo a oeste de UTC (BRT = 180). Usamos AddMinutes(-tz) para mover
        // o timestamp UTC para a hora LOCAL do cliente. ToLocalTime() seria
        // errado: usa fuso do servidor (UTC no Render), entao pedidos de 13/05
        // 21:27 UTC (= 13/05 18:27 BRT) caiam no bucket "14/05".
        var buckets = new SortedDictionary<DateTime, (decimal Receita, decimal Custo)>();
        var fmtLabel = porDia ? "dd/MM" : "MM/yyyy";
        DateTime ToLocal(DateTime utc) => utc.AddMinutes(-timezoneOffsetMinutes);
        DateTime BucketKey(DateTime d) => porDia
            ? d.Date
            : new DateTime(d.Year, d.Month, 1);

        if (porDia)
        {
            var inicio = ToLocal(de).Date;
            var fim = ToLocal(ate).Date;
            for (var d = inicio; d <= fim; d = d.AddDays(1))
                buckets[d] = (0m, 0m);
        }
        else
        {
            var inicio = new DateTime(ToLocal(de).Year, ToLocal(de).Month, 1);
            var fim = ToLocal(ate);
            for (var d = inicio; d <= fim; d = d.AddMonths(1))
                buckets[d] = (0m, 0m);
        }

        foreach (var l in lancamentos)
        {
            // ToLocal em ambos os casos: o bucket mensal tambem precisa do fuso do cliente.
            // Antes, no modo mensal, o instante (UTC) podia cair no bucket do mes seguinte
            // para vendas de 22h-23h59 BRT no ultimo dia do mes.
            var k = BucketKey(ToLocal(l.Em));
            if (buckets.TryGetValue(k, out var b)) buckets[k] = (b.Receita + l.Valor, b.Custo);
        }
        foreach (var c in custoRaw)
        {
            var k = BucketKey(ToLocal(c.DataMovimentacao));
            if (buckets.TryGetValue(k, out var b)) buckets[k] = (b.Receita, b.Custo + c.Valor);
        }

        var result = buckets.Select(kvp => new ReceitaCustoDia(
            Label: kvp.Key.ToString(fmtLabel),
            Receita: Math.Round(kvp.Value.Receita, 2),
            Custo: Math.Round(kvp.Value.Custo, 2),
            Lucro: Math.Round(kvp.Value.Receita - kvp.Value.Custo, 2)
        )).ToList();

        await SetCachedAsync(cacheKey, result, DashboardTtl);
        return result;
    }

    public async Task<IReadOnlyList<FluxoCaixaDia>> GetFluxoCaixaAsync(
        Guid empresaId, DateTime de, DateTime ate, Guid? lojaId = null)
    {
        de = DateTime.SpecifyKind(de, DateTimeKind.Utc);
        ate = DateTime.SpecifyKind(ate, DateTimeKind.Utc);

        var cacheKey = $"analytics:fluxo-caixa:{empresaId}:{de:yyyyMMdd}:{ate:yyyyMMdd}:{lojaId}";
        var cached = await GetCachedAsync<List<FluxoCaixaDia>>(cacheKey);
        if (cached is not null) return cached;

        var deDate = DateOnly.FromDateTime(de);
        var ateDate = DateOnly.FromDateTime(ate);

        var query = dbContext.FechamentosCaixa.AsNoTracking()
            .Where(f => f.EmpresaId == empresaId && f.Data >= deDate && f.Data <= ateDate);
        if (lojaId.HasValue)
            query = query.Where(f => f.LojaId == lojaId.Value);

        var fechamentos = await query.OrderBy(f => f.Data).ToListAsync();

        decimal saldoAcum = 0m;
        var result = fechamentos.Select(f =>
        {
            var entradas = f.TotalVendas + f.TotalPagamentosPedidos + f.TotalEntradasExtras;
            var saidas = f.TotalSaidasExtras;
            saldoAcum += entradas - saidas;
            return new FluxoCaixaDia(
                Label: f.Data.ToString("dd/MM"),
                Entradas: Math.Round(entradas, 2),
                Saidas: Math.Round(saidas, 2),
                SaldoAcumulado: Math.Round(saldoAcum, 2));
        }).ToList();

        await SetCachedAsync(cacheKey, result, DashboardTtl);
        return result;
    }

    public async Task<IReadOnlyList<ValidadeSemanaItem>> GetValidadeTimelineAsync(
        Guid empresaId, Guid? lojaId = null)
    {
        var cacheKey = $"analytics:validade-timeline:{empresaId}:{lojaId}";
        var cached = await GetCachedAsync<List<ValidadeSemanaItem>>(cacheKey);
        if (cached is not null) return cached;

        var now = DateTime.UtcNow;
        var limite = now.AddDays(28);

        var query = dbContext.ItensEstoque.AsNoTracking()
            .Where(i => i.EmpresaId == empresaId &&
                i.ValidadeEm != null &&
                (DateTime?)i.ValidadeEm > now &&
                (DateTime?)i.ValidadeEm <= limite &&
                (decimal)i.QuantidadeAtual > 0);
        if (lojaId.HasValue)
            query = query.Where(i => i.LojaId == lojaId.Value);

        var itens = await query
            .Select(i => new
            {
                ProdutoId = i.ProdutoId,
                ValidadeEm = (DateTime)i.ValidadeEm!,
                Quantidade = (decimal)i.QuantidadeAtual
            })
            .ToListAsync();

        // Busca nomes separado para evitar JOIN complexo
        var produtoIds = itens.Select(i => i.ProdutoId).Distinct().ToList();
        var nomes = await dbContext.Produtos.AsNoTracking()
            .Where(p => produtoIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => p.Nome);

        var buckets = new Dictionary<int, (List<string> Nomes, decimal Qtd)>
        {
            [1] = (new List<string>(), 0m),
            [2] = (new List<string>(), 0m),
            [3] = (new List<string>(), 0m),
            [4] = (new List<string>(), 0m),
        };

        foreach (var item in itens)
        {
            var dias = (item.ValidadeEm - HorarioBrasil.HojeInstanteUtc()).TotalDays;
            var semana = Math.Min(4, Math.Max(1, (int)Math.Ceiling(dias / 7.0)));
            var b = buckets[semana];
            var nome = nomes.TryGetValue(item.ProdutoId, out var n) ? n : "Produto";
            b.Nomes.Add(nome);
            buckets[semana] = (b.Nomes, b.Qtd + item.Quantidade);
        }

        var result = buckets.Select(kvp => new ValidadeSemanaItem(
            Semana: $"Semana {kvp.Key}",
            Quantidade: kvp.Value.Qtd,
            NomesProdutos: kvp.Value.Nomes.Distinct().Take(5).ToArray(),
            DiasMedia: kvp.Key * 7 - 3))
            .ToList();

        await SetCachedAsync(cacheKey, result, DashboardTtl);
        return result;
    }

    public async Task<IReadOnlyList<TopProdutoDashboard>> GetTopProdutosAsync(
        Guid empresaId, DateTime de, DateTime ate, int top = 5, Guid? lojaId = null)
    {
        de = DateTime.SpecifyKind(de, DateTimeKind.Utc);
        ate = DateTime.SpecifyKind(ate, DateTimeKind.Utc);

        var cacheKey = $"analytics:top-produtos:v2:{empresaId}:{de:yyyyMMdd}:{ate:yyyyMMdd}:{top}:{lojaId}";
        var cached = await GetCachedAsync<List<TopProdutoDashboard>>(cacheKey);
        if (cached is not null) return cached;

        var query = dbContext.MovimentacoesEstoque.AsNoTracking()
            .Where(m => m.EmpresaId == empresaId &&
                m.Tipo == TipoMovimentacaoEstoque.Saida &&
                m.Natureza == NaturezaMovimentacaoEstoque.Venda &&
                m.DataMovimentacao >= de && m.DataMovimentacao <= ate &&
                m.ItemEstoque != null)
            .Where(NaoEstornadaNemDeVendaCancelada);
        if (lojaId.HasValue)
            query = query.Where(m => m.ItemEstoque != null && m.ItemEstoque.LojaId == lojaId.Value);

        var raw = await query
            .Select(m => new
            {
                ProdutoId = m.ItemEstoque!.ProdutoId,
                Quantidade = (decimal)m.Quantidade,
                Valor = (decimal?)m.ValorTotal ?? 0m
            })
            .ToListAsync();

        var produtoIds = raw.Select(m => m.ProdutoId).Distinct().ToList();
        var nomes = await dbContext.Produtos.AsNoTracking()
            .Where(p => produtoIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => p.Nome);

        var result = raw
            .GroupBy(m => m.ProdutoId)
            .Select(g => new TopProdutoDashboard(
                ProdutoId: g.Key,
                Nome: nomes.TryGetValue(g.Key, out var n) ? n : "Produto",
                Quantidade: g.Sum(m => m.Quantidade),
                Receita: Math.Round(g.Sum(m => m.Valor), 2)))
            .OrderByDescending(x => x.Quantidade)
            .Take(top)
            .ToList();

        await SetCachedAsync(cacheKey, result, DashboardTtl);
        return result;
    }

    public async Task<IReadOnlyList<TopClienteDashboard>> GetTopClientesAsync(
        Guid empresaId, DateTime de, DateTime ate, int top = 5, Guid? lojaId = null)
    {
        de = DateTime.SpecifyKind(de, DateTimeKind.Utc);
        ate = DateTime.SpecifyKind(ate, DateTimeKind.Utc);

        var cacheKey = $"analytics:top-clientes:{empresaId}:{de:yyyyMMdd}:{ate:yyyyMMdd}:{top}:{lojaId}";
        var cached = await GetCachedAsync<List<TopClienteDashboard>>(cacheKey);
        if (cached is not null) return cached;

        var query = dbContext.Pedidos.AsNoTracking()
            .Where(p => p.EmpresaId == empresaId &&
                p.CriadoEm >= de && p.CriadoEm <= ate &&
                p.Status != "cancelado" && p.Status != StatusPedidoMapper.AguardandoAceiteCanal &&
                p.ClienteId != null);
        if (lojaId.HasValue)
            query = query.Where(p => p.LojaId == lojaId.Value);

        var pedidos = await query
            .Select(p => new
            {
                ClienteId = p.ClienteId!.Value,
                ClienteNome = p.ClienteNome,
                TotalPago = p.Pagamentos.Sum(pg => pg.Valor)
            })
            .ToListAsync();

        var result = pedidos
            .GroupBy(p => new { p.ClienteId, p.ClienteNome })
            .Select(g => new TopClienteDashboard(
                ClienteId: g.Key.ClienteId,
                Nome: g.Key.ClienteNome ?? "Cliente",
                TotalPago: Math.Round(g.Sum(p => p.TotalPago), 2),
                Pedidos: g.Count(),
                TicketMedio: g.Count() > 0 ? Math.Round(g.Sum(p => p.TotalPago) / g.Count(), 2) : 0m))
            .OrderByDescending(x => x.TotalPago)
            .Take(top)
            .ToList();

        await SetCachedAsync(cacheKey, result, DashboardTtl);
        return result;
    }

    public async Task<IReadOnlyList<ProducaoPorOperador>> GetProducaoPorOperadorAsync(
        Guid empresaId, DateTime de, DateTime ate, Guid? lojaId = null)
    {
        de = DateTime.SpecifyKind(de, DateTimeKind.Utc);
        ate = DateTime.SpecifyKind(ate, DateTimeKind.Utc);

        var cacheKey = $"analytics:producao-operador:{empresaId}:{de:yyyyMMdd}:{ate:yyyyMMdd}:{lojaId}";
        var cached = await GetCachedAsync<List<ProducaoPorOperador>>(cacheKey);
        if (cached is not null) return cached;

        var query = dbContext.Lotes.AsNoTracking()
            .Where(l => l.EmpresaId == empresaId &&
                l.Status == "finalizado" &&
                l.DataProducao >= de && l.DataProducao <= ate);
        if (lojaId.HasValue)
            query = query.Where(l => l.LojaId == lojaId.Value);

        // Projeta Etiquetas.Count via subquery (1 SQL agregado) ao invés de Include massivo.
        var raw = await query
            .Select(l => new { l.OperadorNome, EtiquetasCount = l.Etiquetas.Count })
            .ToListAsync();

        var result = raw
            .GroupBy(l => l.OperadorNome ?? "Desconhecido")
            .Select(g => new ProducaoPorOperador(
                Operador: g.Key,
                Lotes: g.Count(),
                Unidades: g.Sum(l => l.EtiquetasCount)))
            .OrderByDescending(x => x.Lotes)
            .ToList();

        await SetCachedAsync(cacheKey, result, DashboardTtl);
        return result;
    }

    public async Task<IReadOnlyList<EntradasSaidasSemana>> GetEntradasSaidasSemanalAsync(
        Guid empresaId, DateTime de, DateTime ate, Guid? lojaId = null)
    {
        de = DateTime.SpecifyKind(de, DateTimeKind.Utc);
        ate = DateTime.SpecifyKind(ate, DateTimeKind.Utc);

        var cacheKey = $"analytics:entradas-saidas-semanal:{empresaId}:{de:yyyyMMdd}:{ate:yyyyMMdd}:{lojaId}";
        var cached = await GetCachedAsync<List<EntradasSaidasSemana>>(cacheKey);
        if (cached is not null) return cached;

        var query = dbContext.MovimentacoesEstoque.AsNoTracking()
            .Where(m => m.EmpresaId == empresaId &&
                m.DataMovimentacao >= de && m.DataMovimentacao <= ate);
        if (lojaId.HasValue)
            query = query.Where(m => m.ItemEstoque != null && m.ItemEstoque.LojaId == lojaId.Value);

        var raw = await query
            .Select(m => new { m.Tipo, m.DataMovimentacao, Valor = (decimal?)m.ValorTotal ?? 0m })
            .ToListAsync();

        var totalDias = Math.Max(1, (int)(ate - de).TotalDays);
        var nSemanas = Math.Min(12, Math.Max(1, (int)Math.Ceiling(totalDias / 7.0)));

        var buckets = new SortedDictionary<int, (decimal Entradas, decimal Saidas)>();
        for (var w = 1; w <= nSemanas; w++) buckets[w] = (0m, 0m);

        foreach (var m in raw)
        {
            var diasFromStart = Math.Max(0, (m.DataMovimentacao - de).TotalDays);
            var semana = Math.Min(nSemanas, Math.Max(1, (int)Math.Ceiling((diasFromStart + 1) / 7.0)));
            var b = buckets[semana];
            if (m.Tipo == TipoMovimentacaoEstoque.Entrada)
                buckets[semana] = (b.Entradas + m.Valor, b.Saidas);
            else
                buckets[semana] = (b.Entradas, b.Saidas + m.Valor);
        }

        var result = buckets
            .Select(kvp => new EntradasSaidasSemana(
                Label: $"Sem {kvp.Key}",
                Entradas: Math.Round(kvp.Value.Entradas, 2),
                Saidas: Math.Round(kvp.Value.Saidas, 2)))
            .ToList();

        await SetCachedAsync(cacheKey, result, DashboardTtl);
        return result;
    }

    public async Task<FornecedoresResumo> GetFornecedoresResumoAsync(
        Guid empresaId, Guid? lojaId = null)
    {
        var cacheKey = $"analytics:fornecedores:{empresaId}:{lojaId}";
        var cached = await GetCachedAsync<FornecedoresResumo>(cacheKey);
        if (cached is not null) return cached;

        var lista = await dbContext.Fornecedores.AsNoTracking()
            .Where(f => f.EmpresaId == empresaId)
            .OrderBy(f => f.Nome)
            .Select(f => new { f.Id, f.Nome, f.Ativo })
            .ToListAsync();

        var ativos = lista.Count(f => f.Ativo);
        var inativos = lista.Count(f => !f.Ativo);
        var items = lista
            .Select(f => new FornecedorResumoItem(f.Id, f.Nome, f.Ativo))
            .ToList();

        var result = new FornecedoresResumo(ativos, inativos, items);
        await SetCachedAsync(cacheKey, result, DashboardTtl);
        return result;
    }

    public async Task<IReadOnlyList<NovosClientesMes>> GetNovosClientesPorMesAsync(
        Guid empresaId, int meses = 6, Guid? lojaId = null)
    {
        var cacheKey = $"analytics:novos-clientes:{empresaId}:{meses}:{lojaId}";
        var cached = await GetCachedAsync<List<NovosClientesMes>>(cacheKey);
        if (cached is not null) return cached;

        var ate = DateTime.UtcNow;
        // Deriva o mes atual a partir do fuso de Brasilia. Antes usava ate.Year/Month
        // (UTC), o que jogava clientes criados em 31/mai 22h-23h59 BRT no bucket de junho.
        var ateBrt = HorarioBrasil.DataOperacional(ate);
        var primeiroMes = new DateTime(ateBrt.Year, ateBrt.Month, 1).AddMonths(-(meses - 1));
        var de = DateTime.SpecifyKind(primeiroMes, DateTimeKind.Utc);

        var clientes = await dbContext.Clientes.AsNoTracking()
            .Where(c => c.EmpresaId == empresaId && c.CriadoEm >= de)
            .Select(c => new { c.CriadoEm })
            .ToListAsync();

        var buckets = new SortedDictionary<string, int>();
        for (var d = primeiroMes; d <= ate; d = d.AddMonths(1))
            buckets[d.ToString("MM/yyyy")] = 0;

        foreach (var c in clientes)
        {
            // CriadoEm e timestamptz (Kind=Utc); converte para data civil BRT antes de bucketizar.
            var k = HorarioBrasil.DataOperacional(c.CriadoEm).ToString("MM/yyyy");
            if (buckets.ContainsKey(k)) buckets[k]++;
        }

        var result = buckets
            .Select(kvp => new NovosClientesMes(kvp.Key, kvp.Value))
            .ToList();

        await SetCachedAsync(cacheKey, result, DashboardTtl);
        return result;
    }

    public async Task<IReadOnlyList<MovimentacaoResumo>> GetMovimentacoesResumoAsync(
        Guid empresaId,
        DateTime de,
        DateTime ate,
        TipoMovimentacaoEstoque? tipo = null,
        Guid? lojaId = null)
    {
        var cacheKey = $"analytics:movimentacoes:v2:{empresaId}:{de:yyyyMMdd}:{ate:yyyyMMdd}:{tipo}:{lojaId}";
        var cached = await GetCachedAsync<List<MovimentacaoResumo>>(cacheKey);
        if (cached is not null) return cached;

        var query = dbContext.MovimentacoesEstoque
            .AsNoTracking()
            .Where(m => m.EmpresaId == empresaId &&
                m.DataMovimentacao >= DateTime.SpecifyKind(de, DateTimeKind.Utc) &&
                m.DataMovimentacao <= DateTime.SpecifyKind(ate, DateTimeKind.Utc));

        if (tipo.HasValue)
            query = query.Where(m => m.Tipo == tipo.Value);
        if (lojaId.HasValue)
            query = query.Where(m => m.ItemEstoque != null && m.ItemEstoque.LojaId == lojaId.Value);

        var raw = await query
            .Select(m => new
            {
                m.DataMovimentacao.Year,
                m.DataMovimentacao.Month,
                m.DataMovimentacao.Day,
                m.Tipo,
                Quantidade = (decimal)m.Quantidade,
                Valor = (decimal?)m.ValorTotal ?? 0m
            })
            .ToListAsync();

        var result = raw
            .GroupBy(m => new { m.Year, m.Month, m.Day, m.Tipo })
            .Select(g => new MovimentacaoResumo(
                Ano: g.Key.Year,
                Mes: g.Key.Month,
                Dia: g.Key.Day,
                Tipo: g.Key.Tipo,
                TotalMovimentacoes: g.Count(),
                QuantidadeTotal: g.Sum(m => m.Quantidade),
                ValorTotal: Math.Round(g.Sum(m => m.Valor), 2)))
            .OrderBy(x => x.Ano).ThenBy(x => x.Mes).ThenBy(x => x.Dia).ThenBy(x => x.Tipo)
            .ToList();

        await SetCachedAsync(cacheKey, result, MovimentacaoTtl);
        return result;
    }
}
