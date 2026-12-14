using EasyStock.Domain.Sales;
using EasyStock.Application.Common;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Infra.Postgre.Data;
using Microsoft.Extensions.Caching.Distributed;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace EasyStock.Infra.Postgre.Repositories;

/// <summary>Consultas de analytics para receita, margem e vendas por canal.</summary>
internal sealed class ReceitaAnalyticsQueries(EasyStockDbContext dbContext, IDistributedCache? cache = null)
{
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

    private static readonly TimeSpan ReceitaTtl = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan MargemTtl = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan CanalTtl = TimeSpan.FromMinutes(10);

    public async Task<IReadOnlyList<ReceitaPorPeriodo>> GetReceitaPorPeriodoAsync(Guid empresaId, int meses = 12, Guid? lojaId = null)
    {
        var cacheKey = $"analytics:receita:{empresaId}:{meses}:{lojaId}";
        var cached = await GetCachedAsync<List<ReceitaPorPeriodo>>(cacheKey);
        if (cached is not null) return cached;

        var de = DateTime.SpecifyKind(DateTime.UtcNow.AddMonths(-meses), DateTimeKind.Utc);

        var vendasQuery = dbContext.Vendas
            .AsNoTracking()
            .Where(v => v.EmpresaId == empresaId && v.DataVenda >= de && v.Natureza == NaturezaMovimentacaoEstoque.Venda
                && v.CanceladaEm == null); // #2844: doação, perda e ajuste não são receita. #3754: venda cancelada também não
        if (lojaId.HasValue)
            vendasQuery = vendasQuery.Where(v => v.LojaId == lojaId.Value);

        // Busca DataVenda completa (timestamptz Kind=Utc) para converter ao mes BRT em memoria.
        // Antes, groupBy por v.DataVenda.Year/Month (UTC) jogava vendas de 22h-23h59 BRT
        // no bucket do mes seguinte na virada de mes.
        var raw = await vendasQuery
            .Select(v => new
            {
                v.DataVenda,
                ValorTotal = (decimal)v.ValorTotal,
                TotalItens = v.ItensVenda != null ? v.ItensVenda.Sum(i => (decimal)i.Quantidade) : 0
            })
            .ToListAsync();

        var result = raw
            .GroupBy(v => { var d = HorarioBrasil.DataOperacional(v.DataVenda); return new { d.Year, d.Month }; })
            .Select(g =>
            {
                var totalVendas = g.Count();
                var receita = g.Sum(v => v.ValorTotal);
                var totalItens = g.Sum(v => v.TotalItens);
                return new ReceitaPorPeriodo(
                    Ano: g.Key.Year,
                    Mes: g.Key.Month,
                    ReceitaBruta: Math.Round(receita, 2),
                    TotalVendas: totalVendas,
                    TotalItensVendidos: totalItens,
                    TicketMedio: totalVendas > 0 ? Math.Round(receita / totalVendas, 2) : 0m);
            })
            .OrderBy(x => x.Ano).ThenBy(x => x.Mes)
            .ToList();

        await SetCachedAsync(cacheKey, result, ReceitaTtl);
        return result;
    }

    public async Task<(IReadOnlyList<MargemPorProduto> Items, int TotalCount)> GetMargemPorProdutoAsync(Guid empresaId, int dias = 30, int page = 1, int pageSize = 20, Guid? lojaId = null)
    {
        // #2510: guarda a lista inteira ordenada; o total é dela, não da página.
        var todos = await GetMargemOrdenadaAsync(empresaId, dias, lojaId);
        return (todos.Skip((page - 1) * pageSize).Take(pageSize).ToList(), todos.Count);
    }

    private async Task<List<MargemPorProduto>> GetMargemOrdenadaAsync(Guid empresaId, int dias, Guid? lojaId)
    {
        var cacheKey = $"analytics:margem-ordenada:{empresaId}:{dias}:{lojaId}";
        var cached = await GetCachedAsync<List<MargemPorProduto>>(cacheKey);
        if (cached is not null) return cached;

        var de = DateTime.UtcNow.AddDays(-dias);

        var movQuery = dbContext.MovimentacoesEstoque
            .AsNoTracking()
            .Where(m => m.EmpresaId == empresaId &&
                m.Tipo == TipoMovimentacaoEstoque.Saida &&
                m.Natureza == NaturezaMovimentacaoEstoque.Venda &&
                m.DataMovimentacao >= de &&
                m.ValorUnitario != null)
            .Where(MovimentacaoAnalyticsFiltros.NaoEstornadaNemDeVendaCancelada(dbContext));
        if (lojaId.HasValue)
            movQuery = movQuery.Where(m => m.ItemEstoque != null && m.ItemEstoque.LojaId == lojaId.Value);

        var raw = await movQuery
            .Join(dbContext.Produtos.AsNoTracking(),
                m => m.ProdutoId,
                p => p.Id,
                (m, p) => new { m, p })
            .GroupJoin(dbContext.ItensEstoque.AsNoTracking(),
                x => x.m.ItemEstoqueId,
                ie => ie.Id,
                (x, ies) => new { x.m, x.p, ies })
            .SelectMany(
                x => x.ies.DefaultIfEmpty(),
                (x, ie) => new
                {
                    x.m.ProdutoId,
                    NomeProduto = x.p.Nome,
                    CustoUnitario = ie != null ? (decimal)ie.CustoUnitario : (x.p.CustoReferencia != null ? (decimal)x.p.CustoReferencia : 0m),
                    PrecoVenda = (decimal)x.m.ValorUnitario!,
                    Quantidade = (decimal)x.m.Quantidade
                })
            .ToListAsync();

        var result = raw
            .GroupBy(x => new { x.ProdutoId, x.NomeProduto })
            .Select(g =>
            {
                var custoMedio = g.Average(x => x.CustoUnitario);
                var precoMedio = g.Average(x => x.PrecoVenda);
                var qtdVendida = g.Sum(x => x.Quantidade);
                var margemAbs = precoMedio - custoMedio;
                // Margem bruta sobre o preco, a mesma do dashboard (nao markup sobre o custo).
                var margemPct = precoMedio > 0 ? margemAbs / precoMedio * 100m : 0m;
                return new MargemPorProduto(
                    ProdutoId: g.Key.ProdutoId,
                    NomeProduto: g.Key.NomeProduto,
                    CustoMedio: Math.Round(custoMedio, 2),
                    PrecoMedioVenda: Math.Round(precoMedio, 2),
                    MargemAbsoluta: Math.Round(margemAbs, 2),
                    MargemPercentual: Math.Round(margemPct, 2),
                    QuantidadeVendida: qtdVendida);
            })
            .OrderByDescending(x => x.MargemPercentual)
            .ToList();

        await SetCachedAsync(cacheKey, result, MargemTtl);
        return result;
    }

