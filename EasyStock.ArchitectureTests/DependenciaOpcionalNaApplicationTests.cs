using System.Globalization;
using System.Reflection;
using System.Text;
using EasyStock.Application.Services.Pedidos;
using EasyStock.Domain.Entities;
using FluentAssertions;

namespace EasyStock.ArchitectureTests;

/// <summary>
/// #4142: dependência opcional em construtor da Application vira uma segunda regra, que só o teste executa.
/// <see cref="SaldoFinanceiroPedido"/> nunca é opcional; nas demais, a lista por classe só diminui.
/// </summary>
[Trait("Category", "Architecture")]
public class DependenciaOpcionalNaApplicationTests
{
    private static readonly IReadOnlyDictionary<string, string> Congeladas = new Dictionary<string, string>
    {
        ["Services.Atendimento.AvisoCobrancaConversa"] = "IOperacaoEventPublisher",
        ["Services.Atendimento.CanhotoPedidoCliente"] = "IFileStorage, IOperacaoEventPublisher, IRenderizadorResumoPedido, PublicadorDocumentoPedido",
        ["Services.Atendimento.CobrancaPixConversa"] = "IOperacaoEventPublisher, PublicadorImpressoPedido",
        ["Services.Atendimento.ConversaChatSiteService"] = "IPedidoRepository",
        ["Services.Atendimento.LinkCardapioConversaService"] = "IConversaRepository, IUnitOfWork",
        ["Services.Atendimento.OptOutPorPalavra"] = "IOperacaoEventPublisher",
        ["Services.Auth.LimitePedidosAcesso"] = "TimeProvider",
        ["Services.Notifications.ConstrutorMensagemOutbox"] = "IAnexadorMensagem",
        ["Services.Notifications.NotificadorService"] = "IAnexadorMensagem, IResolvedorAudiencia",
        ["Services.Notifications.PoliticaValidadeNotificacao"] = "IOptions<QuarentenaNotificacaoOptions>",
        ["Services.Notifications.PollingOutboxSignaler"] = "TimeProvider",
        ["Services.PedidoEstoqueIntegrationService"] = "ICardapioItemRepository, IConfiguracaoLojaRepository, IStorefrontRepository",
        ["Services.Pedidos.CalculadoraInicioPrevistoPedido"] = "NumeradorPedidoDoDia",
        ["Services.Pedidos.EfeitosCancelamentoPedido"] = "ICreditoClienteComandaRepository, IViagemRepository",
        ["Services.Pedidos.NumeradorPedidoDoDia"] = "ILogger<NumeradorPedidoDoDia>",
        ["Services.Pedidos.QuitacaoPedido"] = "ExpiracaoPreferenciaMercadoPago, IContaReceberRepository, INotificadorService, RemocaoCobrancaPix",
        ["Services.Pedidos.SaldoFinanceiroPedido"] = "ISaldosFinanceirosEmLote",
        ["UseCases.AbrirCaixa.AbrirCaixaUseCase"] = "ILojaRepository, ObterCaixaDiaUseCase",
        ["UseCases.Acervo.AcervoUseCase"] = "ICardapioPublicoCache, IStorefrontRepository",
        ["UseCases.Admin.CriarTenantPorAdmin.CriarTenantPorAdminUseCase"] = "IEmailService",
        ["UseCases.Admin.Storefront.Cardapio.RemoverCardapioItemAdmin.RemoverCardapioItemAdminUseCase"] = "ICardapioPublicoCache, IStorefrontRepository",
        ["UseCases.Atendimento.AtualizarConfiguracaoAtendimentoUseCase"] = "ICacheService, ILogger<AtualizarConfiguracaoAtendimentoUseCase>",
        ["UseCases.Atendimento.Avisos.EnviarReciboClienteUseCase"] = "IOperacaoEventPublisher, IRemetenteWhatsApp, PublicadorDocumentoPedido",
        ["UseCases.Atendimento.Comanda.CardapioDoDiaComandaUseCase"] = "ICardapioPublicoCache",
        ["UseCases.Atendimento.Comanda.GerarPedidoConversaUseCase"] = "ILogger<GerarPedidoConversaUseCase>, INotificadorService, IOptions<PrazosOptions>, IUnitOfWork",
        ["UseCases.Atendimento.Comanda.ItensDoCardapioComandaUseCase"] = "ICardapioPublicoCache",
        ["UseCases.Atendimento.Comanda.SecoesDoCardapioComandaUseCase"] = "ICardapioPublicoCache",
        ["UseCases.Atendimento.EscalarConversaUseCase"] = "IContatoDaEquipeAvisada",
        ["UseCases.Atendimento.Inbox.EnviarMensagemConsoleUseCase"] = "IAtendenteRepository, ILogger<EnviarMensagemConsoleUseCase>, IOperacaoEventPublisher",
        ["UseCases.Atendimento.Inbox.EnviarModeloConversaUseCase"] = "IAtendenteRepository, ILogger<EnviarModeloConversaUseCase>, IOperacaoEventPublisher",
        ["UseCases.Atendimento.Inbox.GerenciarConversaAtendimentoUseCase"] = "IAtendenteRepository, ILogger<GerenciarConversaAtendimentoUseCase>, ResolvedorCanal",
        ["UseCases.Atendimento.Inbox.ListarConversasAtendimentoUseCase"] = "ICacheService, ILogger<ListarConversasAtendimentoUseCase>",
        ["UseCases.Atendimento.Inbox.ReabrirConversaUseCase"] = "IPedidoRepository",
        ["UseCases.Atendimento.Producao.PerdasDaProducaoUseCase"] = "ICardapioItemRepository, IProdutoComposicaoRepository, IProdutoRepository",
        ["UseCases.Atendimento.Programadas.AgendarMensagemProgramadaUseCase"] = "ICatalogoModelosAtendimento",
        ["UseCases.Atendimento.Programadas.DispararMensagemProgramadaUseCase"] = "ICatalogoModelosAtendimento",
        ["UseCases.Atendimento.Reenvio.ReenviarMensagemUseCase"] = "ILogger<ReenviarMensagemUseCase>, IOperacaoEventPublisher",
        ["UseCases.Atendimento.Webhook.ProcessarEventoWhatsAppUseCase"] = "IContatoDaEquipeAvisada, INotificadorService, IOperationalMetrics, IPedidoRepository, IPublicadorEventoIntegracao, LembreteDeLojaFechada, PerfilClienteWhatsApp",
        ["UseCases.Atendimento.Webhook.ProcessarMidiaWhatsAppJobUseCase"] = "TranscricaoAudioWhatsApp",
        ["UseCases.Atendimento.Webhook.ProcessarWebhookWppConnectUseCase"] = "ILogger<ProcessarWebhookWppConnectUseCase>, IMenusNumeradosWppConnect, IOperationalMetrics, IWebhookRecebidoRepository",
        ["UseCases.AtualizarStatusPedido.AtualizarStatusPedidoUseCase"] = "ICobrancaPedidoRepository, Lazy<TrocarFormaPagamentoPedidoUseCase>",
        ["UseCases.CadastrarProduto.CadastrarProdutoUseCase"] = "IAssinaturaEmpresaRepository, IProdutoAlteracaoRepository",
        ["UseCases.CancelarPedido.CancelarPedidoUseCase"] = "CancelarCorridaDoPedidoUseCase, ExpiracaoPreferenciaMercadoPago, Lazy<RemocaoCobrancaPix>",
        ["UseCases.EstornarSaida.EstornarSaidaUseCase"] = "ICurrentUserAccessor",
        ["UseCases.Etiquetas.SalvarFichaTecnicaUseCase"] = "ICacheService",
        ["UseCases.FecharCaixa.FecharCaixaUseCase"] = "INotificacaoRepository, ObterCaixaDiaUseCase",
        ["UseCases.Financeiro.BaixarLancamento.BaixarLancamentoUseCase"] = "IPublicadorEventos",
        ["UseCases.Financeiro.ContasPagar.AtualizarContaPagarUseCase"] = "IFornecedorRepository",
        ["UseCases.Financeiro.ContasPagar.CriarContaPagarUseCase"] = "IFornecedorRepository, ILojaRepository",
        ["UseCases.Financeiro.ContasReceber.AtualizarContaReceberUseCase"] = "IClienteRepository",
        ["UseCases.Financeiro.ContasReceber.CriarContaReceberUseCase"] = "IClienteRepository, ILojaRepository",
        ["UseCases.Financeiro.Integracao.GerarContaReceberDePedidoUseCase"] = "IUnitOfWork, Lazy<RemocaoCobrancaPix>",
        ["UseCases.Financeiro.Pagamentos.EstornarPagamentoParcelaReceberUseCase"] = "IPedidoRepository, RemocaoCobrancaPix",
        ["UseCases.Financeiro.Pagamentos.ReconciliarPixParcelaReceberUseCase"] = "IPedidoRepository, ITenantContextAccessor, Lazy<QuitacaoPedido>",
        ["UseCases.Financeiro.Pagamentos.RegistrarPagamentoParcelaReceberUseCase"] = "IPedidoRepository, Lazy<QuitacaoPedido>",
        ["UseCases.GerenciarProduto.Comandos.AtualizarLimiaresProdutoUseCase"] = "ICacheService",
        ["UseCases.GerenciarProduto.Comandos.AtualizarProdutoUseCase"] = "ICacheService, IPedidoRepository, IProdutoAlteracaoRepository",
        ["UseCases.GerenciarProduto.Comandos.RemoverProdutoUseCase"] = "ICacheService, IPedidoRepository, IProdutoAlteracaoRepository",
        ["UseCases.GerenciarProduto.Comandos.ReordenarFotosProdutoUseCase"] = "ICacheService",
        ["UseCases.GerenciarProduto.Comandos.RestaurarProdutoUseCase"] = "ICacheService, IProdutoAlteracaoRepository",
        ["UseCases.GerenciarProduto.Queries.ObterDetalheProdutoUseCase"] = "ICacheService, IUsuarioRepository",
        ["UseCases.GerenciarUploads.GerenciarUploadsUseCase"] = "ICacheService, ICardapioPublicoCache",
        ["UseCases.Inventario.Desacertos.AjustarSaldoRapidoUseCase"] = "ICardapioItemRepository, IProdutoComposicaoRepository, IProdutoRepository",
        ["UseCases.ListarFechamentosCaixa.ListarFechamentosCaixaUseCase"] = "ObterCaixaDiaUseCase",
        ["UseCases.Logout.LogoutUseCase"] = "IRowLevelSecurityBypass",
        ["UseCases.Pedido.ProcessarRecebimentoPedidoFornecedorUseCase"] = "GerarContaPagarDePedidoFornecedorUseCase, IPublicadorEventos",
        ["UseCases.Pedidos.Cobranca.ConfirmarPagamentoPedidoUseCase"] = "INotificadorService",
        ["UseCases.Pedidos.Cobranca.EstornosOnlineService"] = "IContaReceberRepository, IOperacaoEventPublisher, RemocaoCobrancaPix",
        ["UseCases.Pedidos.Cobranca.GerarCobrancaPedidoUseCase"] = "IConversaRepository, ILojaRepository",
        ["UseCases.Pedidos.Cobranca.RegistrarEstornoManualUseCase"] = "IContaReceberRepository, RemocaoCobrancaPix",
        ["UseCases.Pedidos.Cobranca.TrocarFormaPagamentoPedidoUseCase"] = "CobrancaPixConversa, ILojaRepository, ITenantFeatureFlagRepository",
        ["UseCases.Producao.RegistrarProducaoUseCase"] = "BaixaDeInsumosDaProducao, ILojaRepository, IProdutoComposicaoRepository",
        ["UseCases.RefreshToken.RefreshTokenUseCase"] = "IProtetorRefreshNativo, IRowLevelSecurityBypass",
        ["UseCases.RegistrarEntradaEstoque.RegistrarEntradaEstoqueUseCase"] = "IConfiguracaoLojaRepository, ICurrentUserAccessor, ILojaRepository, ILoteRepository, IPublicadorEventos",
        ["UseCases.RegistrarMovimentoCaixa.RegistrarMovimentoCaixaUseCase"] = "ILojaRepository",
        ["UseCases.RegistrarPagamentoPedido.RegistrarPagamentoPedidoUseCase"] = "ICadastrosFinanceirosRepository, ICaixaRepository, IContaReceberRepository, ListarFechamentosCaixaUseCase",
        ["UseCases.RegistrarSaidaEstoque.RegistrarSaidaEstoqueUseCase"] = "IConfiguracaoLojaRepository, ICurrentUserAccessor, ILojaRepository, IPublicadorEventos, IUsuarioEmpresaRepository",
        ["UseCases.RemoverItemPedido.RemoverItemPedidoUseCase"] = "ExpiracaoPreferenciaMercadoPago, ICobrancaPedidoRepository",
        ["UseCases.Reports.CancelReportRunUseCase"] = "IRowLevelSecurityBypass",
        ["UseCases.Reports.EnqueueReportRunUseCase"] = "IRowLevelSecurityBypass",
        ["UseCases.Reports.GetReportRunUseCase"] = "IRowLevelSecurityBypass",
        ["UseCases.Reports.ListMyReportRunsUseCase"] = "IRowLevelSecurityBypass",
        ["UseCases.Storefront.Aprovacao.RecusarPedidoStorefrontUseCase"] = "INotificadorService, Lazy<RemocaoCobrancaPix>",
        ["UseCases.Storefront.Entrega.CadastroJanelasEntregaUseCase"] = "TimeProvider",
        ["UseCases.Storefront.Entrega.TestarFreteRaioUseCase"] = "ICotacaoFreteExterna",
        ["UseCases.Storefront.Frete.CalcularFreteUseCase"] = "ICotacaoFreteExterna",
        ["UseCases.Storefront.Pedidos.ListarPedidosClienteUseCase"] = "IContaReceberRepository",
        ["UseCases.Storefront.Pedidos.ObterPedidoClienteUseCase"] = "ICobrancaPedidoRepository, IContaReceberRepository, TimeProvider",
        ["UseCases.Storefront.Pedidos.ObterPedidoGuestUseCase"] = "ICobrancaPedidoRepository, IContaReceberRepository, TimeProvider",
    };

