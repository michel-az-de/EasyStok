using System.Text.RegularExpressions;
using FluentAssertions;

namespace EasyStock.ArchitectureTests;

/// <summary>
/// #2373: dinheiro se arredonda por <c>Dinheiro.Arredondar</c> (2 casas, meio para longe do zero). <c>Math.Round</c> ou
/// <c>decimal.Round</c> com 2 casas fora dele só fica quando entra na lista abaixo, com a contagem e o motivo. A lista
/// só diminui: arquivo com menos ocorrências que o declarado também reprova.
/// </summary>
[Trait("Category", "Architecture")]
public class ArredondamentoDeDinheiroTemUmDonoTests
{
    private static readonly string[] PastasDoNucleo =
    {
        "EasyStock.Domain",
        "EasyStock.Application",
        "EasyStock.Infra.Postgre",
        "EasyStock.Infra.Async",
        "EasyStock.Infra.Integrations",
        "EasyStock.Infra.Notifications",
        "EasyStock.Api",
        "EasyStock.Worker",
    };

    private const string Dono = "EasyStock.Domain/ValueObjects/Dinheiro.cs";

    private static readonly Dictionary<string, (int Ocorrencias, string Motivo)> Permitidos = new()
    {
        ["EasyStock.Domain/Entities/Atendimento/CreditoClienteComanda.cs"] = (2, "valida casas, não arredonda"),
        ["EasyStock.Application/Services/Storefront/CheckoutCoreService.cs"] = (1, "valida casas, não arredonda"),
        ["EasyStock.Application/UseCases/Atendimento/Comanda/ComandaClienteUseCase.cs"] = (1, "valida casas, não arredonda"),
        ["EasyStock.Application/UseCases/Atendimento/Ocorrencias/ReembolsarPedidoUseCase.cs"] = (1, "valida casas, não arredonda"),
        ["EasyStock.Application/UseCases/Caixa/ValidacaoCaixa.cs"] = (1, "valida casas, não arredonda"),
        ["EasyStock.Application/UseCases/FecharCaixa/FecharCaixaUseCase.cs"] = (1, "valida casas, não arredonda"),
        ["EasyStock.Application/UseCases/Pedidos/Cobranca/EstornosOnlineService.cs"] = (2, "valida casas, não arredonda"),
        ["EasyStock.Application/UseCases/Pedidos/Cobranca/RegistrarEstornoManualUseCase.cs"] = (1, "valida casas, não arredonda"),
        ["EasyStock.Application/UseCases/RegistrarPagamentoPedido/RegistrarPagamentoPedidoUseCase.cs"] = (1, "valida casas, não arredonda"),
        ["EasyStock.Domain/ValueObjects/Dimensoes.cs"] = (3, "medida (dimensões)"),
        ["EasyStock.Domain/Entities/ItemEstoque.cs"] = (1, "quantidade por dia ou média de quantidade"),
        ["EasyStock.Api/BackgroundServices/RecalcularVelocidadesJob.cs"] = (1, "quantidade por dia ou média de quantidade"),
        ["EasyStock.Application/UseCases/Inteligencia/Board/GetBoardUseCase.cs"] = (2, "quantidade por dia ou média de quantidade"),
        ["EasyStock.Application/UseCases/Inteligencia/ProjecaoRuptura/CalcularProjecaoRupturaUseCase.cs"] = (1, "quantidade por dia ou média de quantidade"),
        ["EasyStock.Application/UseCases/Inteligencia/Rotatividade/CalcularRotatividadeUseCase.cs"] = (4, "quantidade por dia ou média de quantidade"),
        ["EasyStock.Infra.Postgre/Repositories/AnalyticsRepository.StoreIntelligence.cs"] = (2, "quantidade por dia ou média de quantidade"),
        ["EasyStock.Infra.Postgre/Repositories/DashboardAnalyticsQueries.cs"] = (1, "quantidade por dia ou média de quantidade"),
        ["EasyStock.Infra.Postgre/Repositories/EstoqueAnalyticsQueries.cs"] = (2, "quantidade por dia ou média de quantidade"),
        ["EasyStock.Infra.Postgre/Repositories/PedidoFornecedorRepository.cs"] = (2, "frequência de compra e prazo em dias"),
        ["EasyStock.Infra.Postgre/Repositories/ReceitaAnalyticsQueries.cs"] = (2, "percentual"),
        ["EasyStock.Infra.Integrations/Geocoding/PhotonSugestaoEnderecoClient.cs"] = (2, "coordenada"),
        ["EasyStock.Api/Mobile/Services/LegacySnapshotImportService.cs"] = (1, "área que sai na #3710"),
        ["EasyStock.Api/Mobile/Services/Linkers/OrderLinker.Ajuste.cs"] = (1, "área que sai na #3710"),
    };

    private static readonly Regex Chamada = new(@"\b(?:Math|[Dd]ecimal)\.Round\s*\(", RegexOptions.Compiled);

    [Fact]
    public void Arredondamento_de_duas_casas_fica_no_dono_ou_na_lista_com_motivo()
    {
        var raiz = RepoPaths.FindRepoRoot();
        var achados = PastasDoNucleo
            .SelectMany(pasta => Directory.EnumerateFiles(Path.Combine(raiz, pasta), "*.cs", SearchOption.AllDirectories))
            .Select(arquivo => (Caminho: Path.GetRelativePath(raiz, arquivo).Replace('\\', '/'), Arquivo: arquivo))
            .Where(a => a.Caminho != Dono && !a.Caminho.Split('/').Any(p => p is "obj" or "bin" or ".nuget"))
            .Select(a => (a.Caminho, Quantas: ContarDuasCasas(File.ReadAllText(a.Arquivo))))
            .Where(a => a.Quantas > 0)
            .ToDictionary(a => a.Caminho, a => a.Quantas);

        var divergencias = achados.Keys.Union(Permitidos.Keys)
            .Select(c => (Caminho: c, Achadas: achados.GetValueOrDefault(c), Declaradas: Permitidos.GetValueOrDefault(c).Ocorrencias))
            .Where(d => d.Achadas != d.Declaradas)
            .Select(d => $"{d.Caminho}: {d.Achadas} no código, {d.Declaradas} na lista")
            .Order();

        string.Join(Environment.NewLine, divergencias).Should().BeEmpty(
            "dinheiro se arredonda por Dinheiro.Arredondar; o que não é dinheiro ou vai para o SQL entra na lista com o motivo");
    }

    /// <summary>Conta as chamadas cujo segundo argumento é o literal 2, com ou sem nome, mesmo com parênteses ou quebra de linha.</summary>
    private static int ContarDuasCasas(string codigo) =>
        Chamada.Matches(codigo).Count(m => SegundoArgumento(codigo, m.Index + m.Length) is "2" or "decimals: 2" or "digits: 2");

    private static string? SegundoArgumento(string codigo, int inicio)
    {
        var profundidade = 0;
        var comecoDoSegundo = -1;
        for (var i = inicio; i < codigo.Length; i++)
        {
            var c = codigo[i];
            if (c is '(' or '[' or '{') profundidade++;
            else if (profundidade > 0 && c is ')' or ']' or '}') profundidade--;
            else if (profundidade == 0 && c is ',' or ')')
            {
                if (comecoDoSegundo >= 0) return codigo[comecoDoSegundo..i].Trim();
                if (c == ')') return null;
                comecoDoSegundo = i + 1;
            }
        }

        return null;
    }
}
