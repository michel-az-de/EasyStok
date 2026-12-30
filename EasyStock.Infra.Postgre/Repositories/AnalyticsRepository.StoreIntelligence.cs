using EasyStock.Application.Common;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Domain.ValueObjects;

namespace EasyStock.Infra.Postgre.Repositories
{
    /// <summary>
    /// Partial: Store Intelligence (comparação de lojas, health score, indicadores
    /// de ação, top produtos por loja). Extraido do god-AnalyticsRepository (F12).
    ///
    /// Usa os fields do facade (dbContext, cache, _dashboard) via partial — não
    /// duplica state. Cache helpers GetCachedAsync/SetCachedAsync vivem no arquivo
    /// principal.
    /// </summary>
    public sealed partial class AnalyticsRepository
    {
        public async Task<IReadOnlyList<LojaComparacao>> GetComparacaoLojasAsync(Guid empresaId, int periodoDias = 30)
        {
            var cacheKey = $"analytics:comparacao:v3:{empresaId}:{periodoDias}";
            var cached = await GetCachedAsync<List<LojaComparacao>>(cacheKey);
            if (cached is not null) return cached;

            var lojas = await dbContext.Lojas.AsNoTracking()
                .Where(l => l.EmpresaId == empresaId && l.Ativa)
                .Select(l => new { l.Id, l.Nome })
                .ToListAsync();

            if (lojas.Count == 0)
                return [];

            var ate = DateTime.UtcNow;
            var de = ate.AddDays(-periodoDias);
            var dias = Math.Max(1, periodoDias);
            var cutoffValidade = ate.AddDays(30);
            var cutoffParado = ate.AddDays(-90);

            // #3792, #3830: com uma loja so, o que nasceu sem loja conta nela (estoque, saidas e faturamento).
            var lojaUnica = lojas.Count == 1 ? lojas[0].Id : (Guid?)null;

            // Stock aggregates grouped by LojaId
            var stockByLoja = await dbContext.ItensEstoque.AsNoTracking()
                .Where(i => i.EmpresaId == empresaId && (i.LojaId ?? lojaUnica) != null)
                .GroupBy(i => (i.LojaId ?? lojaUnica)!.Value)
                .Select(g => new
                {
                    LojaId = g.Key,
                    TotalSkus = g.Select(i => i.ProdutoId).Distinct().Count(),
                    QuantidadeTotal = g.Sum(i => (decimal)i.QuantidadeAtual),
                    ValorEstoque = g.Sum(i => ((decimal?)i.PrecoVendaSugerido ?? (decimal)i.CustoUnitario * Domain.Defaults.OperacionalDefaults.FallbackMargemPrecoSugerido) * (decimal)i.QuantidadeAtual),
                    AlertasCriticos = g.Count(i => (decimal)i.QuantidadeAtual <= 2),
                    ItensAbaixoMinimo = g.Count(i => (decimal)i.QuantidadeAtual < i.QuantidadeMinima),
                    AlertasVencimento = g.Count(i => i.ValidadeEm != null && (DateTime?)i.ValidadeEm <= cutoffValidade),
                    ItensParados = g.Count(i => (decimal)i.QuantidadeAtual > 0 && (i.UltimaMovimentacaoEm ?? i.EntradaEm) < cutoffParado),
                    TotalItens = g.Count(),
                    ValorVencendo = g.Where(i => i.ValidadeEm != null && (DateTime?)i.ValidadeEm <= cutoffValidade)
                        .Sum(i => (decimal)i.CustoUnitario * (decimal)i.QuantidadeAtual)
                })
                .ToDictionaryAsync(x => x.LojaId);

            // Sales velocity by loja (via ItemEstoque.LojaId)
            var salesByLoja = await dbContext.MovimentacoesEstoque.AsNoTracking()
                .Where(m => m.EmpresaId == empresaId &&
                    m.Tipo == EasyStock.Domain.Enums.TipoMovimentacaoEstoque.Saida &&
                    m.Natureza == NaturezaMovimentacaoEstoque.Venda &&
                    m.EstornadaEm == null && !dbContext.Vendas.Any(v => v.Id == m.VendaId && v.CanceladaEm != null) && // #3754
                    m.DataMovimentacao >= de && m.DataMovimentacao <= ate &&
                    m.ItemEstoque != null && (m.ItemEstoque.LojaId ?? lojaUnica) != null)
                .GroupBy(m => (m.ItemEstoque!.LojaId ?? lojaUnica)!.Value)
                .Select(g => new
                {
                    LojaId = g.Key,
                    TotalSaidas = g.Sum(m => (decimal)m.Quantidade)
                })
                .ToDictionaryAsync(x => x.LojaId);

            var (faturadoDe, faturadoAte) = HorarioBrasil.JanelaUltimosDiasUtc(periodoDias);
            var faturamento = await dbContext.FaturamentoAsync(empresaId, faturadoDe, faturadoAte, lojaUnica);

            // Company-wide average daily sales for velocity scoring
            var totalEmpresaSaidas = salesByLoja.Values.Sum(s => s.TotalSaidas);
            var mediaEmpresaDiaria = (decimal)totalEmpresaSaidas / dias / lojas.Count;

            var result = lojas.Select(loja =>
            {
                var stock = stockByLoja.GetValueOrDefault(loja.Id);
                var sales = salesByLoja.GetValueOrDefault(loja.Id);

                var totalItens = stock?.TotalItens ?? 0;
                var totalSkus = stock?.TotalSkus ?? 0;
                var quantidadeEstoque = stock?.QuantidadeTotal ?? 0;
                var valorEstoque = stock?.ValorEstoque ?? 0m;
                var alertasCriticos = stock?.AlertasCriticos ?? 0;
                var itensAbaixoMinimo = stock?.ItensAbaixoMinimo ?? 0;
                var alertasVencimento = stock?.AlertasVencimento ?? 0;
                var itensParados = stock?.ItensParados ?? 0;
                var valorVencendo = stock?.ValorVencendo ?? 0m;
                var totalSaidas = sales?.TotalSaidas ?? 0;
                var receita = faturamento.Where(f => lojaUnica is not null || f.LojaId == loja.Id).Total();
                var mediaDiaria = (decimal)totalSaidas / dias;

                var alertasTotal = alertasCriticos + alertasVencimento + itensParados + itensAbaixoMinimo;
                var (score, classificacao) = CalcularHealthScore(totalItens, alertasCriticos, itensAbaixoMinimo,
                    mediaDiaria, mediaEmpresaDiaria, valorVencendo, valorEstoque, itensParados);

                return new LojaComparacao(
                    LojaId: loja.Id,
                    NomeLoja: loja.Nome,
                    HealthScore: score,
                    HealthClassificacao: classificacao,
                    ReceitaPeriodo: Dinheiro.Arredondar(receita),
                    TotalSkus: totalSkus,
                    QuantidadeEstoque: quantidadeEstoque,
                    ValorEstoque: Dinheiro.Arredondar(valorEstoque),
                    AlertasTotal: alertasTotal,
                    AlertasCriticos: alertasCriticos,
                    AlertasVencimento: alertasVencimento,
                    ItensParados: itensParados,
                    ItensAbaixoMinimo: itensAbaixoMinimo,
                    MediaVendasDiaria: Math.Round(mediaDiaria, 2));
            })
            .OrderByDescending(x => x.HealthScore)
            .ToList();

            await SetCachedAsync(cacheKey, result, ComparacaoTtl);
            return result;
        }