    private static readonly Type[] Dado = [typeof(string), typeof(Stream), typeof(CultureInfo), typeof(Encoding)];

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
        var atuais = typeof(SaldoFinanceiroPedido).Assembly.GetTypes()
            .Where(t => t.IsClass && !typeof(Exception).IsAssignableFrom(t))
            .Select(t => (Classe: t.FullName!.Replace("EasyStock.Application.", ""), Opcionais: string.Join(", ", Opcionais(t))))
            .Where(x => x.Opcionais.Length > 0)
            .ToDictionary(x => x.Classe, x => x.Opcionais);

        var divergencias = atuais.Keys.Union(Congeladas.Keys)
            .Where(classe => atuais.GetValueOrDefault(classe) != Congeladas.GetValueOrDefault(classe))
            .Order(StringComparer.Ordinal)
            .Select(classe => $"[\"{classe}\"] = \"{atuais.GetValueOrDefault(classe)}\", // lista: \"{Congeladas.GetValueOrDefault(classe)}\"");

        string.Join(Environment.NewLine, divergencias).Should().BeEmpty(
            "dependência nova é obrigatória (#4142); se uma deixou de ser opcional, tire o nome dela da lista");
    }

    /// <summary>#4146: também é opcional a dependência que só um dos construtores recebe.</summary>
    private static IEnumerable<string> Opcionais(Type classe)
    {
        var construtores = classe.GetConstructors();
        return construtores.SelectMany(c => c.GetParameters())
            .Where(p => EhDependencia(p.ParameterType)
                && (EhOpcional(p) || construtores.Any(c => c.GetParameters().All(outro => outro.ParameterType != p.ParameterType))))
            .Select(p => Nome(p.ParameterType))
            .Order(StringComparer.Ordinal);
    }

    private static string Nome(Type tipo) => tipo.IsGenericType
        ? $"{tipo.Name[..tipo.Name.IndexOf('`')]}<{string.Join(", ", tipo.GetGenericArguments().Select(Nome))}>"
        : tipo.Name;

    private static bool EhOpcional(ParameterInfo parametro) =>
        parametro.HasDefaultValue || new NullabilityInfoContext().Create(parametro).WriteState == NullabilityState.Nullable;

    /// <summary>Classe do Domain que não é serviço, texto, arquivo, lista, exceção e outro record são dado.</summary>
    private static bool EhDependencia(Type tipo) =>
        (tipo.IsInterface || tipo.IsClass)
        && !tipo.IsGenericParameter
        && !(tipo.IsClass && tipo.Assembly == typeof(Pedido).Assembly && tipo.Namespace != "EasyStock.Domain.Services")
        && !Dado.Contains(tipo)
        && !typeof(System.Collections.IEnumerable).IsAssignableFrom(tipo)
        && !typeof(Exception).IsAssignableFrom(tipo)
        && !EhRecord(tipo);

    private static bool EhRecord(Type tipo) => tipo.GetMethod("<Clone>$") is not null;
}
