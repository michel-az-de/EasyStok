using System.Reflection;
using EasyStock.Application.Services.Pedidos;
using FluentAssertions;

namespace EasyStock.ArchitectureTests;

/// <summary>
/// #4142: dependência opcional em construtor da Application vira uma segunda regra, que só o teste executa.
/// <see cref="SaldoFinanceiroPedido"/> nunca é opcional; nas demais, a contagem por classe só diminui.
/// </summary>
[Trait("Category", "Architecture")]
public class DependenciaOpcionalNaApplicationTests
{
    private static readonly IReadOnlyDictionary<string, int> Congeladas = new Dictionary<string, int>
    {
        ["Services.Atendimento.AvisoCobrancaConversa"] = 1,
        ["Services.Atendimento.CanhotoPedidoCliente"] = 4,
        ["Services.Atendimento.CobrancaPixConversa"] = 2,
        ["Services.Atendimento.ConversaChatSiteService"] = 1,
        ["Services.Atendimento.LinkCardapioConversaService"] = 2,
        ["Services.Atendimento.OptOutPorPalavra"] = 1,
        ["Services.Auth.LimitePedidosAcesso"] = 1,
        ["Services.Notifications.ConstrutorMensagemOutbox"] = 1,
        ["Services.Notifications.NotificadorService"] = 2,
        ["Services.Notifications.PollingOutboxSignaler"] = 1,
        ["Services.PedidoEstoqueIntegrationService"] = 3,
        ["Services.Pedidos.CalculadoraInicioPrevistoPedido"] = 1,
        ["Services.Pedidos.EfeitosCancelamentoPedido"] = 2,
        ["Services.Pedidos.NumeradorPedidoDoDia"] = 1,
        ["Services.Pedidos.QuitacaoPedido"] = 4,
        ["Services.Pedidos.SaldoFinanceiroPedido"] = 1,
        ["UseCases.AbrirCaixa.AbrirCaixaUseCase"] = 2,
        ["UseCases.Acervo.AcervoUseCase"] = 2,
        ["UseCases.Admin.CriarTenantPorAdmin.CriarTenantPorAdminUseCase"] = 1,
        ["UseCases.Admin.Storefront.Cardapio.RemoverCardapioItemAdmin.RemoverCardapioItemAdminUseCase"] = 2,
        ["UseCases.Atendimento.AtualizarConfiguracaoAtendimentoUseCase"] = 2,
        ["UseCases.Atendimento.Avisos.EnviarReciboClienteUseCase"] = 3,
        ["UseCases.Atendimento.Comanda.CardapioDoDiaComandaUseCase"] = 1,
        ["UseCases.Atendimento.Comanda.GerarPedidoConversaUseCase"] = 4,
        ["UseCases.Atendimento.Comanda.ItensDoCardapioComandaUseCase"] = 1,
        ["UseCases.Atendimento.Comanda.SecoesDoCardapioComandaUseCase"] = 1,
        ["UseCases.Atendimento.EscalarConversaUseCase"] = 1,
        ["UseCases.Atendimento.Inbox.EnviarMensagemConsoleUseCase"] = 3,
        ["UseCases.Atendimento.Inbox.EnviarModeloConversaUseCase"] = 3,
        ["UseCases.Atendimento.Inbox.GerenciarConversaAtendimentoUseCase"] = 3,
        ["UseCases.Atendimento.Inbox.ListarConversasAtendimentoUseCase"] = 2,
        ["UseCases.Atendimento.Inbox.ReabrirConversaUseCase"] = 1,
        ["UseCases.Atendimento.Producao.PerdasDaProducaoUseCase"] = 3,
        ["UseCases.Atendimento.Programadas.AgendarMensagemProgramadaUseCase"] = 1,
        ["UseCases.Atendimento.Programadas.DispararMensagemProgramadaUseCase"] = 1,
        ["UseCases.Atendimento.Reenvio.ReenviarMensagemUseCase"] = 2,
        ["UseCases.Atendimento.Webhook.ProcessarEventoWhatsAppUseCase"] = 7,
        ["UseCases.Atendimento.Webhook.ProcessarMidiaWhatsAppJobUseCase"] = 1,
        ["UseCases.Atendimento.Webhook.ProcessarWebhookWppConnectUseCase"] = 4,
        ["UseCases.AtualizarStatusPedido.AtualizarStatusPedidoUseCase"] = 2,
        ["UseCases.CadastrarProduto.CadastrarProdutoUseCase"] = 2,
        ["UseCases.CancelarPedido.CancelarPedidoUseCase"] = 3,
        ["UseCases.EstornarSaida.EstornarSaidaUseCase"] = 1,
        ["UseCases.Etiquetas.SalvarFichaTecnicaUseCase"] = 1,
        ["UseCases.FecharCaixa.FecharCaixaUseCase"] = 2,
        ["UseCases.Financeiro.BaixarLancamento.BaixarLancamentoUseCase"] = 1,
        ["UseCases.Financeiro.ContasPagar.AtualizarContaPagarUseCase"] = 1,
        ["UseCases.Financeiro.ContasPagar.CriarContaPagarUseCase"] = 2,
        ["UseCases.Financeiro.ContasReceber.AtualizarContaReceberUseCase"] = 1,
        ["UseCases.Financeiro.ContasReceber.CriarContaReceberUseCase"] = 2,
        ["UseCases.Financeiro.Integracao.GerarContaReceberDePedidoUseCase"] = 2,
        ["UseCases.Financeiro.Pagamentos.EstornarPagamentoParcelaReceberUseCase"] = 2,
        ["UseCases.Financeiro.Pagamentos.ReconciliarPixParcelaReceberUseCase"] = 3,
        ["UseCases.Financeiro.Pagamentos.RegistrarPagamentoParcelaReceberUseCase"] = 2,
        ["UseCases.GerenciarProduto.Comandos.AtualizarLimiaresProdutoUseCase"] = 1,
        ["UseCases.GerenciarProduto.Comandos.AtualizarProdutoUseCase"] = 3,
        ["UseCases.GerenciarProduto.Comandos.RemoverProdutoUseCase"] = 3,
        ["UseCases.GerenciarProduto.Comandos.ReordenarFotosProdutoUseCase"] = 1,
        ["UseCases.GerenciarProduto.Comandos.RestaurarProdutoUseCase"] = 2,
        ["UseCases.GerenciarProduto.Queries.ObterDetalheProdutoUseCase"] = 2,
        ["UseCases.GerenciarUploads.GerenciarUploadsUseCase"] = 2,
        ["UseCases.Inventario.Desacertos.AjustarSaldoRapidoUseCase"] = 3,
        ["UseCases.ListarFechamentosCaixa.ListarFechamentosCaixaUseCase"] = 1,
        ["UseCases.Logout.LogoutUseCase"] = 1,
        ["UseCases.Pedido.ProcessarRecebimentoPedidoFornecedorUseCase"] = 2,
        ["UseCases.Pedidos.Cobranca.ConfirmarPagamentoPedidoUseCase"] = 1,
        ["UseCases.Pedidos.Cobranca.EstornosOnlineService"] = 3,
        ["UseCases.Pedidos.Cobranca.GerarCobrancaPedidoUseCase"] = 2,
        ["UseCases.Pedidos.Cobranca.RegistrarEstornoManualUseCase"] = 2,
        ["UseCases.Pedidos.Cobranca.TrocarFormaPagamentoPedidoUseCase"] = 3,
        ["UseCases.Producao.RegistrarProducaoUseCase"] = 3,
        ["UseCases.RefreshToken.RefreshTokenUseCase"] = 2,
        ["UseCases.RegistrarEntradaEstoque.RegistrarEntradaEstoqueUseCase"] = 5,
        ["UseCases.RegistrarMovimentoCaixa.RegistrarMovimentoCaixaUseCase"] = 1,
        ["UseCases.RegistrarPagamentoPedido.RegistrarPagamentoPedidoUseCase"] = 4,
        ["UseCases.RegistrarSaidaEstoque.RegistrarSaidaEstoqueUseCase"] = 5,
        ["UseCases.RemoverItemPedido.RemoverItemPedidoUseCase"] = 2,
        ["UseCases.Reports.CancelReportRunUseCase"] = 1,
        ["UseCases.Reports.EnqueueReportRunUseCase"] = 1,
        ["UseCases.Reports.GetReportRunUseCase"] = 1,
        ["UseCases.Reports.ListMyReportRunsUseCase"] = 1,
        ["UseCases.Storefront.Aprovacao.RecusarPedidoStorefrontUseCase"] = 2,
        ["UseCases.Storefront.Entrega.CadastroJanelasEntregaUseCase"] = 1,
        ["UseCases.Storefront.Entrega.TestarFreteRaioUseCase"] = 1,
        ["UseCases.Storefront.Frete.CalcularFreteUseCase"] = 1,
        ["UseCases.Storefront.Pedidos.ListarPedidosClienteUseCase"] = 1,
        ["UseCases.Storefront.Pedidos.ObterPedidoClienteUseCase"] = 3,
        ["UseCases.Storefront.Pedidos.ObterPedidoGuestUseCase"] = 3,
    };

