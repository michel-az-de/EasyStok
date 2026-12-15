using System.Net;
using System.Text;
using EasyStock.Api.Controllers;
using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.UseCases.Financeiro.Pagamentos;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Enums;
using EasyStock.Infra.Postgre.Security;
using FluentAssertions;
using EasyStock.Infra.Async.Pagamentos.Webhooks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace EasyStock.Infra.Postgre.IntegrationTests.Pagamentos;

/// <summary>
/// Webhook Pix E2E contra Postgres real: valida camadas do controller
/// (credencial da Efi: hmac da URL e IP de origem, #3784) + processor (valor parcial, sobrepagamento,
/// idempotencia). Diferente dos testes de processor isolado: estes exercitam o
/// <see cref="WebhookPixController.Pix"/> com <see cref="DefaultHttpContext"/>
/// e dependencias reais (repos contra DB).
/// </summary>
public class WebhookPixControllerE2ETests(PostgreSqlDatabaseFixture fixture)
    : IClassFixture<PostgreSqlDatabaseFixture>
{
    private const string WebhookHmac = "hmac-super-secreto-teste-42";
    private const string IpDaEfi = "34.193.116.226";

    [SkippableFact]
    public async Task Txid_de_cobranca_de_assinatura_antiga_responde_200_sem_alterar_nada()
    {
        // Poda P02: a cobranca de assinatura SaaS saiu. Txid antigo (sem prefixo "cr")
        // responde 200 para o Efi parar de retentar, sem excecao e sem renovar nada.
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        await fixture.ResetDatabaseAsync();

        var txid = $"E2E-{Guid.NewGuid():N}";
        var dataFimInicial = DateTime.UtcNow.AddDays(5);
        var (empresaId, _) = await SeedAsync(txid, valor: 100m, dataFimAssinatura: dataFimInicial);

        var payload = BuildPayloadJson([(txid, "100.00")]);

        var controller = CriarController();
        ConfigurarRequest(controller, payload, WebhookHmac, IpDaEfi);

        var result = await controller.Pix(CancellationToken.None);
        result.Should().BeOfType<OkResult>();

        await using var assert = fixture.CreateDbContext();
        var cobranca = await assert.CobrancasAssinatura.AsNoTracking()
            .IgnoreQueryFilters().FirstAsync(c => c.Txid == txid);
        var assinatura = await assert.AssinaturasEmpresa.AsNoTracking()
            .IgnoreQueryFilters().FirstAsync(a => a.EmpresaId == empresaId);

        cobranca.Status.Should().Be(StatusCobranca.Pendente);
        assinatura.DataFim.Should().BeCloseTo(dataFimInicial, TimeSpan.FromSeconds(2));
    }

    [SkippableFact]
    public async Task Hmac_errado_retorna_401()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        await fixture.ResetDatabaseAsync();

        var txid = $"E2E-{Guid.NewGuid():N}";
        await SeedAsync(txid, valor: 100m, dataFimAssinatura: DateTime.UtcNow.AddDays(5));

        var payload = BuildPayloadJson([(txid, "100.00")]);

        var controller = CriarController();
        ConfigurarRequest(controller, payload, "outro-hmac", IpDaEfi);

        var result = await controller.Pix(CancellationToken.None);
        result.Should().BeOfType<UnauthorizedResult>();

        await using var assert = fixture.CreateDbContext();
        var cobranca = await assert.CobrancasAssinatura.AsNoTracking()
            .IgnoreQueryFilters().FirstAsync(c => c.Txid == txid);
        cobranca.Status.Should().Be(StatusCobranca.Pendente, "hmac errado nao deve processar nada");
    }

    [SkippableFact]
    public async Task Ip_fora_da_lista_da_Efi_retorna_401()
    {
        // O hmac vai na URL e pode parar em log de proxy: fora do IP da Efi ele sozinho nao basta.
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        await fixture.ResetDatabaseAsync();

        var txid = $"E2E-{Guid.NewGuid():N}";
        await SeedAsync(txid, valor: 100m, dataFimAssinatura: DateTime.UtcNow.AddDays(5));

        var payload = BuildPayloadJson([(txid, "100.00")]);

        var controller = CriarController();
        ConfigurarRequest(controller, payload, WebhookHmac, "203.0.113.7");

        var result = await controller.Pix(CancellationToken.None);
        result.Should().BeOfType<UnauthorizedResult>();
    }

    // ─────────────────────────────────────────────────────────────────────────

    private async Task<(Guid empresaId, Guid cobrancaId)> SeedAsync(
        string txid, decimal valor, DateTime dataFimAssinatura)
    {
        await using var ctx = fixture.CreateDbContext();
        var empresaId = Guid.NewGuid();
        var cobrancaId = Guid.NewGuid();
        var assinaturaId = Guid.NewGuid();
        var planoId = Guid.NewGuid();
        var now = DateTime.UtcNow;

        ctx.Empresas.Add(new Empresa
        {
            Id = empresaId,
            Nome = "Empresa Teste Webhook Pix",
            Documento = empresaId.ToString("N")[..14],
            CriadoEm = now,
            AlteradoEm = now,
        });

        ctx.Planos.Add(new Plano
        {
            Id = planoId,
            Nome = "Plano Teste",
            PrecoMensal = valor,
            LimiteLojas = 1,
            LimiteUsuarios = 5,
            LimiteProdutos = 1000,
            LimiteGeracoesIaMensais = 0,
            Ativo = true,
            CriadoEm = now,
        });

        ctx.AssinaturasEmpresa.Add(new AssinaturaEmpresa
        {
            Id = assinaturaId,
            EmpresaId = empresaId,
            PlanoId = planoId,
            DataInicio = now.AddDays(-25),
            DataFim = dataFimAssinatura,
            Status = StatusAssinatura.Ativa,
            CriadoEm = now.AddDays(-25),
            AlteradoEm = now.AddDays(-25),
        });

        ctx.CobrancasAssinatura.Add(new CobrancaAssinatura
        {
            Id = cobrancaId,
            EmpresaId = empresaId,
            AssinaturaId = assinaturaId,
            Txid = txid,
            Valor = valor,
            PixCopiaCola = "00020126...test",
            QrCodeBase64 = "test-qr",
            Status = StatusCobranca.Pendente,
            CriadoEm = now,
            ExpiracaoEm = now.AddHours(1),
        });

        await ctx.SaveChangesAsync();
        return (empresaId, cobrancaId);
    }

    private WebhookPixController CriarController()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Efi:WebhookHmac"] = WebhookHmac,
                ["Efi:WebhookIps"] = IpDaEfi,
            })
            .Build();

        var ctx = fixture.CreateDbContext();

        var reconciliarPixUc = new ReconciliarPixParcelaReceberUseCase(
            Substitute.For<IContaReceberRepository>(),
            Substitute.For<ICaixaRepository>(),
            Substitute.For<IEfiPixService>(),
            ctx,
            NullLogger<ReconciliarPixParcelaReceberUseCase>.Instance);

        return new WebhookPixController(
            config,
            new EfiPixWebhookProcessor(reconciliarPixUc, ctx, new RowLevelSecurityBypass(ctx), NullLogger<EfiPixWebhookProcessor>.Instance),
            NullLogger<WebhookPixController>.Instance);
    }

    // A Efi chama a URL cadastrada (?hmac=...&ignorar=) a partir do IP dela; o corpo nao e assinado.
    private static void ConfigurarRequest(WebhookPixController controller, string body, string hmac, string ip)
    {
        var httpCtx = new DefaultHttpContext();
        httpCtx.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body));
        httpCtx.Request.QueryString = new QueryString($"?hmac={Uri.EscapeDataString(hmac)}&ignorar=/pix");
        httpCtx.Connection.RemoteIpAddress = IPAddress.Parse(ip);
        httpCtx.Request.ContentType = "application/json";

        controller.ControllerContext = new ControllerContext { HttpContext = httpCtx };
    }

    private static string BuildPayloadJson(IEnumerable<(string txid, string valor)> items)
    {
        var entries = string.Join(",", items.Select(it =>
            $"{{\"txid\":\"{it.txid}\",\"valor\":\"{it.valor}\"}}"));
        return $"{{\"pix\":[{entries}]}}";
    }
}
