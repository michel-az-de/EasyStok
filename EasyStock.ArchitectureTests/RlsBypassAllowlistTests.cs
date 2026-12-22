using System.Text.RegularExpressions;
using FluentAssertions;

namespace EasyStock.ArchitectureTests;

/// <summary>
/// Guard (ADR-0010): o port <c>IRowLevelSecurityBypass</c> so pode ser tocado por quem esta
/// nesta allowlist.
///
/// Racionamento: a RLS do Postgres e a SEGUNDA camada de defesa do ADR-0010 — a que continua de
/// pe quando o filtro do EF falha. O bypass existe porque um punhado de operacoes e cross-tenant
/// por natureza (migrations, bootstrap, seed, jobs, webhooks sem JWT, login pre-auth e — desde a
/// issue #1024 — o registro de empresa, que CRIA o tenant). Fora dessas, ligar bypass nao
/// conserta nada: transforma um bug de contexto de tenant em vazamento silencioso entre clientes.
///
/// O port ja existia e ja tinha consumidores quando este teste foi escrito; o que faltava era o
/// portao. Injetar uma interface e barato demais para uma decisao deste peso — sem guarda, o
/// terceiro, o quarto e o decimo consumidor entram sem ninguem perceber, cada um por um motivo
/// que parecia bom no dia. Com a guarda, a porta continua existindo, mas nao da para atravessa-la
/// sem editar esta lista, e editar esta lista aparece no diff da PR.
///
/// <b>Antes de acrescentar um consumidor</b>, responda: a operacao cria ou atravessa tenants por
/// natureza, ou a query so voltou vazia? Se for o segundo caso, o defeito esta no contexto de
/// tenant, e o bypass so vai esconde-lo.
/// </summary>
[Trait("Category", "Architecture")]
public class RlsBypassAllowlistTests
{
    private static readonly Regex BypassCapabilityRegex = new(
        @"\b(?:IRowLevelSecurityBypass|UseRowLevelSecurityBypassAsync)\b",
        RegexOptions.Compiled);

    /// <summary>
    /// Casa o port em CODIGO, ignorando linhas de comentario. Um <c>&lt;see cref&gt;</c> apontando
    /// para o port nao concede capacidade nenhuma — e so documentacao cruzada, e ha varias delas
    /// (ex.: ports que documentam o bypass). Contar essas como violacao produziria
    /// falso positivo, e falso positivo em guarda de seguranca e pior que guarda nenhuma: treina
    /// quem mantem o codigo a engordar a allowlist ate calar o teste, e ai a lista para de
    /// significar "quem pode burlar RLS".
    /// </summary>
    private static bool ReferenciaCapacidadeEmCodigo(string conteudo)
    {
        foreach (var linha in conteudo.Split('\n'))
        {
            var t = linha.TrimStart();
            if (t.StartsWith("//") || t.StartsWith("*") || t.StartsWith("/*")) continue;
            if (BypassCapabilityRegex.IsMatch(linha)) return true;
        }
        return false;
    }

    [Theory]
    [InlineData("await db.UseRowLevelSecurityBypassAsync();", true)]
    [InlineData("await RowLevelSecurityScope.UseRowLevelSecurityBypassAsync(db);", true)]
    [InlineData("IRowLevelSecurityBypass bypass;", true)]
    [InlineData("// await db.UseRowLevelSecurityBypassAsync();", false)]
    public void GuardaReconheceCapacidadeAsyncInclusiveChamadaEstatica(string codigo, bool esperado) =>
        ReferenciaCapacidadeEmCodigo(codigo).Should().Be(esperado);

    /// <summary>
    /// Projetos varridos. Caminhos relativos a raiz do repo, forward slash. Projetos de teste
    /// ficam de fora: substitutes do port em teste nao burlam RLS nenhuma.
    /// </summary>
    private static readonly string[] ScannedProjectDirs =
    {
        "EasyStock.Domain",
        "EasyStock.Application",
        "EasyStock.Infra.Postgre",
        "EasyStock.Infra.Async",
        "EasyStock.Infra.Integrations",
        "EasyStock.Infra.Notifications",
        "EasyStock.Api",
        "EasyStock.Worker",
        "EasyStock.Web",
    };