        public async Task<LojaResumoInteligencia?> GetResumoInteligenciaLojaAsync(Guid empresaId, Guid lojaId, int periodoDias = 30)
        {
            var cacheKey = $"analytics:resumo-loja:v3:{empresaId}:{lojaId}:{periodoDias}";
            var cached = await GetCachedAsync<LojaResumoInteligencia>(cacheKey);
            if (cached is not null) return cached;

            var loja = await dbContext.Lojas.AsNoTracking()
                .Where(l => l.Id == lojaId && l.EmpresaId == empresaId)
                .Select(l => new { l.Id, l.Nome })
                .FirstOrDefaultAsync();
            if (loja is null) return null;

            var dashboard = await _dashboard.GetDashboardResumoAsync(empresaId, periodoDias, lojaId);

            var ate = DateTime.UtcNow;
            var de = ate.AddDays(-periodoDias);
            var dias = Math.Max(1, periodoDias);
            var cutoffValidade = ate.AddDays(30);
            var cutoffParado = ate.AddDays(-90);

            // Extra per-store metrics for health score
            var storeItems = await dbContext.ItensEstoque.AsNoTracking().DaLoja(dbContext, empresaId, lojaId)
                .Where(i => i.EmpresaId == empresaId)
                .Select(i => new
                {
                    IsCritical = (decimal)i.QuantidadeAtual <= 2,
                    IsBelowMin = (decimal)i.QuantidadeAtual < i.QuantidadeMinima,
                    IsIdle = (decimal)i.QuantidadeAtual > 0 && (i.UltimaMovimentacaoEm ?? i.EntradaEm) < cutoffParado,
                    ValorVencendo = i.ValidadeEm != null && (DateTime?)i.ValidadeEm <= cutoffValidade
                        ? (decimal)i.CustoUnitario * (decimal)i.QuantidadeAtual : 0m
                })
                .ToListAsync();

            var totalItens = storeItems.Count;
            var alertasCriticos = storeItems.Count(i => i.IsCritical);
            var itensAbaixoMinimo = storeItems.Count(i => i.IsBelowMin);
            var itensParados = storeItems.Count(i => i.IsIdle);
            var valorVencendo = storeItems.Sum(i => i.ValorVencendo);

            // Company average for velocity scoring
            var empresaSaidas = await dbContext.MovimentacoesEstoque.AsNoTracking()
                .Where(m => m.EmpresaId == empresaId &&
                    m.Tipo == EasyStock.Domain.Enums.TipoMovimentacaoEstoque.Saida &&
                    m.Natureza == NaturezaMovimentacaoEstoque.Venda &&
                    m.DataMovimentacao >= de && m.DataMovimentacao <= ate)
                .Where(MovimentacaoAnalyticsFiltros.NaoEstornadaNemDeVendaCancelada(dbContext))
                .SumAsync(m => (decimal)m.Quantidade);
            var lojasCount = await dbContext.Lojas.AsNoTracking()
                .CountAsync(l => l.EmpresaId == empresaId && l.Ativa);
            var mediaEmpresaDiaria = lojasCount > 0 ? (decimal)empresaSaidas / dias / lojasCount : 0m;

            var (score, classificacao, dimStock, dimSales, dimExpiry, dimIdle, dimReplen) =
                CalcularHealthScoreDetalhado(totalItens, alertasCriticos, itensAbaixoMinimo,
                    dashboard.MediaVendasDiaria, mediaEmpresaDiaria,
                    valorVencendo, dashboard.ValorTotalEstoque, itensParados);

            // Last movement
            var ultimaMov = await dbContext.MovimentacoesEstoque.AsNoTracking()
                .Where(m => m.EmpresaId == empresaId)
                .DaLojaDoLote(dbContext, empresaId, lojaId)
                .OrderByDescending(m => m.DataMovimentacao)
                .Select(m => (DateTime?)m.DataMovimentacao)
                .FirstOrDefaultAsync();

            var result = new LojaResumoInteligencia(
                LojaId: loja.Id,
                NomeLoja: loja.Nome,
                TotalSkus: dashboard.TotalSkus,
                QuantidadeTotalEmEstoque: dashboard.QuantidadeTotalEmEstoque,
                ValorTotalEstoque: dashboard.ValorTotalEstoque,
                ValorCustoEstoque: dashboard.ValorCustoEstoque,
                AlertasEstoqueBaixo: dashboard.AlertasEstoqueBaixo,
                AlertasVencimento: dashboard.AlertasVencimento,
                AlertasItensParados: dashboard.AlertasItensParados,
                ItensAbaixoMinimo: itensAbaixoMinimo,
                MediaVendasDiaria: dashboard.MediaVendasDiaria,
                ReceitaPeriodo: dashboard.ReceitaEstimadaPeriodo,
                UltimaMovimentacao: ultimaMov,
                HealthScore: score,
                HealthClassificacao: classificacao,
                DimStockHealth: dimStock,
                DimSalesVelocity: dimSales,
                DimExpiryRisk: dimExpiry,
                DimIdleRisk: dimIdle,
                DimReplenishmentUrgency: dimReplen);

            await SetCachedAsync(cacheKey, result, ComparacaoTtl);
            return result;
        }

