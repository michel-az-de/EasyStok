using Microsoft.Extensions.DependencyInjection.Extensions;
using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Ai;
using EasyStock.Application.Ports.Output.Events;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.UseCases.Common;
using EasyStock.Application.UseCases.Storefront.Avaliacao;
using EasyStock.Infra.Postgre.Concurrency;
using EasyStock.Infra.Postgre.Configuration;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Infra.Postgre.Data.Interceptors;
using EasyStock.Infra.Postgre.Repositories;
using EasyStock.Infra.Postgre.Events;
using EasyStock.Infra.Postgre.Hosting;
using EasyStock.Infra.Postgre.Services;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace EasyStock.Infra.Postgre.DependencyInjection
{
    public static class ServiceCollectionExtensions
    {
        public static IServiceCollection AddEasyStockPostgreInfrastructure(
            this IServiceCollection services,
            string connectionString,
            IConfiguration configuration)
        {
            services.Configure<CacheOptions>(configuration.GetSection("Cache"));
            // API e Worker compartilham a barreira contra avisos externos da empresa de demonstração.
            services.TryAddSingleton(new EasyStock.Application.UseCases.Atendimento.Entregas.ConfiguracaoLogistica(
                Guid.TryParse(configuration["Logistica:EmpresaDemonstracaoId"], out var empresaDemo) ? empresaDemo : Guid.Empty,
                new EasyStock.Application.Ports.Output.Integrations.FreteEndereco("Cozinha de demonstração",
                    "Origem sintética de teste, São Paulo", "+5500000000000", -23.55, -46.63)));

            // Garante limites de pool sãos quando a connection string vem sem
            // controle (ex: Cloud SQL f1-micro aceita ~25 conexões totais; com
            // múltiplas réplicas, pool default 100 estoura imediatamente).
            connectionString = EnsurePoolLimits(connectionString, configuration);

            services.AddSingleton<AuditTimestampsInterceptor>();
            services.AddSingleton<SetTenantOnConnectionInterceptor>();
            services.AddScoped<EntityChangeInterceptor>();
            // BUG-009 (#517): invalida o cache de saldo (produto-detalhe) em QUALQUER
            // mutacao de ItemEstoque via SaveChanges. Chokepoint — pega os 8 mutadores
            // de saldo e futuros, sem cada call site lembrar de invalidar.
            services.AddSingleton<IProdutoCacheInvalidator, ProdutoCacheInvalidator>();
            services.AddSingleton<EstoqueSaldoCacheInvalidationInterceptor>();
            services.AddDbContext<EasyStockDbContext>((sp, options) =>
                options.UseNpgsql(connectionString, npgsql =>
                {
                    npgsql.MigrationsAssembly("EasyStock.Infra.Postgre");
                    npgsql.UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery);
                    npgsql.CommandTimeout(30);
                    npgsql.EnableRetryOnFailure(
                        maxRetryCount: 3,
                        maxRetryDelay: TimeSpan.FromSeconds(5),
                        errorCodesToAdd: null);
                })
                // #3623: o filtro de tenant fica so no pai (ex.: NfeDocumento); o filho (NfeItem, NfeEvento)
                // nao tem EmpresaId e e sempre lido pelo pai do mesmo tenant. O aviso do EF so repetia a cada start.
                .ConfigureWarnings(w => w.Ignore(CoreEventId.PossibleIncorrectRequiredNavigationWithQueryFilterInteractionWarning))
                .AddInterceptors(
                    sp.GetRequiredService<AuditTimestampsInterceptor>(),
                    sp.GetRequiredService<SetTenantOnConnectionInterceptor>(),
                    sp.GetRequiredService<EntityChangeInterceptor>(),
                    // BUG-009 (#517): por ULTIMO — captura o estado final da entidade.
                    sp.GetRequiredService<EstoqueSaldoCacheInvalidationInterceptor>()));

            services.AddScoped<IUnitOfWork>(sp => sp.GetRequiredService<EasyStockDbContext>());
            services.TryAddSingleton<IRegistroChamadaIa, RegistroChamadaIaRepository>(); // #3063
            services.TryAddSingleton<IRotasIa, RotasIaRepository>(); // #3064
            services.TryAddScoped<ITenantAtual, EasyStock.Infra.Postgre.TenantContextAccessor>(); // #3064
            services.AddScoped<IAcervoRepository, Repositories.AcervoRepository>();
            services.AddScoped<ICategoriaRepository, CategoriaRepository>();
            services.AddScoped<IEmpresaRepository, EmpresaRepository>();
            services.AddScoped<EasyStock.Application.Ports.Output.ITenantContextAccessor, EasyStock.Infra.Postgre.TenantContextAccessor>();
            services.AddScoped<IProdutoRepository, ProdutoRepository>();
            services.AddScoped<IProdutosDesempenhoQuery, ProdutosDesempenhoQuery>(); // #3299: desempenho da tela Produtos
            services.AddScoped<IProdutoVariacaoRepository, ProdutoVariacaoRepository>();
            services.AddScoped<IProdutoCaracteristicaRepository, ProdutoCaracteristicaRepository>();
            services.AddScoped<IProdutoEmbalagemRepository, ProdutoEmbalagemRepository>();
            services.AddScoped<ICadastrosFinanceirosRepository, CadastrosFinanceirosRepository>();
            services.AddScoped<IItemEstoqueRepository, ItemEstoqueRepository>();
            services.AddScoped<IContagemRepository, ContagemRepository>();
            services.AddScoped<IItemVendaRepository, ItemVendaRepository>();
            services.AddScoped<IMovimentacaoEstoqueRepository, MovimentacaoEstoqueRepository>();
            services.AddScoped<IVendaRepository, VendaRepository>();
            services.AddScoped<INotificacaoRepository, NotificacaoRepository>();
            services.AddScoped<ILojaRepository, LojaRepository>();
            services.AddScoped<IConfiguracaoLojaRepository, ConfiguracaoLojaRepository>();
            services.AddScoped<IRegraImpressaoLojaRepository, RegraImpressaoLojaRepository>();
            services.AddScoped<ICopiaImpressorasRepository, CopiaImpressorasRepository>(); // #3638
            services.AddScoped<ILoteNumeroCurtoRepository, LoteNumeroCurtoRepository>();
            services.AddScoped<IConfiguracaoAtendimentoRepository, EasyStock.Infra.Postgre.Repositories.Atendimento.ConfiguracaoAtendimentoRepository>();
            services.AddScoped<EasyStock.Application.Ports.Output.Persistence.Atendimento.IConsentimentoContatoRepository, EasyStock.Infra.Postgre.Repositories.Atendimento.ConsentimentoContatoRepository>();
            services.AddScoped<EasyStock.Application.Ports.Output.Persistence.Atendimento.IRespostaProntaRepository, EasyStock.Infra.Postgre.Repositories.Atendimento.RespostaProntaRepository>();
            services.AddScoped<EasyStock.Application.Ports.Output.Persistence.Atendimento.IModeloMensagemLocalRepository, EasyStock.Infra.Postgre.Repositories.Atendimento.ModeloMensagemLocalRepository>();
            services.AddScoped<EasyStock.Application.Ports.Output.Persistence.Atendimento.ICadernoRepository, EasyStock.Infra.Postgre.Repositories.Atendimento.CadernoRepository>();
            services.AddScoped<EasyStock.Application.Ports.Output.Persistence.Atendimento.ITurnoAgenteRepository, EasyStock.Infra.Postgre.Repositories.Atendimento.TurnoAgenteRepository>(); // S67
            services.AddScoped<EasyStock.Application.Ports.Output.Persistence.Atendimento.IRegraAutomaticaRepository, EasyStock.Infra.Postgre.Repositories.Atendimento.RegraAutomaticaRepository>();
            services.AddScoped<EasyStock.Application.Ports.Output.Persistence.Atendimento.IMensagemProgramadaRepository, EasyStock.Infra.Postgre.Repositories.Atendimento.MensagemProgramadaRepository>();
            services.AddScoped<EasyStock.Application.Ports.Output.Persistence.Campanhas.IInteresseItemRepository, EasyStock.Infra.Postgre.Repositories.Campanhas.InteresseItemRepository>(); // S31
            services.AddScoped<EasyStock.Application.Ports.Output.Persistence.Atendimento.ILembreteRepository, EasyStock.Infra.Postgre.Repositories.Atendimento.LembreteRepository>();
            // S44: entregadores, viagens e chamado.
            services.AddScoped<EasyStock.Application.Ports.Output.Persistence.Atendimento.IEntregadorRepository, EasyStock.Infra.Postgre.Repositories.Atendimento.EntregadorRepository>();
            services.AddScoped<EasyStock.Application.Ports.Output.Persistence.Atendimento.IViagemRepository, EasyStock.Infra.Postgre.Repositories.Atendimento.ViagemRepository>();
            services.AddScoped<EasyStock.Application.Ports.Output.Persistence.Atendimento.IChamadoEntregadorRepository, EasyStock.Infra.Postgre.Repositories.Atendimento.ChamadoEntregadorRepository>();
            services.AddScoped<EasyStock.Application.Ports.Output.Persistence.Atendimento.ICorridaExternaRepository, EasyStock.Infra.Postgre.Repositories.Atendimento.CorridaExternaRepository>();
            services.AddScoped<EasyStock.Application.Ports.Output.Persistence.Atendimento.ILogisticaRepository, EasyStock.Infra.Postgre.Repositories.Atendimento.LogisticaRepository>();
            services.AddScoped<EasyStock.Application.Ports.Output.Persistence.Atendimento.ICustoDeEntregaQuery, EasyStock.Infra.Postgre.Repositories.Atendimento.CustoDeEntregaQuery>();
            services.AddScoped<EasyStock.Application.Ports.Output.Persistence.Atendimento.IEntregasPorBairroQuery, EasyStock.Infra.Postgre.Repositories.Atendimento.EntregasPorBairroQuery>();
            services.AddScoped<EasyStock.Application.Ports.Output.Persistence.Atendimento.IAgendaPedidosQuery, EasyStock.Infra.Postgre.Repositories.Atendimento.AgendaPedidosQuery>();
            services.AddScoped<EasyStock.Application.Ports.Output.Persistence.Atendimento.ICandidatosLembreteQuery, EasyStock.Infra.Postgre.Repositories.Atendimento.CandidatosLembreteQuery>();
            services.AddScoped<EasyStock.Application.Ports.Output.Persistence.Atendimento.ITurnosPendentesQuery, EasyStock.Infra.Postgre.Repositories.Atendimento.TurnosPendentesQuery>();
            services.AddScoped<EasyStock.Application.Ports.Output.Persistence.Atendimento.IRetomadasPendentesQuery, EasyStock.Infra.Postgre.Repositories.Atendimento.RetomadasPendentesQuery>(); // #3068
            services.AddScoped<EasyStock.Application.Ports.Output.Persistence.Atendimento.IVigiaOperacaoQuery,EasyStock.Infra.Postgre.Repositories.Atendimento.VigiaOperacaoQuery>(); // #2096
            services.AddScoped<EasyStock.Application.Ports.Output.Persistence.Storefront.IExpedienteLojaRepository, EasyStock.Infra.Postgre.Repositories.Storefront.ExpedienteLojaRepository>();
            services.AddScoped<IPreferenciaMenuRepository, PreferenciaMenuRepository>();
            services.AddScoped<IFornecedorRepository, FornecedorRepository>();
            services.AddScoped<IClienteRepository, ClienteRepository>();
            services.AddScoped<IClienteCrmRepository, ClienteCrmRepository>(); // S24
            services.AddScoped<EasyStock.Application.Ports.Output.Persistence.Campanhas.ICampanhaRepository, EasyStock.Infra.Postgre.Repositories.Campanhas.CampanhaRepository>(); // S28
            services.AddScoped<EasyStock.Application.Ports.Output.Persistence.Campanhas.ICampanhaPublicoQueries, EasyStock.Infra.Postgre.Queries.CampanhaPublicoQueries>(); // S29
            services.AddScoped<IHistoricoPedidosClienteQueries, EasyStock.Infra.Postgre.Queries.HistoricoPedidosClienteQueries>(); // S25
            services.AddScoped<IDesacertosEstoqueQueries, EasyStock.Infra.Postgre.Queries.DesacertosEstoqueQueries>(); // S22
            services.AddScoped<IDomicilioQueries, EasyStock.Infra.Postgre.Queries.DomicilioQueries>(); // S25
            services.AddScoped<IPedidoRepository, PedidoRepository>();
            services.AddScoped<IPedidosResumoQuery, PedidosResumoQuery>(); // #3294: indicadores da tela Pedidos
            services.AddScoped<ICaixaRepository, CaixaRepository>();
            services.AddScoped<ILoteRepository, LoteRepository>();
            services.AddScoped<IEtiquetaTemplateRepository, EtiquetaTemplateRepository>();
            services.AddScoped<IListaComprasRepository, ListaComprasRepository>();
            services.AddScoped<IPedidoFornecedorRepository, PedidoFornecedorRepository>();
            services.AddScoped<IPedidoFornecedorItemRepository, PedidoFornecedorItemRepository>();
            services.AddScoped<IUsuarioRepository, UsuarioRepository>();
            services.AddScoped<IPerfilRepository, PerfilRepository>();
            services.AddScoped<IPlanoRepository, PlanoRepository>();
            services.AddScoped<IAssinaturaEmpresaRepository, AssinaturaEmpresaRepository>();
            services.AddScoped<IUsuarioEmpresaRepository, UsuarioEmpresaRepository>();
            services.AddScoped<IUsuarioPerfilRepository, UsuarioPerfilRepository>();
            services.AddScoped<IAuditLogRepository, AuditLogRepository>();
            services.AddScoped<IRefreshTokenRepository, RefreshTokenRepository>();
            services.AddScoped<EasyStock.Application.Ports.Output.Auth.IProtetorRefreshNativo, Services.Auth.ProtetorRefreshNativo>();
            services.AddScoped<IResetTokenRepository, ResetTokenRepository>();
            services.AddScoped<IEmailConfirmationTokenRepository, EmailConfirmationTokenRepository>();
            services.AddScoped<IAnalyticsRepository, AnalyticsRepository>();
            services.AddScoped<IUsoIaRepository, UsoIaRepository>();
            services.AddScoped<IProdutoAlteracaoRepository, ProdutoAlteracaoRepository>();
            services.AddScoped<IProdutoComposicaoRepository, ProdutoComposicaoRepository>();
            services.AddScoped<IProdutoComposicaoAlteracaoRepository, ProdutoComposicaoAlteracaoRepository>();
            services.AddScoped<IMovimentacaoEstoqueAlteracaoRepository, MovimentacaoEstoqueAlteracaoRepository>();
            services.AddScoped<IIdempotencyKeyRepository, IdempotencyKeyRepository>();
            services.AddScoped<IFaturaRepository, FaturaRepository>();
            services.AddScoped<IFaturaNumeradorService, FaturaNumeradorService>();
            services.AddScoped<ILancamentoRepository, LancamentoRepository>();
            services.AddScoped<IWebhookRecebidoRepository, WebhookRecebidoRepository>();

            // S11: cobrança do pedido
            services.AddScoped<EasyStock.Application.Ports.Output.Persistence.Pagamentos.IEstornoOnlineRepository, Repositories.Pagamentos.EstornoOnlineRepository>();
            services.AddScoped<EasyStock.Application.Ports.Output.Persistence.Pagamentos.ICobrancaPedidoRepository,
                Repositories.Pagamentos.CobrancaPedidoRepository>();
            // S20: fila de impressão do canhoto
            services.AddScoped<EasyStock.Application.Ports.Output.Persistence.Operacao.IDeckMensagemRepository,
                Repositories.Operacao.DeckMensagemRepository>();
            services.AddScoped<EasyStock.Application.Ports.Output.Persistence.Operacao.IImpressaoPendenteRepository,
                Repositories.Operacao.ImpressaoPendenteRepository>();
            // S27: ocorrência e reembolso
            services.AddScoped<EasyStock.Application.Ports.Output.Persistence.Atendimento.IOcorrenciaRepository,
                Repositories.Atendimento.OcorrenciaRepository>();

            // Modulo Contas a Pagar / Contas a Receber (CAP/CAR)
            services.AddScoped<IContaPagarRepository, ContaPagarRepository>();
            services.AddScoped<IContaReceberRepository, ContaReceberRepository>();
            services.AddScoped<ICategoriaFinanceiraRepository, CategoriaFinanceiraRepository>();
            services.AddScoped<ICentroCustoRepository, CentroCustoRepository>();
            services.AddScoped<IFluxoCaixaQueries, FluxoCaixaQueries>();
            services.AddScoped<IKdsPedidoQueries, KdsPedidoQueries>(); // S19: KDS do console
            services.AddScoped<EasyStock.Application.Ports.Output.Persistence.Operacao.IPedidoImpressoQueries, PedidoImpressoQueries>(); // S49: impresso do pedido
            services.AddScoped<IPrazoPreparoPedidoQueries, PrazoPreparoPedidoQueries>(); // S21: início previsto
            services.AddScoped<ISequenciaDiariaPedido, SequenciaDiariaPedidoRepository>(); // S53: número do dia
            services.AddScoped<IConfiguracaoInicialRepository, ConfiguracaoInicialRepository>(); // #2070
            services.AddScoped<IRetratoDaConfiguracaoInicialQuery, EasyStock.Infra.Postgre.Queries.RetratoDaConfiguracaoInicialQuery>(); // #2070

            services.AddScoped<IAdminTenantsQueries, AdminTenantsQueries>();
            services.AddScoped<ITenantFeatureFlagRepository, TenantFeatureFlagRepository>();
            services.AddScoped<IEntityAuditQueries, EntityAuditQueries>();
            services.AddScoped<IPublicadorEventos, PublicadorEventosEmMemoria>();

            // Modulo Integration (F3) — credenciais cifradas por tenant + resolver AES-256-GCM
            services.AddScoped<ICredencialIntegracaoRepository, CredencialIntegracaoRepository>();
            services.AddScoped<EasyStock.Application.Ports.Output.Integration.Crypto.IIntegrationCredentialResolver,
                Integration.IntegrationCredentialResolver>();
            // F16 (#1246): empresas que o vigia das integrações acompanha.
            services.AddScoped<IAlvosVigiaIntegracoesQuery, Repositories.Integracoes.AlvosVigiaIntegracoesQuery>();

            // Modulo Integration (F4) — outbox transacional de eventos externos
            services.AddScoped<IOutboxEventoIntegracaoRepository, OutboxEventoIntegracaoRepository>();
            services.AddScoped<EasyStock.Application.Ports.Output.Integration.IPublicadorEventoIntegracao,
                Integration.PublicadorEventoIntegracao>();
            services.AddScoped<EasyStock.Application.Ports.Output.Integration.IIntegrationEventDispatcher,
                Integration.IntegrationEventDispatcher>();

            // Handlers de integracao (keyed pelo TipoEvento). pedido.mudou_status (Onda 4 /
            // issue 866): handler de observabilidade — evita que o evento fique em retry por
            // "sem handler"; a Onda 5 (#867) pluga Hiram/marketplace ao lado deste.
            services.AddKeyedScoped<EasyStock.Application.Ports.Output.Integration.IIntegrationEventHandler,
                EasyStock.Application.Events.Pedidos.Handlers.PedidoMudouStatusLogHandler>("pedido.mudou_status");
            // estoque.desacerto (S17): observabilidade até S18/S22 plugarem consumidores reais.
            services.AddKeyedScoped<EasyStock.Application.Ports.Output.Integration.IIntegrationEventHandler,
                EasyStock.Application.Events.Estoque.Handlers.EstoqueDesacertadoLogHandler>(
                EasyStock.Application.Events.Estoque.EstoqueDesacertadoEvent.TipoEventoOutbox);
            // S11: pedido.pago (S13, S18 e S20 entram ao lado deste).
            services.AddKeyedScoped<EasyStock.Application.Ports.Output.Integration.IIntegrationEventHandler,
                EasyStock.Application.Events.Pedidos.Handlers.PedidoPagoLogHandler>(
                EasyStock.Application.Events.Pedidos.PedidoPagoEvent.TipoEvento);
            // S13: avisos de status ao cliente pelo WhatsApp (outbox de notificações).
            services.AddKeyedScoped<EasyStock.Application.Ports.Output.Integration.IIntegrationEventHandler,
                EasyStock.Application.Events.Pedidos.Handlers.NotificarClienteStatusPedidoHandler>("pedido.mudou_status");
            // #1991-2: o aviso S13 de pedido pago saiu daqui; é o reserva da automática "Pagamento confirmado", no
            // AutomacaoPedidoPagoHandler (um aviso só ao cliente).

            // #1807: avisos do Balcão no aparelho (Web Push para a equipe). Idempotentes pela chave do outbox; ficam
            // antes das automáticas, que precisam ser as últimas do tipo (#1506).
            services.AddKeyedScoped<EasyStock.Application.Ports.Output.Integration.IIntegrationEventHandler,
                EasyStock.Application.Events.Atendimento.AvisarEquipeEtapaDoPedidoHandler>("pedido.mudou_status");
            services.AddKeyedScoped<EasyStock.Application.Ports.Output.Integration.IIntegrationEventHandler,
                EasyStock.Application.Events.Atendimento.AvisarEquipePedidoPagoHandler>(
                EasyStock.Application.Events.Pedidos.PedidoPagoEvent.TipoEvento);
            // #2937: canhoto em imagem à cliente. O marco é commitado no envio, então repetir o evento não repete a
            // imagem; fica antes das automáticas (#1506).
            services.AddKeyedScoped<EasyStock.Application.Ports.Output.Integration.IIntegrationEventHandler,
                EasyStock.Application.Events.Atendimento.CanhotoPedidoPagoHandler>(
                EasyStock.Application.Events.Pedidos.PedidoPagoEvent.TipoEvento);
            services.AddKeyedScoped<EasyStock.Application.Ports.Output.Integration.IIntegrationEventHandler,
                EasyStock.Application.Events.Atendimento.CanhotoPedidoEmPreparoHandler>("pedido.mudou_status");
            services.AddKeyedScoped<EasyStock.Application.Ports.Output.Integration.IIntegrationEventHandler,
                EasyStock.Application.Events.Atendimento.AvisarEquipeContatoNovoHandler>(
                EasyStock.Application.Events.Atendimento.ConversaAbertaEvent.TipoEvento);

            // #1228: pagamento confirmado fecha os interesses do cliente nos itens comprados (S31).
            services.AddKeyedScoped<EasyStock.Application.Ports.Output.Integration.IIntegrationEventHandler,
                EasyStock.Application.Events.Campanhas.FecharInteressesPedidoPagoHandler>(
                EasyStock.Application.Events.Pedidos.PedidoPagoEvent.TipoEvento);
            // S42: mensagens automáticas por gatilho (a de pedido pago tem o aviso S13 de reserva). #1506: a automática envia direto ao cliente, sem
            // idempotência; fica por ÚLTIMO no tipo para que a falha de um handler seguinte não faça o
            // outbox repetir o evento e o cliente receber a mesma mensagem de novo.
            services.AddKeyedScoped<EasyStock.Application.Ports.Output.Integration.IIntegrationEventHandler,
                EasyStock.Application.Events.Atendimento.AutomacaoPedidoPagoHandler>(
                EasyStock.Application.Events.Pedidos.PedidoPagoEvent.TipoEvento);
            services.AddKeyedScoped<EasyStock.Application.Ports.Output.Integration.IIntegrationEventHandler,
                EasyStock.Application.Events.Atendimento.AutomacaoPedidoEntregueHandler>(
                EasyStock.Application.Events.Atendimento.AutomacaoPedidoEntregueHandler.Tipo);
            services.AddKeyedScoped<EasyStock.Application.Ports.Output.Integration.IIntegrationEventHandler,
                EasyStock.Application.Events.Atendimento.AutomacaoConversaAbertaHandler>(
                EasyStock.Application.Events.Atendimento.ConversaAbertaEvent.TipoEvento);
            services.AddKeyedScoped<EasyStock.Application.Ports.Output.Integration.IIntegrationEventHandler,
                EasyStock.Application.Events.Atendimento.AutomacaoConversaEncerradaHandler>(
                EasyStock.Application.Events.Atendimento.ConversaEncerradaEvent.TipoEvento);

            services.AddScoped<EasyStock.Application.Ports.Output.Security.IRowLevelSecurityBypass,
                Security.RowLevelSecurityBypass>();

            // Storefront — 12 repos para entities novas (ADR-0011, 0012, 0014, 0006)
            services.AddScoped<EasyStock.Application.Ports.Output.Persistence.Storefront.IStorefrontRepository,
                Repositories.Storefront.StorefrontRepository>();
            services.AddScoped<EasyStock.Application.Ports.Output.Persistence.Storefront.ICardapioItemRepository,
                Repositories.Storefront.CardapioItemRepository>();
            // M1.3 (#1483): seções do cardápio.
            services.AddScoped<EasyStock.Application.Ports.Output.Persistence.Storefront.ICardapioSecaoRepository,
                Repositories.Storefront.CardapioSecaoRepository>();
            services.AddScoped<EasyStock.Application.Ports.Output.Persistence.Storefront.IFreteZonaRepository,
                Repositories.Storefront.FreteZonaRepository>();
            services.AddScoped<EasyStock.Application.Ports.Output.Persistence.Storefront.IJanelaEntregaRepository,
                Repositories.Storefront.JanelaEntregaRepository>();
            services.AddScoped<EasyStock.Application.Ports.Output.Persistence.Storefront.IBloqueioEntregaRepository,
                Repositories.Storefront.BloqueioEntregaRepository>();
            services.AddScoped<EasyStock.Application.Ports.Output.Persistence.Storefront.IVagaOcupadaRepository,
                Repositories.Storefront.VagaOcupadaRepository>();
            services.AddScoped<EasyStock.Application.Ports.Output.Persistence.Storefront.IClienteOtpRepository,
                Repositories.Storefront.ClienteOtpRepository>();
            services.AddScoped<EasyStock.Application.Ports.Output.Persistence.Storefront.IClienteSessionRepository,
                Repositories.Storefront.ClienteSessionRepository>();
            services.AddScoped<EasyStock.Application.Ports.Output.Persistence.Storefront.ICheckoutIdempotencyRepository,
                Repositories.Storefront.CheckoutIdempotencyRepository>();
            services.AddScoped<EasyStock.Application.Ports.Output.Persistence.Storefront.IPedidoAvaliacaoRepository,
                Repositories.Storefront.PedidoAvaliacaoRepository>();
            // Atendimento (S04, ADR-0050)
            services.AddScoped<EasyStock.Application.Ports.Output.Persistence.Atendimento.IConversaRepository,
                Repositories.Atendimento.ConversaRepository>();
            services.AddScoped<EasyStock.Application.Ports.Output.Persistence.Atendimento.IVinculoClienteConversaRepository,
                Repositories.Atendimento.VinculoClienteConversaRepository>();
            services.AddScoped<EasyStock.Application.Ports.Output.Persistence.Atendimento.IAtendenteRepository,
                Repositories.Atendimento.AtendenteRepository>();
            services.AddScoped<EasyStock.Application.Ports.Output.Persistence.Atendimento.ISessaoChatSiteRepository,
                Repositories.Atendimento.SessaoChatSiteRepository>();
            services.AddScoped<EasyStock.Application.Ports.Output.Persistence.Atendimento.IOrigemAnuncioRepository,
                Repositories.Atendimento.OrigemAnuncioRepository>();
            services.AddScoped<EasyStock.Application.Ports.Output.Persistence.Atendimento.ILinkCardapioConversaRepository,
                Repositories.Atendimento.LinkCardapioConversaRepository>();
            services.AddScoped<EasyStock.Application.Ports.Output.Persistence.Atendimento.ICreditoClienteComandaRepository,
                Repositories.Atendimento.CreditoClienteComandaRepository>();
            // #1102: número da Meta pelo qual a resposta sai = o da empresa do tenant corrente.
            services.AddScoped<EasyStock.Application.Ports.Output.Atendimento.IRemetenteWhatsApp,
                Services.Atendimento.RemetenteWhatsAppDoTenant>();
            // #1432: caixa de suporte da loja (IMAP/SMTP) e o fio do e-mail da conversa.
            services.AddScoped<EasyStock.Application.Ports.Output.Atendimento.Email.ICaixaEmailDoTenant,
                Services.Atendimento.CaixaEmailDoTenant>();
            services.AddScoped<EasyStock.Application.Ports.Output.Persistence.Atendimento.IEmailAtendimentoQuery,
                Repositories.Atendimento.EmailAtendimentoQuery>();
            // Storefront — autenticação OTP cliente (AUTH-002)
            services.AddScoped<EasyStock.Application.Ports.Output.Persistence.Storefront.IClienteStorefrontRepository,
                Repositories.Storefront.ClienteStorefrontRepository>();
            // Storefront — pedidos (CHECKOUT-001 + APROVAR-001 + PEDIDOS-001)
            services.AddScoped<EasyStock.Application.Ports.Output.Persistence.Storefront.IPedidoStorefrontRepository,
                Repositories.Storefront.PedidoStorefrontRepository>();

            // Notification repositories (Templates, Rotinas, Outbox, Consentimentos, etc.)
            services.AddEasyStockNotificationsRepositories(configuration);

            // AI: OpenAI tem prioridade; Anthropic como fallback; stub se nenhum habilitado
            var openAiEnabled = configuration.GetValue<bool>("OpenAI:Enabled");
            var anthropicEnabled = configuration.GetValue<bool>("Anthropic:Enabled");

            if (openAiEnabled)
            {
                services.AddHttpClient("OpenAI");
                services.AddScoped<IGeradorAutoPreenchimento, GeradorAutoPreenchimentoOpenAI>();
            }
            else if (anthropicEnabled)
            {
                services.AddHttpClient("Anthropic");
                services.AddScoped<IGeradorAutoPreenchimento, GeradorAutoPreenchimentoClaude>();
            }
            else
            {
                services.AddScoped<IGeradorAutoPreenchimento, GeradorAutoPreenchimentoStub>();
            }

            // #1575: API e Worker chamam este método, então os três serviços abaixo sobem nos dois hosts.
            // Cada rodada pega um advisory lock e quem não pega pula.
            services.TryAddScoped<PostgresAdvisoryLock>();
            // F10-B: Retention service — limpa entity_alteracoes antigas (1x/dia).
            services.AddHostedService<EntityAlteracaoRetentionService>();
            // #3138: apaga a marca de entrega da ponte WPPConnect com mais de 7 dias (1x/dia).
            services.AddHostedService<MarcaEntregaWppConnectRetentionService>();
            // F10-D: Mobile alert service — verifica devices offline a cada 30min.
            services.AddHostedService<MobileAlertService>();
            // ADR-0014: cancela pedidos Storefront em AguardandoPagamento há > 30 min.
            services.AddHostedService<CancelarPedidosAbandonadosBackgroundService>();

            // TASK-EZ-AVAL-001: avaliação pós-pedido via link WhatsApp + cookie.
            services.TryAddSingleton(TimeProvider.System);
            services.AddSingleton<AvaliacaoTokenService>();
            services.AddSingleton<ComentarioSanitizer>();
            services.AddSingleton<AvaliacaoCookieStore>();
            services.AddScoped<AbrirPaginaAvaliacaoUseCase>();
            services.AddScoped<CriarAvaliacaoPedidoUseCase>();
            services.AddScoped<ListarAvaliacoesPublicoUseCase>();
            // #1519: o pedido de avaliação sai pelo outbox (S26, AvaliacaoSolicitada 30 min após Entregue, com
            // botões). O job antigo do link +24h foi aposentado: nunca enviou (a varredura esbarrava na RLS) e,
            // consertado, mandaria um segundo pedido de avaliação com link para página que o site não tem.

            return services;
        }

        private static string EnsurePoolLimits(string connectionString, IConfiguration configuration)
        {
            // Default conservador. Pode ser sobrescrito via Postgres:Pool:* (config) ou
            // se a connection string já tiver "Maximum Pool Size", respeita.
            if (string.IsNullOrWhiteSpace(connectionString)) return connectionString;
            if (connectionString.Contains("Maximum Pool Size", StringComparison.OrdinalIgnoreCase))
                return connectionString;

            var maxPool = configuration.GetValue<int?>("Postgres:Pool:Max") ?? 10;
            var minPool = configuration.GetValue<int?>("Postgres:Pool:Min") ?? 0;
            var idleSec = configuration.GetValue<int?>("Postgres:Pool:IdleSeconds") ?? 60;
            var timeout = configuration.GetValue<int?>("Postgres:Pool:TimeoutSeconds") ?? 15;

            var sep = connectionString.TrimEnd().EndsWith(";") ? "" : ";";
            return connectionString + sep +
                $"Maximum Pool Size={maxPool};" +
                $"Minimum Pool Size={minPool};" +
                $"Connection Idle Lifetime={idleSec};" +
                $"Timeout={timeout};" +
                "Pooling=true;Keepalive=30";
        }
    }
}