    public async Task<IReadOnlyList<VendaPorCanal>> GetVendasPorCanalAsync(Guid empresaId, DateTime de, DateTime ate, Guid? lojaId = null)
    {
        var cacheKey = $"analytics:canal:{empresaId}:{de:yyyyMMdd}:{ate:yyyyMMdd}:{lojaId}";
        var cached = await GetCachedAsync<List<VendaPorCanal>>(cacheKey);
        if (cached is not null) return cached;

        var vendasQuery = dbContext.Vendas
            .AsNoTracking()
            .Where(v => v.EmpresaId == empresaId && v.Natureza == NaturezaMovimentacaoEstoque.Venda && v.CanceladaEm == null && // #2844, #3754
                v.DataVenda >= DateTime.SpecifyKind(de, DateTimeKind.Utc) &&
                v.DataVenda <= DateTime.SpecifyKind(ate, DateTimeKind.Utc));
        if (lojaId.HasValue)
            vendasQuery = vendasQuery.Where(v => v.LojaId == lojaId.Value);

        var raw = await vendasQuery
            .Select(v => new
            {
                v.Canal,
                ValorTotal = (decimal)v.ValorTotal,
                TotalItens = v.ItensVenda != null ? v.ItensVenda.Sum(i => (decimal)i.Quantidade) : 0
            })
            .ToListAsync();

        var totalReceita = raw.Sum(v => v.ValorTotal);

        var result = raw
            .GroupBy(v => v.Canal)
            .Select(g =>
            {
                var totalVendas = g.Count();
                var receita = g.Sum(v => v.ValorTotal);
                var totalItens = g.Sum(v => v.TotalItens);
                return new VendaPorCanal(
                    Canal: g.Key,
                    TotalVendas: totalVendas,
                    TotalItensVendidos: totalItens,
                    ReceitaTotal: Math.Round(receita, 2),
                    TicketMedio: totalVendas > 0 ? Math.Round(receita / totalVendas, 2) : 0m,
                    PercentualReceita: totalReceita > 0 ? Math.Round(receita / totalReceita * 100m, 2) : 0m);
            })
            .OrderByDescending(x => x.ReceitaTotal)
            .ToList();

        await SetCachedAsync(cacheKey, result, CanalTtl);
        return result;
    }

    /// <summary>
    /// #2928 (S5): pedidos por plataforma e campanha do anúncio. Pedido válido = não cancelado e não rascunho, na
    /// janela de <c>CriadoEm</c>. Campanha é a UTM; sem UTM (Click-to-WhatsApp) cai no título do anúncio. Total é
    /// value object convertido, então a soma fecha em memória sobre colunas mínimas, como as consultas vizinhas.
    /// </summary>
    public async Task<IReadOnlyList<PedidoPorAnuncio>> GetPedidosPorAnuncioAsync(Guid empresaId, DateTime de, DateTime ate)
    {
        var linhas = await dbContext.Pedidos
            .AsNoTracking()
            .Where(p => p.EmpresaId == empresaId
                && p.Status != StatusPedidoMapper.Cancelado && p.Status != StatusPedidoMapper.Rascunho
                && p.CriadoEm >= DateTime.SpecifyKind(de, DateTimeKind.Utc)
                && p.CriadoEm <= DateTime.SpecifyKind(ate, DateTimeKind.Utc))
            .Select(p => new
            {
                Plataforma = p.OrigemAnuncio!.Plataforma,
                p.OrigemAnuncio!.Campanha,
                p.OrigemAnuncio!.TituloAnuncio,
                Total = p.Total,
            })
            .ToListAsync();

        return linhas
            .GroupBy(l => (l.Plataforma, Campanha: l.Campanha ?? l.TituloAnuncio))
            .Select(g => new PedidoPorAnuncio(g.Key.Plataforma, g.Key.Campanha, g.Count(), g.Sum(l => (decimal)l.Total)))
            .ToList();
    }
}