        public async Task<IReadOnlyList<ProdutoTurnover>> GetTopProdutosPorLojaAsync(
            Guid empresaId, Guid lojaId, int periodoDias = 30, int top = 10, bool ascending = false)
        {
            if (top <= 0) return [];

            var cacheKey = $"analytics:turnover:{empresaId}:{lojaId}:{periodoDias}:{top}:{ascending}";
            var cached = await GetCachedAsync<List<ProdutoTurnover>>(cacheKey);
            if (cached is not null) return cached;

            var de = DateTime.UtcNow.AddDays(-periodoDias);
            var ate = DateTime.UtcNow;
            var dias = Math.Max(1, periodoDias);

            var grouped = dbContext.MovimentacoesEstoque.AsNoTracking()
                .Where(m => m.EmpresaId == empresaId &&
                    m.Tipo == EasyStock.Domain.Enums.TipoMovimentacaoEstoque.Saida &&
                    m.Natureza == NaturezaMovimentacaoEstoque.Venda &&
                    m.DataMovimentacao >= de && m.DataMovimentacao <= ate)
                .Where(MovimentacaoAnalyticsFiltros.NaoEstornadaNemDeVendaCancelada(dbContext))
                .DaLojaDoLote(dbContext, empresaId, lojaId)
                .Join(dbContext.Produtos.AsNoTracking(), m => m.ProdutoId, p => p.Id, (m, p) => new
                {
                    m.ProdutoId,
                    NomeProduto = p.Nome,
                    Quantidade = (decimal)m.Quantidade,
                    Valor = (decimal?)m.ValorTotal ?? 0m
                })
                .GroupBy(x => new { x.ProdutoId, x.NomeProduto })
                .Select(g => new
                {
                    g.Key.ProdutoId,
                    g.Key.NomeProduto,
                    QuantidadeVendida = g.Sum(x => x.Quantidade),
                    ReceitaGerada = g.Sum(x => x.Valor)
                });

            var linhas = await (ascending
                ? grouped.OrderBy(x => x.QuantidadeVendida)
                : grouped.OrderByDescending(x => x.QuantidadeVendida))
                .ThenBy(x => x.ProdutoId)
                .Take(top)
                .ToListAsync();

            var result = linhas.Select(l => new ProdutoTurnover(
                    ProdutoId: l.ProdutoId,
                    NomeProduto: l.NomeProduto,
                    QuantidadeVendida: l.QuantidadeVendida,
                    ReceitaGerada: Dinheiro.Arredondar(l.ReceitaGerada),
                    TaxaSaidaDiaria: Math.Round(l.QuantidadeVendida / dias, 2)))
                .ToList();

            await SetCachedAsync(cacheKey, result, ComparacaoTtl);
            return result;
        }

