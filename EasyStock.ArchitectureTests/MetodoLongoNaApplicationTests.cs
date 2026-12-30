using System.Text.RegularExpressions;
using FluentAssertions;

namespace EasyStock.ArchitectureTests;

/// <summary>
/// #4143: nenhum método novo da Application passa de 100 linhas (da chave de abertura à de fechamento).
/// A lista guarda os que já passavam e só diminui: entrada que não passa mais também reprova.
/// </summary>
[Trait("Category", "Architecture")]
public class MetodoLongoNaApplicationTests
{
    private const int Teto = 100;

    private static readonly HashSet<string> Divida = new(StringComparer.Ordinal)
    {
        "EasyStock.Application/DependencyInjection/ServiceCollectionExtensions.Core.cs::AddEasyStockCoreUseCases",
        "EasyStock.Application/Services/Notifications/NotificadorService.cs::ProcessarEventoInternoAsync",
        "EasyStock.Application/Services/PedidoEstoqueIntegrationService.cs::DescontarAsync",
        "EasyStock.Application/Services/Storefront/CheckoutCoreService.cs::CriarPedidoComReservaAsync",
        "EasyStock.Application/UseCases/Admin/CriarTenantPorAdmin/CriarTenantPorAdminUseCase.cs::ExecuteAsync",
        "EasyStock.Application/UseCases/Admin/Storefront/Cardapio/AdicionarCardapioItemAdmin/AdicionarCardapioItemAdminUseCase.cs::PrepararAsync",
        "EasyStock.Application/UseCases/Atendimento/Comanda/ComandaClienteUseCase.cs::EnviarAsync",
        "EasyStock.Application/UseCases/Atendimento/Comanda/ComandaClienteUseCase.cs::EstadoAsync",
        "EasyStock.Application/UseCases/Atendimento/Comanda/ConfirmarAlteracaoComandaUseCase.cs::ExecuteAsync",
        "EasyStock.Application/UseCases/Atendimento/Inbox/EnviarModeloConversaUseCase.cs::ExecuteAsync",
        "EasyStock.Application/UseCases/Atendimento/Lembretes/AvaliarLembretesUseCase.cs::ExecuteAsync",
        "EasyStock.Application/UseCases/Atendimento/Webhook/ProcessarEventoWhatsAppUseCase.cs::ProcessarEcoAsync",
        "EasyStock.Application/UseCases/AtualizarStatusPedido/AtualizarStatusPedidoUseCase.cs::ExecuteAsync",
        "EasyStock.Application/UseCases/CadastrarProduto/CadastrarProdutoUseCase.cs::ExecuteAsync",
        "EasyStock.Application/UseCases/CriarPedido/CriarPedidoUseCase.cs::ExecuteAsync",
        "EasyStock.Application/UseCases/CriarSugestaoCompra/CriarSugestaoCompraUseCase.cs::ExecuteAsync",
        "EasyStock.Application/UseCases/Etiquetas/Folha/GerarFolhaEtiquetasPdfUseCase.cs::Planejar",
        "EasyStock.Application/UseCases/FinalizarVendaBalcao/FinalizarVendaBalcaoUseCase.cs::ExecutarNaTransacaoAsync",
        "EasyStock.Application/UseCases/Financeiro/Pagamentos/ReconciliarPixParcelaReceberUseCase.cs::ExecuteAsync",
        "EasyStock.Application/UseCases/Financeiro/Pagamentos/RegistrarPagamentoParcelaPagarUseCase.cs::ExecuteAsync",
        "EasyStock.Application/UseCases/GerenciarComposicao/GerenciarComposicaoUseCase.cs::SubstituirAsync",
        "EasyStock.Application/UseCases/GerenciarProduto/Queries/ObterDetalheProdutoUseCase.cs::ExecuteAsync",
        "EasyStock.Application/UseCases/Pedido/ProcessarRecebimentoPedidoFornecedorUseCase.cs::ExecutarDentroDaTransacaoAsync",
        "EasyStock.Application/UseCases/Pedidos/Cobranca/ConfirmarPagamentoPedidoUseCase.cs::ConfirmarNoLockAsync",
        "EasyStock.Application/UseCases/Pedidos/Cobranca/GerarCobrancaPedidoUseCase.cs::CobrarAsync",
        "EasyStock.Application/UseCases/PreviewSugestaoCompra/PreviewSugestaoCompraUseCase.cs::ExecuteAsync",
        "EasyStock.Application/UseCases/RegistrarEntradaEstoque/RegistrarEntradaEstoqueUseCase.cs::ExecuteAsync",
        "EasyStock.Application/UseCases/RegistrarMovimentoCaixa/RegistrarMovimentoCaixaUseCase.cs::ExecuteAsync",
        "EasyStock.Application/UseCases/RegistrarPagamentoPedido/RegistrarPagamentoPedidoUseCase.cs::ExecuteAsync",
        "EasyStock.Application/UseCases/RegistrarSaidaEstoque/RegistrarSaidaEstoqueUseCase.cs::ExecuteAsync",
        "EasyStock.Application/UseCases/Storefront/Aprovacao/RecusarPedidoStorefrontUseCase.cs::ExecuteAsync",
        "EasyStock.Application/UseCases/Storefront/Auth/ValidarOtpUseCase.cs::ExecuteAsync",
        "EasyStock.Application/UseCases/Storefront/Checkout/IniciarCheckoutGuestUseCase.cs::ExecuteAsync",
        "EasyStock.Application/UseCases/Storefront/Checkout/IniciarCheckoutUseCase.cs::ExecuteAsync",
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
                .Where(m => m.Groups["corpo"].Value.Count(c => c == '\n') + 1 > Teto)
                .Select(m => $"{f.Arquivo}::{m.Groups["nome"].Value}"))
            .ToHashSet(StringComparer.Ordinal);

        string.Join("\n", longos.Except(Divida).Order()).Should().BeEmpty("método novo da Application tem no máximo {0} linhas", Teto);
        string.Join("\n", Divida.Except(longos).Order()).Should().BeEmpty("quem encolheu sai da lista");
    }
}