    private static readonly (Type Classe, ParameterInfo Parametro)[] Parametros =
        [.. typeof(SaldoFinanceiroPedido).Assembly.GetTypes()
            .Where(t => t.IsClass && !EhRecord(t) && !typeof(Exception).IsAssignableFrom(t))
            .SelectMany(t => t.GetConstructors().SelectMany(c => c.GetParameters()).Select(p => (t, p)))];

    [Fact]
    public void Saldo_financeiro_do_pedido_nunca_e_dependencia_opcional()
    {
        const BindingFlags todos = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance
            | BindingFlags.Static | BindingFlags.DeclaredOnly;

        var infratoras = typeof(SaldoFinanceiroPedido).Assembly.GetTypes()
            .SelectMany(t => t.GetConstructors(todos).Concat<MethodBase>(t.GetMethods(todos)))
            .Where(m => m.GetParameters().Any(p => p.ParameterType == typeof(SaldoFinanceiroPedido) && EhOpcional(p)))
            .Select(m => $"{m.DeclaringType!.Name}{(m.IsConstructor ? "" : "." + m.Name)}")
            .Order(StringComparer.Ordinal);

        string.Join(", ", infratoras).Should().BeEmpty("sem o serviço o saldo ignora estorno, cupom e baixa da conta (#4142)");
    }