        public async Task<IReadOnlyList<IndicadorAcao>> GetIndicadoresAcaoAsync(
            Guid empresaId, int periodoDias = 30, Guid? lojaId = null)
        {
            var cacheKey = $"analytics:indicadores:v3:{empresaId}:{periodoDias}:{lojaId}";
            var cached = await GetCachedAsync<List<IndicadorAcao>>(cacheKey);
            if (cached is not null) return cached;

            var comparacao = await GetComparacaoLojasAsync(empresaId, periodoDias);
            var lojasAlvo = lojaId.HasValue
                ? comparacao.Where(l => l.LojaId == lojaId.Value).ToList()
                : comparacao.ToList();

            var mediaHealth = comparacao.Count > 0 ? comparacao.Average(l => l.HealthScore) : 0m;
            var indicadores = new List<IndicadorAcao>();

            foreach (var loja in lojasAlvo)
            {
                // Health critico
                if (loja.HealthScore < 40)
                    indicadores.Add(new IndicadorAcao("atencao_imediata", "critico",
                        $"{loja.NomeLoja}: atenção imediata",
                        $"Score de saúde {loja.HealthScore:F0}/100 — abaixo do limiar crítico.",
                        loja.LojaId, loja.NomeLoja, null));

                // Alertas criticos
                if (loja.AlertasCriticos > 0)
                    indicadores.Add(new IndicadorAcao("alto_risco", "alto",
                        $"{loja.NomeLoja}: {loja.AlertasCriticos} item(ns) em estoque crítico",
                        "Itens com 2 unidades ou menos. Risco de ruptura iminente.",
                        loja.LojaId, loja.NomeLoja, null));

                // Bom desempenho
                if (loja.HealthScore >= 80)
                    indicadores.Add(new IndicadorAcao("bom_desempenho", "positivo",
                        $"{loja.NomeLoja}: excelente saúde operacional",
                        $"Score {loja.HealthScore:F0}/100 — operação saudável.",
                        loja.LojaId, loja.NomeLoja, null));

                // Itens parados
                if (loja.ItensParados > 0 && loja.QuantidadeEstoque > 0 &&
                    (decimal)loja.ItensParados / loja.QuantidadeEstoque > 0.3m)
                    indicadores.Add(new IndicadorAcao("excesso_ociosidade", "medio",
                        $"{loja.NomeLoja}: {loja.ItensParados} item(ns) parado(s)",
                        "Mais de 30% do estoque sem movimentação há 90+ dias.",
                        loja.LojaId, loja.NomeLoja, null));
                else if (loja.ItensParados > 0)
                    indicadores.Add(new IndicadorAcao("excesso_ociosidade", "baixo",
                        $"{loja.NomeLoja}: {loja.ItensParados} item(ns) parado(s)",
                        "Itens sem movimentação há 90+ dias.",
                        loja.LojaId, loja.NomeLoja, null));

                // Reposicao urgente
                if (loja.ItensAbaixoMinimo > 3)
                    indicadores.Add(new IndicadorAcao("urgencia_reposicao", "alto",
                        $"{loja.NomeLoja}: {loja.ItensAbaixoMinimo} itens abaixo do mínimo",
                        "Vários itens precisam de reposição urgente.",
                        loja.LojaId, loja.NomeLoja, null));
                else if (loja.ItensAbaixoMinimo > 0)
                    indicadores.Add(new IndicadorAcao("urgencia_reposicao", "medio",
                        $"{loja.NomeLoja}: {loja.ItensAbaixoMinimo} item(ns) abaixo do mínimo",
                        "Itens precisam de reposição.",
                        loja.LojaId, loja.NomeLoja, null));

                // Risco de vencimento
                if (loja.AlertasVencimento > 0)
                    indicadores.Add(new IndicadorAcao("risco_vencimento", "alto",
                        $"{loja.NomeLoja}: {loja.AlertasVencimento} item(ns) próximo(s) do vencimento",
                        "Itens com validade nos próximos 30 dias.",
                        loja.LojaId, loja.NomeLoja, null));

                // Oportunidade comercial
                if (mediaHealth > 0 && loja.MediaVendasDiaria > 0 && loja.HealthScore >= 60)
                    indicadores.Add(new IndicadorAcao("oportunidade", "positivo",
                        $"{loja.NomeLoja}: boa velocidade de vendas",
                        $"Média de {loja.MediaVendasDiaria:F1} un/dia. Considere ampliar mix.",
                        loja.LojaId, loja.NomeLoja, null));
            }

            // Sort: critico first, then alto, medio, baixo, positivo
            var severityOrder = new Dictionary<string, int>
            {
                ["critico"] = 0, ["alto"] = 1, ["medio"] = 2, ["baixo"] = 3, ["positivo"] = 4
            };
            var result = indicadores
                .OrderBy(i => severityOrder.GetValueOrDefault(i.Severidade, 5))
                .ThenBy(i => i.NomeLoja)
                .ToList();

            await SetCachedAsync(cacheKey, result, ComparacaoTtl);
            return result;
        }

