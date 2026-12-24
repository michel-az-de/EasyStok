using System.Text.RegularExpressions;
using FluentAssertions;

namespace EasyStock.ArchitectureTests;

/// <summary>
/// #4061: a API fala com o operador como o Console, "tente de novo" (docs/plan/balcao-ux/README.md 3.5).
/// O verbo "mandar" fica fora da guarda porque aparece em comentário e em texto ao cliente.
/// A leitura é por linha: frase quebrada em duas strings escapa.
/// </summary>
[Trait("Category", "Architecture")]
public class TermoTenteDeNovoTests
{
    private static readonly Regex TermoAntigo = new(@"\btent(?:ar|e)\s+novamente\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    // Texto que só o cliente final lê (voz da Casa), com a quantidade exata de linhas por arquivo.
    private static readonly Dictionary<string, int> Isentos = new(StringComparer.OrdinalIgnoreCase)
    {
        ["EasyStock.Api/Controllers/Storefront/AuthController.cs"] = 1,
        ["EasyStock.Api/Data/NotificacoesGlobaisSeed.cs"] = 2,
        ["EasyStock.Application/UseCases/Storefront/Checkout/Idempotency/CheckoutEmAndamentoException.cs"] = 1,
        ["EasyStock.Application/UseCases/Storefront/Pedidos/GerarPixDoPedidoUseCase.cs"] = 2,
    };

    [Fact]
    public void Api_FalaTenteDeNovo_ComOOperador()
    {
        var raiz = ArchTestPaths.SolutionRoot();
        var achados = new List<string>();
        var vistos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var arquivo in Arquivos(raiz))
        {
            var caminho = Path.GetRelativePath(raiz, arquivo).Replace('\\', '/');
            if (caminho.Contains("/bin/") || caminho.Contains("/obj/")) continue;

            var linhas = File.ReadLines(arquivo)
                .Select((texto, i) => (Texto: texto.TrimStart(), Numero: i + 1))
                .Where(l => !l.Texto.StartsWith("//") && !l.Texto.StartsWith('*') && TermoAntigo.IsMatch(l.Texto))
                .Select(l => $"{caminho}:{l.Numero}")
                .ToList();

            if (!Isentos.TryGetValue(caminho, out var esperado))
                achados.AddRange(linhas);
            else if (vistos.Add(caminho) && linhas.Count != esperado)
                achados.Add($"{caminho}: isenção declara {esperado} linha(s), achou {linhas.Count}");
        }

        // Isenção de arquivo que saiu do lugar não fica valendo em silêncio; cobre também a varredura vazia.
        achados.AddRange(Isentos.Keys.Except(vistos, StringComparer.OrdinalIgnoreCase).Select(c => $"{c}: isenção sem arquivo"));

        achados.Should().BeEmpty("a API fala \"tente de novo\" ao operador, como o Console (#4061, docs/plan/balcao-ux/README.md 3.5)");
    }

    private static IEnumerable<string> Arquivos(string raiz) =>
        Directory.EnumerateDirectories(raiz, "EasyStock.*")
            .Where(EhProducao)
            .SelectMany(pasta => Directory.EnumerateFiles(pasta, "*.cs", SearchOption.AllDirectories));

    private static bool EhProducao(string pasta)
    {
        var nome = Path.GetFileName(pasta);
        return nome is "EasyStock.Api" or "EasyStock.Application" or "EasyStock.Domain"
            || (nome.StartsWith("EasyStock.Infra", StringComparison.Ordinal) && !nome.EndsWith("Tests", StringComparison.Ordinal));
    }
}