    [Fact]
    public void Dependencias_opcionais_por_classe_so_diminuem()
    {
        var atuais = Parametros
            .Where(x => EhDependencia(x.Parametro.ParameterType) && EhOpcional(x.Parametro))
            .GroupBy(x => x.Classe.FullName!.Replace("EasyStock.Application.", ""))
            .ToDictionary(g => g.Key, g => g.Count());

        var divergencias = atuais.Keys.Union(Congeladas.Keys)
            .Where(classe => atuais.GetValueOrDefault(classe) != Congeladas.GetValueOrDefault(classe))
            .Order(StringComparer.Ordinal)
            .Select(classe => $"[\"{classe}\"] = {atuais.GetValueOrDefault(classe)}, // lista: {Congeladas.GetValueOrDefault(classe)}");

        string.Join(Environment.NewLine, divergencias).Should().BeEmpty(
            "dependência nova é obrigatória (#4142); se a contagem caiu, atualize a lista com o número novo");
    }

    private static bool EhOpcional(ParameterInfo parametro) =>
        parametro.HasDefaultValue || new NullabilityInfoContext().Create(parametro).WriteState == NullabilityState.Nullable;

    private static bool EhDependencia(Type tipo) =>
        (tipo.IsInterface || tipo.IsClass)
        && tipo != typeof(string)
        && !typeof(System.Collections.IEnumerable).IsAssignableFrom(tipo)
        && !typeof(Exception).IsAssignableFrom(tipo)
        && !EhRecord(tipo);

    private static bool EhRecord(Type tipo) => tipo.GetMethod("<Clone>$") is not null;
}