        // ── Health Score Calculation ─────────────────────────────────────────

        private static (decimal Score, string Classificacao) CalcularHealthScore(
            int totalItens, int itensCriticos, int itensAbaixoMinimo,
            decimal mediaDiaria, decimal mediaEmpresaDiaria,
            decimal valorVencendo, decimal valorEstoque, int itensParados)
        {
            var (score, classificacao, _, _, _, _, _) = CalcularHealthScoreDetalhado(
                totalItens, itensCriticos, itensAbaixoMinimo,
                mediaDiaria, mediaEmpresaDiaria, valorVencendo, valorEstoque, itensParados);
            return (score, classificacao);
        }

        private static (decimal Score, string Classificacao,
            decimal DimStock, decimal DimSales, decimal DimExpiry, decimal DimIdle, decimal DimReplen)
            CalcularHealthScoreDetalhado(
                int totalItens, int itensCriticos, int itensAbaixoMinimo,
                decimal mediaDiaria, decimal mediaEmpresaDiaria,
                decimal valorVencendo, decimal valorEstoque, int itensParados)
        {
            var maxItens = Math.Max(totalItens, 1);

            // StockHealth (30%): fewer critical items = higher score
            var dimStock = Math.Max(0, 100m - (decimal)itensCriticos / maxItens * 100m);

            // SalesVelocity (25%): store rate vs company average
            decimal dimSales;
            if (mediaEmpresaDiaria <= 0)
                dimSales = mediaDiaria > 0 ? 100m : 50m;
            else
                dimSales = Math.Min(100m, mediaDiaria / mediaEmpresaDiaria * 100m);

            // ExpiryRisk (20%): less value at expiry risk = higher score
            var maxValor = Math.Max(valorEstoque, 1m);
            var dimExpiry = Math.Max(0, 100m - valorVencendo / maxValor * 100m);

            // IdleRisk (15%): fewer idle items = higher score
            var dimIdle = Math.Max(0, 100m - (decimal)itensParados / maxItens * 100m);

            // ReplenishmentUrgency (10%): fewer items below minimum = higher score
            var dimReplen = Math.Max(0, 100m - (decimal)itensAbaixoMinimo / maxItens * 100m);

            var score = Math.Round(
                0.30m * dimStock +
                0.25m * dimSales +
                0.20m * dimExpiry +
                0.15m * dimIdle +
                0.10m * dimReplen, 1);

            var classificacao = score switch
            {
                >= 80 => "Excelente",
                >= 60 => "Bom",
                >= 40 => "Atencao",
                _ => "Critico"
            };

            return (score, classificacao,
                Math.Round(dimStock, 1), Math.Round(dimSales, 1),
                Math.Round(dimExpiry, 1), Math.Round(dimIdle, 1), Math.Round(dimReplen, 1));
        }
    }
}
