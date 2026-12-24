using EasyStock.Application.Common;
using System.Runtime.CompilerServices;
using System.Text.Json;
using EasyStock.Application.Reporting;
using EasyStock.Application.Reporting.Definitions.VendasPorPeriodo;
using EasyStock.Domain.Defaults;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Reporting;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Infra.Postgre.Repositories;
using Microsoft.EntityFrameworkCore;

namespace EasyStock.Infra.Async.Reporting.Handlers;

/// <summary>
/// Handler do relatório "Vendas por período" (Tenant).
/// Usa <see cref="ITenantScopedQueryBuilder"/> para isolamento explícito por empresa (ADR-R07).
/// Lista o que a regra única do faturamento conta: pedido entregue e venda avulsa (#3809).
/// </summary>
public sealed class VendasPorPeriodoHandler(
    EasyStockDbContext       db,
    ITenantScopedQueryBuilder tenantQuery,
    IReportExecutionScope     scope)
    : IReportHandler<VendasPorPeriodoParams, VendasPorPeriodoRow>
{
    private static readonly JsonSerializerOptions _jsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    public ReportSchema GetSchema(VendasPorPeriodoParams parametros)
    {
        var fileNameBase = $"vendas-por-periodo_{parametros.De:yyyy-MM-dd}_a_{parametros.Ate:yyyy-MM-dd}";

        return new ReportSchema(
            title:        "Vendas por período",
            fileNameBase: fileNameBase,
            columns:
            [
                new("DataVenda",                "Data/Hora",                          0, "dd/MM/yyyy HH:mm:ss"),
                new("NumeroNotaFiscal",         "NF",                                 1),
                new("IdCurto",                  "ID (curto)",                         2),
                new("LojaNome",                 "Loja",                               3),
                new("VendedorNome",             "Vendedor",                           4),
                new("FormaPagamentoPrincipal",  "Forma de pagamento",                 5),
                new("QtdItens",                 "Qtd. itens",                         6),
                new("Subtotal",                 "Subtotal (R$)",                      7, "0.00"),
                new("ValorDesconto",            "Desconto (R$)",                      8, "0.00"),
                new("ValorTotal",               "Total (R$)",                         9, "0.00"),
            ]);
    }

    public async Task ValidateAsync(VendasPorPeriodoParams parametros, CancellationToken ct)
    {
        if (parametros.De > parametros.Ate)
            throw new ArgumentException(
                "A data final deve ser igual ou posterior à inicial.",
                nameof(parametros.Ate));

        if (parametros.Ate.DayNumber - parametros.De.DayNumber > 365 * 2)
            throw new ArgumentException(
                "Para períodos maiores que 24 meses, divida em gerações menores.",
                nameof(parametros.Ate));
    }

    public async IAsyncEnumerable<VendasPorPeriodoRow> StreamAsync(
        VendasPorPeriodoParams parametros,
        [EnumeratorCancellation] CancellationToken ct)
    {
        // #2441: dia civil de Brasília em UTC real; timestamptz não aceita Kind=Unspecified.
        var (de, ate) = HorarioBrasil.JanelaPeriodoUtc(parametros.De, parametros.Ate);
        var empresaId = scope.EmpresaId
            ?? throw new InvalidOperationException("Relatório de vendas sem empresa no escopo da execução.");

        // #3809: quem entra e o valor vêm da regra única do faturamento; o resto aqui só preenche as colunas.
        var lancamentos = await db.LancamentosDeFaturamentoAsync(empresaId, de, ate, parametros.LojaId, ct);
        var lojas = await tenantQuery.Query<Loja>().ToDictionaryAsync(l => l.Id, l => l.Nome, ct);
        var colunas = await ColunasDasVendasAsync(empresaId, lancamentos, parametros.VendedorId, ct);
        if (parametros.VendedorId is null) // pedido não tem vendedor
            await AcrescentarColunasDosPedidosAsync(colunas, lancamentos, ct);

        foreach (var l in lancamentos.OrderBy(l => l.Em))
        {
            var id = l.PedidoId ?? l.VendaId!.Value;
            if (!colunas.TryGetValue(id, out var c)) continue;
            if (parametros.FormaPagamento is { Length: > 0 } forma && c.FormaPagamento != forma) continue;

            yield return new VendasPorPeriodoRow(
                DataVenda:               OperacionalFuso.ParaBrasilia(l.Em), // #3758: exibe em Brasilia, nao em UTC
                NumeroNotaFiscal:        c.NumeroNotaFiscal,
                IdCurto:                 id.ToString()[..8],
                LojaNome:                l.LojaId is { } loja ? lojas.GetValueOrDefault(loja) : null,
                VendedorNome:            c.VendedorNome,
                FormaPagamentoPrincipal: c.FormaPagamento,
                QtdItens:                c.QtdItens,
                Subtotal:                c.Subtotal,
                ValorDesconto:           c.Desconto,
                ValorTotal:              l.Valor);
        }
    }

    private sealed record Colunas(
        string? NumeroNotaFiscal, string? VendedorNome, string? FormaPagamento, int QtdItens, decimal Subtotal, decimal Desconto);

    private async Task<Dictionary<Guid, Colunas>> ColunasDasVendasAsync(
        Guid empresaId, IReadOnlyList<LancamentoFaturado> lancamentos, Guid? vendedorId, CancellationToken ct)
    {
        var ids = lancamentos.Where(l => l.VendaId.HasValue).Select(l => l.VendaId!.Value).ToList();
        var query = tenantQuery.Query<Venda>().Where(v => ids.Contains(v.Id));
        if (vendedorId.HasValue)
            query = query.Where(v => v.VendedorId == vendedorId.Value);

        return await query
            .Select(v => new
            {
                v.Id,
                Colunas = new Colunas(
                    v.NumeroNotaFiscal,
                    v.VendedorId == null ? null
                        // Usuario não tem EmpresaId: o nome só sai com vínculo na empresa, a mesma regra da escrita (#3099).
                        : db.Usuarios.Where(u => u.Id == v.VendedorId
                                && db.UsuariosEmpresas.Any(e => e.UsuarioId == u.Id && e.EmpresaId == empresaId))
                            .Select(u => u.Nome).FirstOrDefault(),
                    v.FormaPagamentoPrincipal,
                    db.ItensVenda.Count(i => i.VendaId == v.Id),
                    v.Subtotal != null ? v.Subtotal.Valor : v.ValorTotal.Valor,
                    v.ValorDesconto != null ? v.ValorDesconto.Valor : 0m)
            })
            .AsNoTracking()
            .ToDictionaryAsync(v => v.Id, v => v.Colunas, ct);
    }

    private async Task AcrescentarColunasDosPedidosAsync(
        Dictionary<Guid, Colunas> colunas, IReadOnlyList<LancamentoFaturado> lancamentos, CancellationToken ct)
    {
        var ids = lancamentos.Where(l => l.PedidoId.HasValue).Select(l => l.PedidoId!.Value).ToList();
        var pedidos = await tenantQuery.Query<Pedido>()
            .Include(p => p.Itens)
            .Include(p => p.Pagamentos)
            .Where(p => ids.Contains(p.Id))
            .AsNoTracking()
            .ToListAsync(ct);

        foreach (var p in pedidos)
            colunas[p.Id] = new Colunas(
                NumeroNotaFiscal: null,
                VendedorNome:     null,
                FormaPagamento:   p.Pagamentos.MaxBy(x => x.Valor)?.Metodo,
                QtdItens:         p.Itens.Count(i => !i.EhLinhaDeFrete),
                Subtotal:         p.Total.Valor + p.Desconto,
                Desconto:         p.Desconto);
    }

    public VendasPorPeriodoParams DeserializeParams(string paramsJson) =>
        JsonSerializer.Deserialize<VendasPorPeriodoParams>(paramsJson, _jsonOptions)
            ?? throw new InvalidOperationException("Falha ao deserializar VendasPorPeriodoParams.");
}