    /// <summary>
    /// Quem pode mencionar o port. Cada entrada e uma decisao consciente, nao um arquivo que
    /// "precisou". Caminhos relativos a raiz do repo, forward slash.
    /// </summary>
    private static readonly HashSet<string> Allowlist = new(StringComparer.OrdinalIgnoreCase)
    {
        // Definicao do port, implementacao e registro no container.
        "EasyStock.Application/Ports/Output/Security/IRowLevelSecurityBypass.cs",
        "EasyStock.Infra.Postgre/Security/RowLevelSecurityBypass.cs",
        // #2184: implementação restaurável em conexão aberta, inclusive transação já iniciada.
        "EasyStock.Infra.Postgre/Security/RowLevelSecurityScope.cs",
        // #2184: acesso por sid/segredo pré-auth e revogação global por usuário; não é leitura tenant genérica.
        "EasyStock.Infra.Postgre/Repositories/RefreshTokenRepository.cs",
        // #2184: após autorização de SuperAdmin, revoga só famílias do aparelho+empresa alvo.
        "EasyStock.Api/Mobile/Controllers/DevicePairingController.cs",
        "EasyStock.Infra.Postgre/DependencyInjection/ServiceCollectionExtensions.cs",
        // #2180: id de cadastro do aparelho é global; o sync só pergunta se ele já existe em outra empresa
        // para recusar a mutação (#2440) em vez de bater na PK. Nenhum dado de outra empresa sai da checagem.
        "EasyStock.Api/Mobile/Services/SyncMutationDispatcher.cs",
        // #2180: a primeira carga legada exige id inédito no servidor inteiro; só a existência é consultada.
        "EasyStock.Api/Mobile/Services/LegacySnapshotImportService.cs",
        // #2180: MutationId é global (índice único); o sync só confere se ele já foi processado em qualquer empresa.
        "EasyStock.Api/Mobile/Controllers/SyncController.cs",
        // #2180: SuperAdmin já autorizado descobre a empresa do aparelho; o resto da requisição segue isolado nela.
        "EasyStock.Api/Mobile/Security/EmpresaDoSuperAdmin.cs",

        // #2184: login Google nativo, renovação e logout são pré-auth; o tenant vem da identidade/segredo
        // validado. O escopo cobre a transação e o INSERT diferido da família, nunca uma requisição tenant genérica.
        "EasyStock.Api/Controllers/AuthController.cs",
        "EasyStock.Application/UseCases/RefreshToken/RefreshTokenUseCase.cs",
        "EasyStock.Application/UseCases/Logout/LogoutUseCase.cs",

        // issue #1024: registrar empresa e cross-tenant por definicao, porque cria o tenant. A
        // requisicao e anonima e nao existe app.empresa_id no contexto, entao a policy
        // tenant_isolation recusa os INSERTs (42501) e as leituras de perfis voltam vazias.

        // Motor de notificacoes (N1, #1344): o claim do outbox e cross-tenant por natureza. O dispatcher reserva as
        // Pendente de todas as empresas (FOR UPDATE SKIP LOCKED) num escopo com a porta ligada antes de qualquer
        // conexao e processa cada mensagem em escopo proprio, com o tenant da empresa fixado.
        "EasyStock.Infra.Postgre/Notifications/Dispatcher/NotificacoesDispatcherOrchestrator.cs",

        // N1, #1344: o avaliador lista os eventos pendentes de todas as empresas numa leitura curta sob bypass (so ids)
        // e avalia cada evento em escopo proprio, com o tenant fixado.
        "EasyStock.Application/Services/Notifications/Orchestrators/NotificacoesAvaliadorOrchestrator.cs",

        // N1, #1344: a rodada do coletor varre lotes de todas as empresas por natureza (produto vencendo).
        "EasyStock.Application/Services/Notifications/Orchestrators/NotificacoesColetorOrchestrator.cs",

        // N12, #1344: o coletor de rotinas agendadas lista as rotinas ativas de todas as empresas numa leitura curta sob
        // bypass (cross-tenant por natureza); cada empresa gera o evento num escopo proprio com o tenant ligado.
        "EasyStock.Infra.Postgre/Notifications/Collectors/ColetorRotinasAgendadas.cs",

        // #3117: o vigia da ponte WPPConnect muda lista, numa leitura curta sob bypass, as empresas com credencial ativa
        // da ponte (cross-tenant por natureza: so o id da empresa sai dali); cada empresa e avaliada num escopo proprio
        // com o tenant ligado. O estado (endpoint_health_state, fora da RLS) e o aviso rodam sob o bypass do orquestrador.
        "EasyStock.Infra.Postgre/Notifications/Collectors/ColetorPonteWppConnectMuda.cs",

        // F1.3, #3859: o polling do iFood lista, numa leitura curta sob bypass, as conexoes de todas as empresas (so
        // merchant e empresa saem dali); gravar e processar cada evento roda em escopo proprio com o tenant fixado.
        "EasyStock.Worker/BackgroundServices/IfoodEventosPoller.cs",

        // #2180: os lembretes de pedido agendado listam candidatos de todas as empresas numa leitura curta sob bypass
        // (mobile_orders ganhou RLS); cada lembrete grava num escopo proprio com o tenant do pedido ligado.
        "EasyStock.Infra.Postgre/Notifications/Agendamento/LembretesPedidoAgendadoTick.cs",

        // N1, #1344: o health de backlog mede o outbox e os eventos de todas as empresas com consultas agregadas.
        "EasyStock.Infra.Postgre/Notifications/Backlog/BacklogNotificacoesQuery.cs",

        // N1, #1344: a anonimizacao por retencao (90 dias) atualiza o outbox de todas as empresas.
        "EasyStock.Infra.Postgre/Notifications/Maintenance/AnonimizarLogsAntigosService.cs",

        // N4, #1344: a audiencia "superadmins" le quem tem perfil SuperAdmin, que e global por natureza (Perfil.EmpresaId
        // nulo, UsuarioPerfil.EmpresaId = Guid.Empty, sem UsuarioEmpresa): nenhuma consulta por empresa o acha. A leitura
        // e so de Id, nome e contato, num escopo de DI proprio e curto, e so vale em rotina global.
        "EasyStock.Infra.Postgre/Notifications/Audiencia/SuperAdminsDaPlataformaQuery.cs",

        // I4.2, #1708: na subida, em Production, o host confere se a chave-mestra decifra as credenciais ativas de
        // todas as lojas. Verificacao de plataforma, sem tenant por natureza, num escopo de DI proprio e curto; so le.
        "EasyStock.Infra.Postgre/Integration/ChaveMestraNaSubida.cs",

        // #3108: workers sem tenant que atravessam empresas por natureza, nas tabelas que ganham tenant_isolation.
        // Outbox de integração: só a leitura do lote e a reclamação de eventos presos; cada evento é processado
        // com o tenant dele (IntegrationEventDispatcher).
        "EasyStock.Infra.Postgre/Repositories/OutboxEventoIntegracaoRepository.cs",
        // Relatórios: picker, reserva da run (antes do tenant da execução), reciclagem e GC do watchdog.
        "EasyStock.Infra.Postgre/Repositories/Reporting/ReportRunRepository.cs",
        // Retenção diária da auditoria (entity_alteracoes) de todas as empresas.
        "EasyStock.Infra.Postgre/Hosting/EntityAlteracaoRetentionService.cs",

        // #3108: report_runs tem RLS e o SuperAdmin enfileira, lista, lê e cancela run sem empresa ou de outra
        // empresa. O bypass só abre quando o nível é SuperAdmin.
        "EasyStock.Application/UseCases/Reports/EnqueueReportRunCommand.cs",
        "EasyStock.Application/UseCases/Reports/ListMyReportRunsQuery.cs",
        "EasyStock.Application/UseCases/Reports/GetReportRunQuery.cs",
        "EasyStock.Application/UseCases/Reports/CancelReportRunCommand.cs",

        // #2743: o webhook Pix da Efi e anonimo e roda sem usuario; a parcela e achada pelo txid do payload (o tenant e
        // descoberto por ela), e a policy RLS de parcelas_receber zera a busca sem o bypass. #3784: o controller so
        // confere a credencial e entrega ao processor, o unico que liga o bypass.
        "EasyStock.Infra.Async/Pagamentos/Webhooks/EfiPixWebhookProcessor.cs",
    };

