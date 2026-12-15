using EasyStock.Api.Data;
using EasyStock.Infra.Notifications.Templating;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;

namespace EasyStock.Api.UnitTests.Notifications;

/// <summary>
/// Dry-run / smoke de render — GATE pre-deploy do ADR-0030 (P0-1a). Com o publish ressuscitado
/// (fix do Add-then-Update), o avaliador + dispatcher passam a RENDERIZAR e ENVIAR templates de
/// job (fatura/assinatura) que NUNCA renderizaram em producao (o publish sempre crashava antes).
/// Este teste renderiza cada corpo de email embeddado via Scriban com um superset de variaveis e
/// garante que NAO ha erro de sintaxe Scriban (variavel ausente vira "" no Scriban — logo isto
/// pega template quebrado, nao payload incompleto). Vermelho aqui = template que dispararia
/// quebrado ao cliente na estreia.
/// </summary>
public class EmailTemplateRenderSmokeTests
{
    private static readonly string[] Templates =
    {
        // Jobs financeiros / assinatura (reativados pelo fix — maior risco customer-facing)
        "fatura_criada_email_v2", "fatura_vencendo_email_v2", "fatura_paga_email_v2",
        "fatura_vencida_email_v2", "pagamento_falhou_email_v2",
        "assinatura_expirando_email_v1", "assinatura_expirada_dunning_email_v1",
        // Collectors de estoque
        "alerta_estoque_critico_email_v1", "produto_vencendo_email_v2", "produto_vencido_email_v1",
        // Helpdesk
        "ticket_criado_email_v2", "ticket_respondido_admin_email_v2", "ticket_atribuido_email_v2",
        "sla_proximo_vencer_email_v2", "sla_violado_email_v2", "bug_fix_criado_email_v2",
        "convite_csat_email_v2",
        // Relatorios / auth
        "relatorio_pronto_email_v2", "relatorio_falhou_email_v2",
        "reset_senha_email_v2", "confirmacao_email_email_v3",
        // Catalogo de plataforma (N13)
        "convite_acesso_email_v3", "contato_alterado_email_v1", "incidente_sistema_email_v1", "prazo_estourado_email_v2", "resumo_diario_email_v1",
        // Contas a pagar e a receber (#2074)
        "conta_vencimento_email_v1",
        // Avisos da operação (#2096)
        "alerta_operacao_email_v1",
    };

    public static IEnumerable<object[]> TodosOsTemplates() => Templates.Select(t => new object[] { t });

    [Theory]
    [MemberData(nameof(TodosOsTemplates))]
    public async Task Template_de_email_renderiza_sem_erro_de_sintaxe(string codigo)
    {
        var body = EmailTemplateLoader.LoadBody(codigo);
        body.Should().NotBeNullOrWhiteSpace($"o template {codigo} deve estar embeddado");

        var renderer = new ScribanRenderer(NullLogger<ScribanRenderer>.Instance);

        // Lanca InvalidOperationException em erro de sintaxe Scriban (ver ScribanRendererTests).
        var render = await renderer.RenderizarAsync(body, VariaveisRepresentativas(), htmlEscape: true);

        render.Should().NotBeNullOrWhiteSpace($"o corpo renderizado de {codigo} nao pode sair vazio");
    }

    /// <summary>#3777: com as variáveis que a troca de e-mail manda, o botão leva ao link. Antes saía sem endereço.</summary>
    [Fact]
    public async Task Confirmacao_de_email_leva_o_link_no_botao()
    {
        const string link = "https://app.exemplo.test/#/confirmar-email?t=abc";
        var modelo = NotificacoesGlobaisSeed.BuildDefaultTemplates().Single(t => t.Codigo == "confirmacao_email_email_v1");
        modelo.Versao.Should().BeGreaterThan(2, "o seed só troca o modelo já gravado quando a versão sobe");
        var corpo = await new ScribanRenderer(NullLogger<ScribanRenderer>.Instance).RenderizarAsync(
            modelo.CorpoTemplate,
            new Dictionary<string, object?> { ["nome"] = "Ana", ["link_confirmacao"] = link, ["expira_em_horas"] = 24 }, htmlEscape: true);

        corpo.Should().Contain($"href=\"{link}\"").And.Contain("expira em 24 horas");
    }

    // Superset das variaveis usadas pelos templates. Variavel ausente vira "" no Scriban (nao
    // lanca), entao o objetivo aqui e exercitar o caminho de render, nao validar payload por tipo.
    private static Dictionary<string, object?> VariaveisRepresentativas() => new()
    {
        ["titulo"] = "Exemplo de titulo",
        ["titulo_ticket"] = "Ticket exemplo",
        ["empresaNome"] = "Acme Ltda",
        ["clienteNome"] = "Cliente Exemplo",
        ["nome"] = "Felipe",
        ["prioridade"] = "Alta",
        ["nivel"] = "N1",
        ["nivelOrigem"] = "N1",
        ["nivelDestino"] = "N2",
        ["statusAntes"] = "Aberto",
        ["statusDepois"] = "Resolvido",
        ["motivo"] = "Exemplo de motivo",
        ["severidade"] = "Media",
        ["componente"] = "Caixa",
        ["tipoSla"] = "Resposta",
        ["percentual"] = 80,
        ["minutosRestantes"] = 30,
        ["dias"] = 7,
        ["valor"] = "1.234,56",
        ["numero"] = "2026-000123",
        ["dataVencimento"] = "08/06/2026",
        ["planoNome"] = "Pro",
        ["link"] = "https://app.exemplo/x",
        ["url"] = "https://app.exemplo/x",
        ["avaliarUrl"] = "https://app.exemplo/avaliar",
    };
}
