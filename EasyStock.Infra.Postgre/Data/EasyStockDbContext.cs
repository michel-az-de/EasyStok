using EasyStock.Domain.Entities.Notifications;
using EasyStock.Domain.Entities.Pagamentos;
using EasyStock.Domain.Financeiro;
using EasyStock.Domain.Financeiro.Events;
using EasyStock.Domain.Fiscal;
using EasyStock.Domain.Integration;
using System.Linq.Expressions;
using System.Reflection;
using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Domain.Reporting;
using EasyStock.Infra.Postgre.Data.Configurations.Mobile;
using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace EasyStock.Infra.Postgre.Data
{
    public class EasyStockDbContext : DbContext, IUnitOfWork, IDataProtectionKeyContext
    {
        [DbFunction(Name = "translate", IsBuiltIn = true)]
        public static string TraduzirTexto(string texto, string origem, string destino) => throw new NotSupportedException();

        private readonly ILogger<EasyStockDbContext>? _logger;
        private readonly ICurrentUserAccessor? _currentUser;

        public EasyStockDbContext(DbContextOptions<EasyStockDbContext> options)
            : base(options) { }

        public EasyStockDbContext(DbContextOptions<EasyStockDbContext> options, ILogger<EasyStockDbContext> logger)
            : base(options)
        {
            _logger = logger;
        }

        public EasyStockDbContext(
            DbContextOptions<EasyStockDbContext> options,
            ICurrentUserAccessor currentUser)
            : base(options)
        {
            _currentUser = currentUser;
        }

        public EasyStockDbContext(
            DbContextOptions<EasyStockDbContext> options,
            ILogger<EasyStockDbContext> logger,
            ICurrentUserAccessor currentUser)
            : base(options)
        {
            _logger = logger;
            _currentUser = currentUser;
        }

        /// <summary>
        /// Override explícito de tenant para fluxos SEM principal JWT (módulo
        /// Mobile, autenticado por <c>X-Mobile-Api-Key</c>). Setado via
        /// <see cref="SetMobileTenantContext"/>; tem precedência sobre o claim.
        /// </summary>
        private Guid? _tenantContextOverride;

        /// <summary>
        /// Tenant atual usado pelo <c>HasQueryFilter</c> global E pelo
        /// <c>SetTenantOnConnectionInterceptor</c> (que emite <c>SET app.empresa_id</c>).
        /// Ordem de resolução: override explícito (Mobile) → claim do JWT →
        /// <see cref="Guid.Empty"/> (jobs/seeds/migrations, que devem usar
        /// <c>IgnoreQueryFilters()</c> + bypass).
        /// </summary>
        public Guid CurrentTenantId =>
            _tenantContextOverride
            ?? (_currentUser is { IsAuthenticated: true } u ? u.EmpresaId : Guid.Empty);

        /// <summary>
        /// Define o tenant da conexão quando NÃO há principal JWT — o caso do
        /// módulo Mobile (device via <c>X-Mobile-Api-Key</c>). Sem isto,
        /// <see cref="CurrentTenantId"/> cairia em <see cref="Guid.Empty"/> e a
        /// policy RLS <c>tenant_isolation</c> (fail-closed) zeraria as linhas ERP
        /// no sync reverso (web→mobile) e bloquearia o auto-link mobile→ERP por
        /// <c>WITH CHECK</c> — silenciosamente. Com o tenant do device setado, o
        /// interceptor emite <c>SET app.empresa_id</c> correto e o RLS libera
        /// EXATAMENTE aquele tenant (isolamento preservado). O DbContext é scoped
        /// por request, então o valor não vaza entre requests.
        /// </summary>
        public void SetMobileTenantContext(Guid empresaId) => _tenantContextOverride = empresaId;

        /// <summary>
        /// Bypass do filtro multi-tenant para SuperAdmin (back-office cross-tenant).
        /// Usuarios normais nao podem setar isso — vem do <see cref="ICurrentUserAccessor"/>.
        /// Para jobs/seeds sem contexto, use <c>IgnoreQueryFilters()</c> diretamente.
        /// </summary>
        public bool IsSuperAdmin => _currentUser is { IsAuthenticated: true, Nivel: NivelAcesso.SuperAdmin };

        /// <summary>
        /// Quando <c>true</c>, o <c>SetTenantOnConnectionInterceptor</c> emite
        /// <c>SET app.bypass_rls = 'true'</c> na próxima abertura de conexão,
        /// fazendo a policy <c>tenant_isolation</c> aceitar qualquer linha.
        /// <para>
        /// É usado por código cross-tenant deliberado: migrations, schema
        /// bootstrap, SuperAdmin seed, jobs de reconciliação, login pré-auth
        /// (sem <c>CurrentTenantId</c>). Nunca expor a flag a controllers/handlers
        /// — eles devem confiar em <see cref="IsSuperAdmin"/>, que vem do JWT.
        /// </para>
        /// <para>
        /// Use <see cref="UseRowLevelSecurityBypass"/> para escopo curto via
        /// <c>using</c> — defesa em profundidade real, já que
        /// <c>IgnoreQueryFilters</c> sozinho não basta: ele desliga o filtro
        /// EF, mas a policy do Postgres ainda zera as linhas.
        /// </para>
        /// </summary>
        public bool BypassRowLevelSecurity { get; private set; }

        /// <summary>
        /// Liga <see cref="BypassRowLevelSecurity"/> e devolve um
        /// <see cref="IDisposable"/> que desliga ao sair do escopo. Cobre os
        /// casos onde precisamos ler/escrever cross-tenant: jobs noturnos,
        /// reconciliação de pagamento, login pré-JWT, seed de SuperAdmin.
        /// <para>
        /// O interceptor reaplica o setting na próxima abertura de conexão.
        /// Se a sua operação roda dentro de uma única conexão já aberta, force
        /// reabertura ou execute <c>SET app.bypass_rls</c> manualmente — mas o
        /// caso normal (cada use case abre conexão nova via repository) já
        /// funciona transparente.
        /// </para>
        /// </summary>
        public IDisposable UseRowLevelSecurityBypass()
        {
            var previous = BypassRowLevelSecurity;
            BypassRowLevelSecurity = true;
            return new RlsBypassScope(this, previous);
        }

        private sealed class RlsBypassScope : IDisposable
        {
            private readonly EasyStockDbContext _ctx;
            private readonly bool _previous;
            private bool _disposed;

            public RlsBypassScope(EasyStockDbContext ctx, bool previous)
            {
                _ctx = ctx;
                _previous = previous;
            }

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                _ctx.BypassRowLevelSecurity = _previous;
            }
        }


        // Domain DbSets
        public DbSet<Empresa> Empresas { get; set; } = null!;

        // Storefront aggregates (ver ADR-0002 multi-tenancy, ADR-0014 vaga lifecycle)
        public DbSet<EasyStock.Domain.Entities.Storefront.Storefront> Storefronts { get; set; } = null!;
        public DbSet<EasyStock.Domain.Entities.Storefront.CardapioItem> CardapioItens { get; set; } = null!;
        public DbSet<EasyStock.Domain.Entities.Storefront.CardapioItemVariacao> CardapioItemVariacoes { get; set; } = null!;
        public DbSet<EasyStock.Domain.Entities.Storefront.CardapioSecao> CardapioSecoes { get; set; } = null!;
        public DbSet<EasyStock.Domain.Entities.Storefront.FreteZona> FreteZonas { get; set; } = null!;
        public DbSet<EasyStock.Domain.Entities.Storefront.JanelaEntrega> JanelasEntrega { get; set; } = null!;
        public DbSet<EasyStock.Domain.Entities.Storefront.BloqueioEntrega> BloqueiosEntrega { get; set; } = null!;
        public DbSet<EasyStock.Domain.Entities.Storefront.VagaOcupada> VagasOcupadas { get; set; } = null!;
        public DbSet<EasyStock.Domain.Entities.Storefront.WebhookProcessado> WebhooksProcessados { get; set; } = null!;
        public DbSet<EasyStock.Domain.Entities.Storefront.CheckoutIdempotency> CheckoutsIdempotency { get; set; } = null!;
        public DbSet<Categoria> Categorias { get; set; } = null!;
        public DbSet<Produto> Produtos { get; set; } = null!;
        public DbSet<ProdutoVariacao> ProdutosVariacao { get; set; } = null!;
        public DbSet<ProdutoCaracteristica> ProdutosCaracteristica { get; set; } = null!;
        public DbSet<ProdutoEmbalagem> ProdutosEmbalagem { get; set; } = null!;
        public DbSet<ItemEstoque> ItensEstoque { get; set; } = null!;
        public DbSet<Venda> Vendas { get; set; } = null!;
        public DbSet<ItemVenda> ItensVenda { get; set; } = null!;
        public DbSet<MovimentacaoEstoque> MovimentacoesEstoque { get; set; } = null!;
        public DbSet<MovimentacaoEstoqueAlteracao> MovimentacaoEstoqueAlteracoes { get; set; } = null!;

        // Inventario (Contagem Fisica) — ADR / #704
        public DbSet<Contagem> Contagens { get; set; } = null!;
        public DbSet<ItemContagem> ItensContagem { get; set; } = null!;
        public DbSet<AjusteInventario> AjustesInventario { get; set; } = null!;
        public DbSet<AjusteInventarioLinha> AjustesInventarioLinha { get; set; } = null!;
        public DbSet<Notificacao> Notificacoes { get; set; } = null!;
        public DbSet<Loja> Lojas { get; set; } = null!;
        public DbSet<Fornecedor> Fornecedores { get; set; } = null!;
        public DbSet<Cliente> Clientes { get; set; } = null!;
        public DbSet<ClienteTag> ClienteTags { get; set; } = null!;
        public DbSet<ClienteNota> ClienteNotas { get; set; } = null!;
        public DbSet<EasyStock.Domain.Entities.Campanhas.Campanha> Campanhas { get; set; } = null!; // S28
        public DbSet<EasyStock.Domain.Entities.Campanhas.CampanhaDestinatario> CampanhaDestinatarios { get; set; } = null!; // S28
        public DbSet<Pedido> Pedidos { get; set; } = null!;
        public DbSet<MovimentoCaixa> MovimentosCaixa { get; set; } = null!;
        public DbSet<FechamentoCaixa> FechamentosCaixa { get; set; } = null!;
        public DbSet<FornecedorAlteracao> FornecedorAlteracoes { get; set; } = null!;
        public DbSet<VendaAlteracao> VendaAlteracoes { get; set; } = null!;
        public DbSet<Lote> Lotes { get; set; } = null!;
        public DbSet<LoteNumeroContador> LoteNumeroContadores { get; set; } = null!; // #2199
        public DbSet<EtiquetaTemplateSistema> EtiquetaTemplatesSistema { get; set; } = null!;
        public DbSet<EtiquetaTemplate> EtiquetaTemplates { get; set; } = null!;
        public DbSet<EtiquetaEmpresaDefault> EtiquetaEmpresaDefaults { get; set; } = null!;
        public DbSet<ListaCompras> ListasCompras { get; set; } = null!;
        public DbSet<PedidoFornecedor> PedidosFornecedor { get; set; } = null!;
        public DbSet<ConfiguracaoLoja> ConfiguracoesLoja { get; set; } = null!;
        public DbSet<EasyStock.Domain.Entities.Atendimento.ConfiguracaoAtendimento> ConfiguracoesAtendimento { get; set; } = null!;
        public DbSet<EasyStock.Domain.Entities.Atendimento.ConsentimentoContato> ConsentimentosContato { get; set; } = null!;
        public DbSet<EasyStock.Domain.Entities.Atendimento.MensagemProgramada> MensagensProgramadas { get; set; } = null!;
        public DbSet<EasyStock.Domain.Entities.Campanhas.InteresseItem> InteressesItem { get; set; } = null!; // S31
        public DbSet<EasyStock.Domain.Entities.Atendimento.Lembrete> Lembretes { get; set; } = null!;
        public DbSet<EasyStock.Domain.Entities.Atendimento.RespostaPronta> RespostasProntas { get; set; } = null!;
        public DbSet<EasyStock.Domain.Entities.Atendimento.ModeloMensagemLocal> ModelosMensagem { get; set; } = null!;
        public DbSet<EasyStock.Domain.Entities.Ia.ProvedorIa> ProvedoresIa { get; set; } = null!; // #2957
        public DbSet<EasyStock.Domain.Entities.Ia.ModeloIa> ModelosIa { get; set; } = null!; // #2957
        public DbSet<EasyStock.Domain.Entities.Ia.ChamadaIa> ChamadasIa { get; set; } = null!; // #2957
        public DbSet<EasyStock.Domain.Entities.Atendimento.Entregador> Entregadores { get; set; } = null!;
        public DbSet<EasyStock.Domain.Entities.Atendimento.Viagem> Viagens { get; set; } = null!;
        public DbSet<EasyStock.Domain.Entities.Atendimento.ParadaViagem> ParadasViagem { get; set; } = null!;
        public DbSet<EasyStock.Domain.Entities.Atendimento.ChamadoEntregador> ChamadosEntregador { get; set; } = null!;
        public DbSet<EasyStock.Domain.Entities.Atendimento.CorridaExterna> CorridasExternas { get; set; } = null!;
        public DbSet<EasyStock.Domain.Entities.Storefront.ExpedienteLoja> ExpedientesLoja { get; set; } = null!;
        public DbSet<PreferenciaMenuUsuario> PreferenciasMenuUsuario { get; set; } = null!;
        public DbSet<UsoIa> UsoIa { get; set; } = null!;
        public DbSet<ProdutoAlteracao> ProdutoAlteracoes { get; set; } = null!;
        public DbSet<ProdutoComposicao> ProdutosComposicao { get; set; } = null!;
        public DbSet<ProdutoComposicaoAlteracao> ProdutosComposicaoAlteracoes { get; set; } = null!;
        public DbSet<EntityAlteracao> EntityAlteracoes { get; set; } = null!;
        public DbSet<MobileProcessedMutation> MobileProcessedMutations { get; set; } = null!;
        public DbSet<IdempotencyKey> IdempotencyKeys { get; set; } = null!;

        // Storefront Module DbSets
        public DbSet<EasyStock.Domain.Entities.Storefront.PedidoAvaliacao> PedidoAvaliacoes { get; set; } = null!;

        // Atendimento (S04, ADR-0050): conversa por contato de WhatsApp e suas mensagens.
        public DbSet<EasyStock.Domain.Entities.Atendimento.SessaoChatSite> SessoesChatSite { get; set; } = null!;
        public DbSet<EasyStock.Domain.Entities.Atendimento.LinkCardapioConversa> LinksCardapioConversa { get; set; } = null!;
        public DbSet<EasyStock.Domain.Entities.Atendimento.EstadoAssistenteConversa> EstadosAssistenteConversa { get; set; } = null!;
        public DbSet<EasyStock.Domain.Entities.Atendimento.Conversa> AtendimentoConversas { get; set; } = null!;
        public DbSet<EasyStock.Domain.Entities.Atendimento.Mensagem> AtendimentoMensagens { get; set; } = null!;
        public DbSet<EasyStock.Domain.Entities.Storefront.StorefrontFaleConosco> StorefrontFaleConoscos { get; set; } = null!;

        // Admin Module DbSets
        public DbSet<SystemErrorLog> SystemErrorLogs { get; set; } = null!;
        public DbSet<SeedRunLog> SeedRunLogs { get; set; } = null!;

        public DbSet<AdminAuditLog> AdminAuditLogs { get; set; } = null!;
        public DbSet<Cupom> Cupons { get; set; } = null!;

        // Endpoint health monitoring (Worker EndpointHealthMonitorService)
        public DbSet<EndpointHealthState> EndpointHealthStates { get; set; } = null!;

        // Releases de APK distribuidos via CapacitorUpdater (Casa da Baba e outros).

        // Identity / SaaS DbSets
        public DbSet<Usuario> Usuarios { get; set; } = null!;
        public DbSet<RefreshToken> RefreshTokens { get; set; } = null!;
        public DbSet<ResetToken> ResetTokens { get; set; } = null!;
        public DbSet<EmailConfirmationToken> EmailConfirmationTokens { get; set; } = null!;
        public DbSet<AuditLog> AuditLogs { get; set; } = null!;
        public DbSet<UsuarioEmpresa> UsuariosEmpresas { get; set; } = null!;
        public DbSet<Perfil> Perfis { get; set; } = null!;
        public DbSet<PerfilPermissao> PerfisPermissoes { get; set; } = null!;
        public DbSet<UsuarioPerfil> UsuariosPerfis { get; set; } = null!;
        public DbSet<Plano> Planos { get; set; } = null!;
        public DbSet<AssinaturaEmpresa> AssinaturasEmpresa { get; set; } = null!;
        public DbSet<CobrancaAssinatura> CobrancasAssinatura { get; set; } = null!;
        public DbSet<ConfiguracaoSistema> ConfiguracoesSistema { get; set; } = null!;

        // Feature flags por tenant (ADR-0048). Isenta do global query filter E do RLS
        // (ver SkipTenantFilter abaixo e a migration AddRowLevelSecurity): quem consulta
        // filtra EmpresaId na mao. A entidade ja estava mapeada por convencao — este DbSet
        // nao altera o schema, so da acesso nomeado.
        public DbSet<TenantFeatureFlag> TenantFeatureFlags { get; set; } = null!;

        // Modulo Financeiro (F1+)
        public DbSet<Fatura> Faturas { get; set; } = null!;
        public DbSet<FaturaItem> FaturaItens { get; set; } = null!;
        public DbSet<FaturaPagamento> FaturaPagamentos { get; set; } = null!;
        public DbSet<FaturaEvento> FaturaEventos { get; set; } = null!;
        public DbSet<FaturaContador> FaturaContadores { get; set; } = null!;
        public DbSet<WebhookRecebido> WebhookRecebidos { get; set; } = null!;

        // Payment Orchestration (Onda P0)
        public DbSet<PaymentAttempt> PaymentAttempts { get; set; } = null!;

        // S11: cobrança do pedido (Mercado Pago ou na entrega)
        public DbSet<CobrancaPedido> CobrancasPedido { get; set; } = null!;

        // S20: fila de impressão do canhoto
        public DbSet<EasyStock.Domain.Entities.Operacao.ImpressaoPendente> ImpressoesPendentes { get; set; } = null!;
        public DbSet<EasyStock.Domain.Entities.Operacao.DeckMensagem> DeckMensagens { get; set; } = null!;
        public DbSet<EasyStock.Domain.Entities.Operacao.SequenciaDiariaPedido> SequenciasPedidoDia { get; set; } = null!; // S53

        // #2070: marcas dos passos da configuração inicial da loja
        public DbSet<PassoConfiguracaoInicial> ConfiguracaoInicialPassos { get; set; } = null!;

        // S27: ocorrência e reembolso
        public DbSet<EasyStock.Domain.Entities.Atendimento.Ocorrencia> Ocorrencias { get; set; } = null!;
        public DbSet<PaymentAttemptEvent> PaymentAttemptEvents { get; set; } = null!;
        public DbSet<GatewayRoutingRule> GatewayRoutingRules { get; set; } = null!;
        public DbSet<GatewayHealthSnapshot> GatewayHealthSnapshots { get; set; } = null!;

        // Modulo Financeiro AR/AP — lancamentos previstos/realizados do tenant
        public DbSet<Lancamento> Lancamentos { get; set; } = null!;
        public DbSet<LancamentoBaixa> LancamentoBaixas { get; set; } = null!;

        // Modulo Contas a Pagar / Contas a Receber (CAP/CAR)
        public DbSet<EasyStock.Domain.Entities.Financeiro.CategoriaFinanceira> CategoriasFinanceiras { get; set; } = null!;
        public DbSet<EasyStock.Domain.Entities.Financeiro.CentroCusto> CentrosCusto { get; set; } = null!;
        public DbSet<EasyStock.Domain.Entities.Financeiro.ContaPagar> ContasPagar { get; set; } = null!;
        public DbSet<EasyStock.Domain.Entities.Financeiro.ContaPagarAlteracao> ContaPagarAlteracoes { get; set; } = null!;
        public DbSet<EasyStock.Domain.Entities.Financeiro.ContaReceber> ContasReceber { get; set; } = null!;
        public DbSet<EasyStock.Domain.Entities.Financeiro.ContaReceberAlteracao> ContaReceberAlteracoes { get; set; } = null!;
        public DbSet<EasyStock.Domain.Entities.Financeiro.ParcelaPagar> ParcelasPagar { get; set; } = null!;
        public DbSet<EasyStock.Domain.Entities.Financeiro.ParcelaReceber> ParcelasReceber { get; set; } = null!;
        public DbSet<EasyStock.Domain.Entities.Financeiro.PagamentoParcela> PagamentosParcela { get; set; } = null!;
        public DbSet<EasyStock.Domain.Entities.Financeiro.ContaFinanceiraEvento> ContasFinanceirasEventos { get; set; } = null!;

        // Landing publica — leads capturados sem multi-tenant (sem EmpresaId).

        // Modulo Integration (F3+) — credenciais cifradas (AES-256-GCM) por tenant
        public DbSet<CredencialIntegracao> CredenciaisIntegracao { get; set; } = null!;
        public DbSet<ConexaoIntegracao> ConexoesIntegracao { get; set; } = null!;
        public DbSet<PedidoCanal> PedidosCanal { get; set; } = null!;
        public DbSet<EventoIfood> EventosIfood { get; set; } = null!;
        public DbSet<EventoIfoodSemVinculo> EventosIfoodSemVinculo { get; set; } = null!;
        public DbSet<PedidoItemComplemento> PedidoItemComplementos { get; set; } = null!;
        public DbSet<PedidoCanalAcao> PedidoCanalAcoes { get; set; } = null!;

        // Modulo Integration (F4+) — outbox transacional de eventos externos
        public DbSet<OutboxEventoIntegracao> OutboxEventosIntegracao { get; set; } = null!;

        // Modulo Fiscal (NFC-e Corte 1) — fundacao Domain pra emissao via Focus/eNotas
        public DbSet<NfeDocumento> NfeDocumentos { get; set; } = null!;
        public DbSet<NfeItem> NfeItens { get; set; } = null!;
        public DbSet<NfeEvento> NfeEventos { get; set; } = null!;

        // Módulo de Relatórios — motor assíncrono multi-tenant
        public DbSet<ReportRun> ReportRuns { get; set; } = null!;

        // Notifications module DbSets
        public DbSet<TemplateNotificacao> NotifTemplates { get; set; } = null!;
        public DbSet<VariavelTemplateCatalogo> NotifVariaveisTemplate { get; set; } = null!;
        public DbSet<RotinaNotificacao> NotifRotinas { get; set; } = null!;
        public DbSet<EventoNotificacao> NotifEventos { get; set; } = null!;
        public DbSet<OutboxMensagemNotificacao> NotifOutboxMensagens { get; set; } = null!;
        public DbSet<LogEnvioNotificacao> NotifLogsEnvio { get; set; } = null!;
        public DbSet<ConsentimentoNotificacao> NotifConsentimentos { get; set; } = null!;
        public DbSet<ConfiguracaoCanal> NotifConfiguracoesCanal { get; set; } = null!;
        public DbSet<BloqueioNotificacao> NotifBloqueios { get; set; } = null!;
        public DbSet<PreferenciaNotificacaoUsuario> NotifPreferenciasUsuario { get; set; } = null!;
        public DbSet<WebPushSubscription> NotifWebPushSubscriptions { get; set; } = null!;

        // N6: categoria atual de cada template da Meta (recategorização para marketing). Global, sem tenant.
        public DbSet<TemplateMetaEstado> NotifTemplatesMetaEstado { get; set; } = null!;

        // Storefront — autenticação (TASK-EZ-005)
        public DbSet<EasyStock.Domain.Entities.Storefront.ClienteOtp> ClienteOtps { get; set; } = null!;
        public DbSet<EasyStock.Domain.Entities.Storefront.ClienteSession> ClienteSessions { get; set; } = null!;

        // Key ring do ASP.NET DataProtection (IDataProtectionKeyContext). Tabela GLOBAL:
        // nao tem EmpresaId, entao fica fora do query filter de tenant e fora do RLS
        // (a migration AddRowLevelSecurity so alcanca tabelas com coluna EmpresaId).
        // Compartilhar o key ring e o que permite a Api cifrar o certificado A1 e o
        // Worker decifrar o mesmo payload na emissao fiscal.
        public DbSet<DataProtectionKey> DataProtectionKeys { get; set; } = null!;

        public void DescartarAlteracoesPendentes() => ChangeTracker.Clear();

        public bool EhViolacaoDeUnicidade(Exception ex)
        {
            for (var atual = ex; atual is not null; atual = atual.InnerException)
                if (atual is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
                    return true;
            return false;
        }

        public bool EhViolacaoDeUnicidade(Exception ex, string nomeDaConstraint)
        {
            for (var atual = ex; atual is not null; atual = atual.InnerException)
                if (atual is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation } pg
                    && pg.ConstraintName == nomeDaConstraint)
                    return true;
            return false;
        }

        private bool EhViolacaoDeUnicidadeEsperada(Exception ex) =>
            EhViolacaoDeUnicidade(ex, ConexaoIntegracao.IndiceIdentificadorAtivo)
            || EhViolacaoDeUnicidade(ex, ConexaoIntegracao.IndiceEmpresaProvedor);

        public bool EhConflitoDeConcorrencia(Exception ex)
        {
            for (var atual = ex; atual is not null; atual = atual.InnerException)
                if (atual is DbUpdateConcurrencyException)
                    return true;
            return false;
        }

        public async Task<int> CommitAsync()
        {
            try
            {
                return await base.SaveChangesAsync();
            }
            catch (DbUpdateConcurrencyException ex)
            {
                // Conflito esperado e tratado por quem chama (ex.: 409 da conexão): Information, sem a pilha (B-5, #3985).
                _logger?.LogInformation(
                    "Conflito de concorrência ao persistir mudanças no EasyStockDbContext. Entidades afetadas: {Entities}",
                    string.Join(", ", ex.Entries.Select(e => e.Entity.GetType().Name)));
                throw;
            }
            catch (DbUpdateException ex) when (EhViolacaoDeUnicidadeEsperada(ex))
            {
                // Recusa esperada (ex.: merchant alheio, 23505) que o chamador trata: Information, sem a mensagem do Postgres
                // nem a pilha, que trazem o valor da chave (B-5, #3985).
                _logger?.LogInformation(
                    "Violação de unicidade ao persistir mudanças no EasyStockDbContext. Constraint: {Constraint}. Entidades: {Entities}",
                    (ex.InnerException as Npgsql.PostgresException)?.ConstraintName,
                    string.Join(", ", ex.Entries.Select(e => e.Entity.GetType().Name)));
                throw;
            }
            catch (DbUpdateException ex) when (EhViolacaoDeUnicidade(ex))
            {
                // Unicidade que ninguém trata: continua Error, mas sem a mensagem do Postgres (traz o valor da chave).
                var pg = ex.InnerException as Npgsql.PostgresException;
                _logger?.LogError("Violação de unicidade inesperada no EasyStockDbContext. Constraint: {Constraint}. SqlState: {SqlState}. Entidades: {Entities}",
                    pg?.ConstraintName, pg?.SqlState, string.Join(", ", ex.Entries.Select(e => e.Entity.GetType().Name)));
                throw;
            }
            catch (DbUpdateException ex)
            {
                _logger?.LogError(ex,
                    "Falha ao persistir mudanças no EasyStockDbContext. Inner: {Inner}. Entidades: {Entities}",
                    ex.InnerException?.Message,
                    string.Join(", ", ex.Entries.Select(e => e.Entity.GetType().Name)));
                throw;
            }
        }

        public async Task<IDbTransactionScope> BeginTransactionAsync(CancellationToken ct = default)
        {
            var tx = await Database.BeginTransactionAsync(ct);
            return new TransactionScope(tx);
        }

        public Task ExecuteInTransactionAsync(
            Func<CancellationToken, Task> action,
            CancellationToken ct = default)
        {
            // CreateExecutionStrategy reusa a politica do provedor (EnableRetryOnFailure
            // do Npgsql). Sem isso, BeginTransactionAsync direto perde a capacidade
            // de retry sob falha transitoria — exceção propaga ao caller.
            var strategy = Database.CreateExecutionStrategy();
            return strategy.ExecuteAsync(ct, async (token) =>
            {
                await using var tx = await Database.BeginTransactionAsync(token);
                await action(token);
                await tx.CommitAsync(token);
            });
        }

        public Task<T> ExecuteInTransactionAsync<T>(
            Func<CancellationToken, Task<T>> action,
            CancellationToken ct = default)
        {
            var strategy = Database.CreateExecutionStrategy();
            return strategy.ExecuteAsync(ct, async (token) =>
            {
                await using var tx = await Database.BeginTransactionAsync(token);
                var result = await action(token);
                await tx.CommitAsync(token);
                return result;
            });
        }

        public Task<T> ExecuteInTransactionSemRetryAsync<T>(
            Func<CancellationToken, Task<T>> action,
            CancellationToken ct = default)
        {
            // Composicao de use cases (doc do IUnitOfWork): se ja existe uma transacao
            // explicita em andamento, o CALLER externo e o dono dela (ex.: um pagamento
            // registrado dentro de FinalizarVendaBalcaoUseCase, que ja abriu sua propria
            // ExecuteInTransactionSemRetryAsync) — reusa em vez de tentar abrir uma segunda,
            // que o Npgsql rejeita com "already in a transaction" (issue 951, achado ao rodar
            // a integracao contra Postgres real). Mesmo padrao de
            // VagaOcupadaRepository.OcuparAsync. O commit/rollback fica com quem abriu.
            if (Database.CurrentTransaction is not null)
                return action(ct);

            // issue 822: blocos nao-reexecutaveis (venda balcao compoe creates com Guids
            // novos). A SemRetryExecutionStrategy HERDA de ExecutionStrategy (a base seta a
            // suspensao que os SaveChanges internos respeitam) com MaxRetryCount=0 —
            // RetriesOnFailure=false desarma o guard "user-initiated transactions" do
            // EnableRetryOnFailure sem reexecutar nada. (NonRetryingExecutionStrategy NAO
            // serve: implementa so a interface e nao seta a suspensao.)
            var strategy = new SemRetryExecutionStrategy(this);
            return strategy.ExecuteAsync(ct, async (token) =>
            {
                await using var tx = await Database.BeginTransactionAsync(token);
                var result = await action(token);
                await tx.CommitAsync(token);
                return result;
            });
        }

        public async Task<T> ExecutarComPontoDeSalvamentoAsync<T>(string nome, Func<Task<T>> acao, CancellationToken ct = default)
        {
            var transacao = Database.CurrentTransaction;
            if (transacao is null) return await acao();
            await transacao.CreateSavepointAsync(nome, ct);
            try
            {
                var resultado = await acao();
                await transacao.ReleaseSavepointAsync(nome, ct);
                return resultado;
            }
            catch
            {
                await transacao.RollbackToSavepointAsync(nome, CancellationToken.None);
                throw;
            }
        }

        private sealed class SemRetryExecutionStrategy(DbContext context)
            : Microsoft.EntityFrameworkCore.Storage.ExecutionStrategy(
                context, maxRetryCount: 0, maxRetryDelay: TimeSpan.Zero)
        {
            protected override bool ShouldRetryOn(Exception exception) => false;
        }

        /// <summary>
        /// Escopo transacional com semântica explícita: rollback-by-default no
        /// <c>Dispose</c> a menos que <see cref="CommitAsync"/> tenha sido chamado.
        /// Anteriormente o <c>Dispose</c> fazia auto-commit, mascarando bugs onde
        /// uma exceção pulava o commit explícito mas a transação persistia.
        /// </summary>
        private sealed class TransactionScope : IDbTransactionScope
        {
            private readonly Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction _tx;
            private bool _committed;
            private bool _disposed;

            public TransactionScope(Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction tx)
            {
                _tx = tx;
            }

            public async Task CommitAsync(CancellationToken ct = default)
            {
                if (_committed) return;
                await _tx.CommitAsync(ct);
                _committed = true;
            }

            public async ValueTask DisposeAsync()
            {
                if (_disposed) return;
                _disposed = true;
                try
                {
                    if (!_committed)
                    {
                        try { await _tx.RollbackAsync(); }
                        catch { /* já estava rolled-back ou conexão fechada — best-effort */ }
                    }
                }
                finally
                {
                    await _tx.DisposeAsync();
                }
            }
        }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);

            // Domain events nao sao entidades persistidas — sao publicados pelo UseCase
            // apos commit. EF Core descobriria via convencao a partir das colecoes
            // de eventos pendentes nos agregados, daria erro de PK obrigatoria.
            modelBuilder.Ignore<LancamentoBaixadoEvent>();

            // Apply all IEntityTypeConfiguration implementations in this assembly
            modelBuilder.ApplyConfigurationsFromAssembly(Assembly.GetExecutingAssembly());

            // Módulo Casa da Baba Mobile — entidades prefixadas com mobile_*,
            // schema aplicado via SQL raw (MobileSchemaInitializer), mas o EF
            // precisa conhecer as entidades para queries via Set<T>().
            modelBuilder.RegisterMobileModels();

            // Multi-tenancy global query filter — qualquer entidade com
            // propriedade EmpresaId (Guid) ganha filtro automatico
            // EmpresaId == CurrentTenantId. Anteriormente o isolamento dependia
            // 100% do dev lembrar do .Where(...) — risco LGPD/multi-tenant.
            //
            // Excecoes (admin/cross-tenant) ficam em SkipTenantFilter abaixo.
            // Endpoints SuperAdmin que precisem ler outros tenants devem usar
            // explicitamente .IgnoreQueryFilters().
            ApplyTenantQueryFilters(modelBuilder);
        }

        private void ApplyTenantQueryFilters(ModelBuilder modelBuilder)
        {
            foreach (var entityType in modelBuilder.Model.GetEntityTypes())
            {
                var clr = entityType.ClrType;
                if (SkipTenantFilter(clr)) continue;

                var empresaIdProp = clr.GetProperty("EmpresaId");
                if (empresaIdProp is null) continue;
                if (empresaIdProp.PropertyType != typeof(Guid) &&
                    empresaIdProp.PropertyType != typeof(Guid?)) continue;

                // Constroi: e => this.IsSuperAdmin || EF.Property<Guid>(e, "EmpresaId") == this.CurrentTenantId
                var parameter = Expression.Parameter(clr, "e");
                var efPropertyMethod = typeof(EF).GetMethod(nameof(EF.Property))!
                    .MakeGenericMethod(empresaIdProp.PropertyType);
                var efPropertyCall = Expression.Call(
                    efPropertyMethod,
                    parameter,
                    Expression.Constant("EmpresaId"));
                var contextRef = Expression.Constant(this);
                var tenantAccess = Expression.Property(contextRef, nameof(CurrentTenantId));
                Expression tenantExpr = empresaIdProp.PropertyType == typeof(Guid?)
                    ? Expression.Convert(tenantAccess, typeof(Guid?))
                    : tenantAccess;
                var equality = Expression.Equal(efPropertyCall, tenantExpr);
                var superAdminBypass = Expression.Property(contextRef, nameof(IsSuperAdmin));
                var body = Expression.OrElse(superAdminBypass, equality);
                var lambda = Expression.Lambda(body, parameter);

                modelBuilder.Entity(clr).HasQueryFilter(lambda);
            }
        }

        /// <summary>
        /// Tipos isentos do filtro global de tenant — admin tooling cross-tenant
        /// e modulo Mobile (esquema separado, escopo e a loja, nao a empresa).
        /// </summary>
        private static bool SkipTenantFilter(Type clrType)
        {
            // Modulo Casa da Baba Mobile — esquema mobile_* e escopo proprio.
            if (clrType.Namespace?.StartsWith("EasyStock.Domain.Entities.Mobile", StringComparison.Ordinal) == true)
                return true;

            // ReportRun — EmpresaId é nullable (null para contexto AdminSaaS).
            // Isolamento multi-tenant tratado manualmente em WorkerCurrentUserAccessor
            // e ITenantScopedQueryBuilder (defesa em profundidade §ADR-R07).
            // Se aplicarmos o filtro global, runs AdminSaaS (EmpresaId=null)
            // jamais seriam retornadas e o filter quebraria para elas.
            if (clrType == typeof(ReportRun)) return true;

            // Admin tooling — auditoria/feature flags cross-tenant.
            // GatewayRoutingRule: EmpresaId nullable (NULL = regra global) e o repository
            // filtra manualmente "EmpresaId == tenant OR EmpresaId IS NULL". Filtro
            // automatico por igualdade eliminaria as regras globais.
            // FaturaContador — tabela auxiliar com PK composta (EmpresaId, Ano).
            // Acesso direto via SQL raw (INSERT...ON CONFLICT) ou lookup por PK no
            // fallback; sem necessidade de filter.
            return clrType == typeof(TenantFeatureFlag)
                || clrType == typeof(GatewayRoutingRule)
                || clrType == typeof(FaturaContador);
        }
    }
}