    [Fact]
    public void Somente_Allowlist_Pode_Referenciar_O_Port_De_Bypass_De_RLS()
    {
        var root = RepoPaths.FindRepoRoot();
        var offenders = new List<string>();

        foreach (var dir in ScannedProjectDirs)
        {
            var fullDir = Path.Combine(root, dir);
            if (!Directory.Exists(fullDir)) continue;

            foreach (var file in Directory.GetFiles(fullDir, "*.cs", SearchOption.AllDirectories))
            {
                if (file.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar)) continue;
                if (file.Contains(Path.DirectorySeparatorChar + ".nuget" + Path.DirectorySeparatorChar)) continue;

                var rel = Path.GetRelativePath(root, file).Replace(Path.DirectorySeparatorChar, '/');
                if (Allowlist.Contains(rel)) continue;

                if (ReferenciaCapacidadeEmCodigo(File.ReadAllText(file)))
                    offenders.Add(rel);
            }
        }

        offenders.Should().BeEmpty(
            "IRowLevelSecurityBypass/UseRowLevelSecurityBypassAsync burlam a segunda camada de defesa do ADR-0010 e so vale para " +
            "operacoes cross-tenant POR NATUREZA. Se a sua query voltou vazia, o defeito esta no " +
            "contexto de tenant, nao na RLS — bypass ali vira vazamento entre clientes. Se o caso " +
            "for legitimo mesmo, adicione o arquivo a Allowlist com o numero da issue e o porque, " +
            "para a decisao aparecer no diff da PR (refs #1024).");
    }

    [Fact]
    public void Allowlist_NaoDeveConterArquivosQueJaNaoUsamBypass()
    {
        var root = RepoPaths.FindRepoRoot();
        var stale = new List<string>();

        foreach (var entry in Allowlist)
        {
            var fullPath = Path.Combine(root, entry.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(fullPath))
                stale.Add($"{entry} (arquivo nao existe)");
            else if (!ReferenciaCapacidadeEmCodigo(File.ReadAllText(fullPath)))
                stale.Add($"{entry} (nao referencia mais a capacidade; remova da Allowlist)");
        }

        stale.Should().BeEmpty(
            "A Allowlist deve refletir o estado real. Entrada que sobra e permissao concedida a " +
            "quem nao pediu — o proximo arquivo a ocupar aquele caminho herdaria o bypass de graca.");
    }

    /// <summary>
    /// Diretórios do módulo de notificações (N1). O motor é cross-tenant só em pontos medidos, e todos passam pela
    /// porta <c>IRowLevelSecurityBypass</c> (e pela <c>Allowlist</c> acima, com issue e motivo). Chamar
    /// <c>UseRowLevelSecurityBypass()</c> direto no DbContext esconde a decisão do diff da PR: foi o que o
    /// <c>TemplateNotificacaoRepository</c> fez e deixou o catálogo global invisível a quem estava no escopo da empresa.
    /// </summary>
    private static readonly string[] DiretoriosDoModuloDeNotificacoes =
    {
        "EasyStock.Infra.Notifications",
        "EasyStock.Infra.Postgre/Notifications",
        "EasyStock.Infra.Postgre/Repositories/Notifications",
        "EasyStock.Application/Services/Notifications",
        "EasyStock.Application/UseCases/Notifications",
    };

    [Fact]
    public void Notificacoes_nao_chamam_UseRowLevelSecurityBypass_direto()
    {
        var root = RepoPaths.FindRepoRoot();
        var offenders = new List<string>();

        foreach (var dir in DiretoriosDoModuloDeNotificacoes)
        {
            var fullDir = Path.Combine(root, dir.Replace('/', Path.DirectorySeparatorChar));
            if (!Directory.Exists(fullDir)) continue;

            foreach (var file in Directory.GetFiles(fullDir, "*.cs", SearchOption.AllDirectories))
            {
                if (file.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar)) continue;

                var chamaDireto = File.ReadAllText(file).Split('\n')
                    .Select(l => l.TrimStart())
                    .Any(l => !l.StartsWith("//") && !l.StartsWith("*") && !l.StartsWith("/*")
                              && Regex.IsMatch(l, @"\bUseRowLevelSecurityBypass(?:Async)?\s*\("));
                if (chamaDireto)
                    offenders.Add(Path.GetRelativePath(root, file).Replace(Path.DirectorySeparatorChar, '/'));
            }
        }

        offenders.Should().BeEmpty(
            "o módulo de notificações liga o bypass de RLS só pela porta IRowLevelSecurityBypass, que a Allowlist audita (N1, refs #1367)");
    }
}
