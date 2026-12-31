using System.Text.RegularExpressions;
using FluentAssertions;

namespace EasyStock.ArchitectureTests;

/// <summary>
/// #4143: nenhum método novo da Application passa de 100 linhas (da chave de abertura à de fechamento).
/// A lista guarda os que já passavam, com o tamanho de hoje, e só diminui: quem está nela também não cresce (#4146).
/// </summary>
[Trait("Category", "Architecture")]
public class MetodoLongoNaApplicationTests
{
    private const int Teto = 100;

    private static readonly IReadOnlyDictionary<string, int> Divida = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["EasyStock.Application/DependencyInjection/ServiceCollectionExtensions.Core.cs::AddEasyStockCoreUseCases"] = 137,
        ["EasyStock.Application/Services/Notifications/NotificadorService.cs::ProcessarEventoInternoAsync"] = 165,
        ["EasyStock.Application/Services/PedidoEstoqueIntegrationService.cs::DescontarAsync"] = 152,
        ["EasyStock.Application/Services/Storefront/CheckoutCoreService.cs::CriarPedidoComReservaAsync"] = 151,
        ["EasyStock.Application/UseCases/Admin/CriarTenantPorAdmin/CriarTenantPorAdminUseCase.cs::ExecuteAsync"] = 109,
        ["EasyStock.Application/UseCases/Admin/Storefront/Cardapio/AdicionarCardapioItemAdmin/AdicionarCardapioItemAdminUseCase.cs::PrepararAsync"] = 134,
        ["EasyStock.Application/UseCases/Atendimento/Comanda/ComandaClienteUseCase.cs::EnviarAsync"] = 120,
        ["EasyStock.Application/UseCases/Atendimento/Comanda/ComandaClienteUseCase.cs::EstadoAsync"] = 103,
        ["EasyStock.Application/UseCases/Atendimento/Comanda/ConfirmarAlteracaoComandaUseCase.cs::ExecuteAsync"] = 188,
        ["EasyStock.Application/UseCases/Atendimento/Inbox/EnviarModeloConversaUseCase.cs::ExecuteAsync"] = 101,
        ["EasyStock.Application/UseCases/Atendimento/Lembretes/AvaliarLembretesUseCase.cs::ExecuteAsync"] = 129,
        ["EasyStock.Application/UseCases/Atendimento/Webhook/ProcessarEventoWhatsAppUseCase.cs::ProcessarEcoAsync"] = 126,
        ["EasyStock.Application/UseCases/AtualizarStatusPedido/AtualizarStatusPedidoUseCase.cs::ExecuteAsync"] = 179,
        ["EasyStock.Application/UseCases/CadastrarProduto/CadastrarProdutoUseCase.cs::ExecuteAsync"] = 219,
        ["EasyStock.Application/UseCases/CriarPedido/CriarPedidoUseCase.cs::ExecuteAsync"] = 164,
        ["EasyStock.Application/UseCases/CriarSugestaoCompra/CriarSugestaoCompraUseCase.cs::ExecuteAsync"] = 143,
        ["EasyStock.Application/UseCases/Etiquetas/Folha/GerarFolhaEtiquetasPdfUseCase.cs::Planejar"] = 104,
        ["EasyStock.Application/UseCases/FinalizarVendaBalcao/FinalizarVendaBalcaoUseCase.cs::ExecutarNaTransacaoAsync"] = 139,
        ["EasyStock.Application/UseCases/Financeiro/Pagamentos/ReconciliarPixParcelaReceberUseCase.cs::ExecuteAsync"] = 139,
        ["EasyStock.Application/UseCases/GerenciarComposicao/GerenciarComposicaoUseCase.cs::SubstituirAsync"] = 128,
        ["EasyStock.Application/UseCases/GerenciarProduto/Queries/ObterDetalheProdutoUseCase.cs::ExecuteAsync"] = 111,
        ["EasyStock.Application/UseCases/Pedido/ProcessarRecebimentoPedidoFornecedorUseCase.cs::ExecutarDentroDaTransacaoAsync"] = 189,
        ["EasyStock.Application/UseCases/Pedidos/Cobranca/ConfirmarPagamentoPedidoUseCase.cs::ConfirmarNoLockAsync"] = 126,
        ["EasyStock.Application/UseCases/Pedidos/Cobranca/GerarCobrancaPedidoUseCase.cs::CobrarAsync"] = 109,
        ["EasyStock.Application/UseCases/PreviewSugestaoCompra/PreviewSugestaoCompraUseCase.cs::ExecuteAsync"] = 108,
        ["EasyStock.Application/UseCases/RegistrarEntradaEstoque/RegistrarEntradaEstoqueUseCase.cs::ExecuteAsync"] = 114,
        ["EasyStock.Application/UseCases/RegistrarMovimentoCaixa/RegistrarMovimentoCaixaUseCase.cs::ExecuteAsync"] = 102,
        ["EasyStock.Application/UseCases/RegistrarPagamentoPedido/RegistrarPagamentoPedidoUseCase.cs::ExecuteAsync"] = 174,
        ["EasyStock.Application/UseCases/RegistrarSaidaEstoque/RegistrarSaidaEstoqueUseCase.cs::ExecuteAsync"] = 249,
        ["EasyStock.Application/UseCases/Storefront/Aprovacao/RecusarPedidoStorefrontUseCase.cs::ExecuteAsync"] = 156,
        ["EasyStock.Application/UseCases/Storefront/Auth/ValidarOtpUseCase.cs::ExecuteAsync"] = 144,
        ["EasyStock.Application/UseCases/Storefront/Checkout/IniciarCheckoutGuestUseCase.cs::ExecuteAsync"] = 101,
        ["EasyStock.Application/UseCases/Storefront/Checkout/IniciarCheckoutUseCase.cs::ExecuteAsync"] = 108,
    };

    /// <summary>Pelo recuo: o corpo vai da chave na coluna da assinatura até a próxima chave de fechamento nela.</summary>
    private static readonly Regex Metodo = new(
        """
        ^(?<recuo>\ +)(?![^\n]*\b(?:class|record|struct|interface)\b)
        (?:(?:public|private|protected|internal|static|async|override|virtual|sealed)\s+)+
        [^;{}=\n]*?(?<nome>\w+)(?:<[^<>()\n]*>)?\([^{};]*?
        \n\k<recuo>(?<corpo>\{.*?\n\k<recuo>\})
        """,
        RegexOptions.Multiline | RegexOptions.Singleline | RegexOptions.IgnorePatternWhitespace | RegexOptions.Compiled);

    [Fact]
    public void Metodo_novo_da_Application_nao_passa_de_100_linhas()
    {
        var root = RepoPaths.FindRepoRoot();
        var longos = Directory.GetFiles(Path.Combine(root, "EasyStock.Application"), "*.cs", SearchOption.AllDirectories)
            .Select(f => (Caminho: f, Arquivo: Path.GetRelativePath(root, f).Replace('\\', '/')))
            .Where(f => !f.Arquivo.Split('/').Any(p => p is "obj" or "bin" or ".nuget"))
            .SelectMany(f => Metodo.Matches(File.ReadAllText(f.Caminho).ReplaceLineEndings("\n"))
                .Select(m => (Nome: $"{f.Arquivo}::{m.Groups["nome"].Value}", Linhas: m.Groups["corpo"].Value.Count(c => c == '\n') + 1)))
            .Where(m => m.Linhas > Teto)
            .GroupBy(m => m.Nome, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Sum(m => m.Linhas), StringComparer.Ordinal);

        var divergencias = longos.Keys.Union(Divida.Keys, StringComparer.Ordinal)
            .Where(metodo => longos.GetValueOrDefault(metodo) != Divida.GetValueOrDefault(metodo))
            .Order(StringComparer.Ordinal)
            .Select(metodo => $"[\"{metodo}\"] = {longos.GetValueOrDefault(metodo)}, // lista: {Divida.GetValueOrDefault(metodo)}");

        string.Join("\n", divergencias).Should().BeEmpty(
            "método da Application tem no máximo {0} linhas e quem já passava não cresce: divida o método. "
            + "Se ele encolheu, anote o tamanho novo; zero sai da lista", Teto);
    }
}
