using EasyStock.Application.Common;

namespace EasyStock.Api.BackgroundServices;

/// <summary>
/// Job para gerar relatórios mensais automaticamente.
/// Executa no primeiro dia de cada mês para gerar resumos consolidados.
/// </summary>
public sealed class RelatorioMensalJob(
    IServiceProvider serviceProvider,
    ILogger<RelatorioMensalJob> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Job de relatório mensal iniciado");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var now = DateTime.UtcNow;
                var nextRun = ProximaExecucaoUtc(now);
                var delay = nextRun - now;

                if (delay > TimeSpan.Zero)
                {
                    logger.LogInformation("Próximo relatório mensal em {Delay}", delay);
                    await Task.Delay(delay, stoppingToken);
                }

                // O instante agendado, nao o relogio: um timer adiantado em milissegundos ainda cairia no mes anterior.
                await GerarRelatoriosMensaisAsync(nextRun, stoppingToken);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Erro na geração de relatórios mensais");
                await Task.Delay(TimeSpan.FromHours(1), stoppingToken);
            }
        }
    }

    /// <summary>#3809: meia-noite de Brasilia do proximo dia 1 (a meia-noite UTC ainda e o ultimo dia do mes).</summary>
    private static DateTime ProximaExecucaoUtc(DateTime agoraUtc)
    {
        var hoje = HorarioBrasil.DataOperacional(agoraUtc);
        return HorarioBrasil.InicioRealDoDiaUtc(new DateOnly(hoje.Year, hoje.Month, 1).AddMonths(1));
    }

    private async Task GerarRelatoriosMensaisAsync(DateTime referenciaUtc, CancellationToken cancellationToken)
    {
        var mesAnterior = HorarioBrasil.DataOperacional(referenciaUtc).AddMonths(-1);
        // #3809: job sem usuario. Cada empresa num escopo com o tenant ligado; sem ele o filtro do EF zera o relatorio.
        await RodadaPorEmpresa.ExecutarAsync(
            serviceProvider.GetRequiredService<IServiceScopeFactory>(), logger, "Relatório mensal",
            (sp, empresaId, ct) => GerarRelatorioEmpresaAsync(sp, empresaId, mesAnterior.Year, mesAnterior.Month),
            cancellationToken);
    }

    private async Task GerarRelatorioEmpresaAsync(IServiceProvider sp, Guid empresaId, int ano, int mes)
    {
        var empresa = await sp.GetRequiredService<IEmpresaRepository>().GetByIdAsync(empresaId);
        if (empresa is null) return;
        var analyticsRepo = sp.GetRequiredService<IAnalyticsRepository>();

        var receita = await analyticsRepo.GetReceitaPorPeriodoAsync(empresa.Id, 1);
        var (margem, _) = await analyticsRepo.GetMargemPorProdutoAsync(empresa.Id, 30, 1, 50);
        var dashboard = await analyticsRepo.GetDashboardResumoAsync(empresa.Id, 30);

        var htmlReport = GerarHtmlRelatorio(
            empresa, dashboard, receita.FirstOrDefault(r => r.Ano == ano && r.Mes == mes), margem, ano, mes);

        var fileName = $"relatorio-{empresa.Id}-{ano}-{mes:00}.html";
        await using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(htmlReport));
        var fileUrl = await sp.GetRequiredService<IStorageService>().UploadAsync("relatorios", fileName, stream, "text/html");

        logger.LogInformation("Relatório mensal gerado para empresa {EmpresaId}: {FileUrl}", empresa.Id, fileUrl);
    }

    private static readonly System.Globalization.CultureInfo PtBr = System.Globalization.CultureInfo.GetCultureInfo("pt-BR");

    private static string Moeda(decimal valor) => "R$ " + valor.ToString("N2", PtBr);

    private static string Numero(decimal valor) => valor.ToString("0.###", PtBr);

    private static string GerarHtmlRelatorio(
        Empresa empresa,
        DashboardResumo dashboard,
        ReceitaPorPeriodo? receita,
        IReadOnlyList<MargemPorProduto> margem,
        int ano,
        int mes)
    {
        return $@"
<!DOCTYPE html>
<html>
<head>
    <title>Relatório Mensal - {empresa.Nome}</title>
    <style>
        body {{ font-family: Arial, sans-serif; margin: 20px; }}
        .header {{ background: #f0f0f0; padding: 20px; border-radius: 5px; }}
        .metric {{ margin: 10px 0; }}
        .metric strong {{ display: inline-block; width: 200px; }}
        table {{ border-collapse: collapse; width: 100%; margin-top: 20px; }}
        th, td {{ border: 1px solid #ddd; padding: 8px; text-align: left; }}
        th {{ background-color: #f2f2f2; }}
    </style>
</head>
<body>
    <div class='header'>
        <h1>Relatório Mensal - {empresa.Nome}</h1>
        <p>Período: {ano}/{mes:00}</p>
    </div>

    <h2>Resumo Geral</h2>
    <div class='metric'><strong>Total de SKUs:</strong> {dashboard.TotalSkus}</div>
    <div class='metric'><strong>Quantidade em Estoque:</strong> {Numero(dashboard.QuantidadeTotalEmEstoque)}</div>
    <div class='metric'><strong>Valor Total do Estoque:</strong> {Moeda(dashboard.ValorTotalEstoque)}</div>
    <div class='metric'><strong>Média Vendas Diárias:</strong> {Numero(dashboard.MediaVendasDiaria)} unidades</div>
    <div class='metric'><strong>Receita Estimada (30 dias):</strong> {Moeda(dashboard.ReceitaEstimadaPeriodo)}</div>
    <div class='metric'><strong>Alertas Ativos:</strong> {dashboard.AlertasEstoqueBaixo + dashboard.AlertasVencimento + dashboard.AlertasItensParados}</div>

    <h2>Receita do Mês</h2>
    {(receita != null ? $@"
    <div class='metric'><strong>Receita Bruta:</strong> {Moeda(receita.ReceitaBruta)}</div>
    <div class='metric'><strong>Total de Vendas:</strong> {receita.TotalVendas}</div>
    <div class='metric'><strong>Total de Itens Vendidos:</strong> {Numero(receita.TotalItensVendidos)}</div>
    <div class='metric'><strong>Ticket Médio:</strong> {Moeda(receita.TicketMedio)}</div>
    " : "<p>Sem dados de receita para o período.</p>")}

    <h2>Top 5 Produtos por Margem</h2>
    <table>
        <thead>
            <tr>
                <th>Produto</th>
                <th>Custo Médio</th>
                <th>Preço Médio</th>
                <th>Margem (%)</th>
                <th>Qtd Vendida</th>
            </tr>
        </thead>
        <tbody>
            {string.Join("", margem.Take(5).Select(p => $@"
            <tr>
                <td>{p.NomeProduto}</td>
                <td>{Moeda(p.CustoMedio)}</td>
                <td>{Moeda(p.PrecoMedioVenda)}</td>
                <td>{p.MargemPercentual.ToString("N1", PtBr)}%</td>
                <td>{Numero(p.QuantidadeVendida)}</td>
            </tr>"))}
        </tbody>
    </table>
</body>
</html>";
    }
}
