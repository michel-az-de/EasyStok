using System.Net;
using System.Reflection;
using System.Text;
using EasyStock.Api.BackgroundServices;
using EasyStock.Api.Controllers;
using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.UseCases.Financeiro.Pagamentos;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Financeiro;
using EasyStock.Domain.Enums.Financeiro;
using EasyStock.Infra.Async.Pagamentos.Webhooks;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Infra.Postgre.Data.Interceptors;
using EasyStock.Infra.Postgre.Repositories;
using EasyStock.Infra.Postgre.Security;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace EasyStock.Infra.Postgre.IntegrationTests.Tenancy;

/// <summary>
/// #2743: o webhook Pix, o processor dele e o job horario rodam SEM usuario autenticado
/// (CurrentTenantId = Guid.Empty). <c>GetParcelaByEfiTxidAsync</c> so ignora o filtro EF; a policy RLS de
/// <c>parcelas_receber</c> (FORCE) zera as linhas, a parcela "some" e o Pix pago nunca baixa. Os tres pontos
/// de entrada precisam ligar <c>UseRowLevelSecurityBypass</c> antes da primeira query.
/// Roda como <c>rls_test_client</c> (NOSUPERUSER): o superuser ignoraria o RLS e nao provaria nada.
/// </summary>
public class ReconciliarPixSemTenantRlsTests(PostgreSqlDatabaseFixture fixture)
    : IClassFixture<PostgreSqlDatabaseFixture>
{
    [SkippableFact]
    public async Task Processor_do_webhook_sem_usuario_baixa_a_parcela_e_gera_movimento()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var (empresaId, parcelaId, txid) = await SemearParcelaComPixAsync();

        await using var db = CriarContextoSemUsuario();
        var processor = new EfiPixWebhookProcessor(CriarReconciliar(db, txid), db, new RowLevelSecurityBypass(db), NullLogger<EfiPixWebhookProcessor>.Instance);

        await processor.ProcessarAsync(Payload(txid), new Dictionary<string, string?>());

        await AssertBaixadaAsync(empresaId, parcelaId);
    }

    [SkippableFact]
    public async Task Controller_do_webhook_sem_usuario_baixa_a_parcela_e_gera_movimento()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var (empresaId, parcelaId, txid) = await SemearParcelaComPixAsync();

        await using var db = CriarContextoSemUsuario();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Efi:WebhookHmac"] = "hmac-do-teste",
            ["Efi:WebhookIps"] = "34.193.116.226",
        }).Build();
        var http = new DefaultHttpContext();
        http.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(Payload(txid)));
        http.Request.QueryString = new QueryString("?hmac=hmac-do-teste&ignorar=/pix");
        http.Connection.RemoteIpAddress = IPAddress.Parse("34.193.116.226");
        var processor = new EfiPixWebhookProcessor(CriarReconciliar(db, txid), db, new RowLevelSecurityBypass(db), NullLogger<EfiPixWebhookProcessor>.Instance);
        var controller = new WebhookPixController(config, processor, NullLogger<WebhookPixController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = http },
        };

        (await controller.Pix(CancellationToken.None)).Should().BeOfType<OkResult>();

        await AssertBaixadaAsync(empresaId, parcelaId);
    }

    [SkippableFact]
    public async Task Job_de_reconciliacao_sem_usuario_baixa_a_parcela_e_gera_movimento()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var (empresaId, parcelaId, txid) = await SemearParcelaComPixAsync();

        var efi = Substitute.For<IEfiPixService>();
        efi.ConsultarCobrancaAsync(txid, Arg.Any<CancellationToken>()).Returns(
            new EfiCobrancaStatusResult(txid, EfiCobrancaStatus.Concluida, 100m, 100m, PagoEm: DateTime.UtcNow));
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddScoped(_ => CriarContextoSemUsuario());
        services.AddScoped<IUnitOfWork>(sp => sp.GetRequiredService<EasyStockDbContext>());
        services.AddScoped<IContaReceberRepository, ContaReceberRepository>();
        services.AddScoped<ICaixaRepository, CaixaRepository>();
        services.AddScoped(_ => efi);
        services.AddScoped<ReconciliarPixParcelaReceberUseCase>();
        await using var provider = services.BuildServiceProvider();
        var job = new ContaReceberPixReconciliacaoJob(provider, NullLogger<ContaReceberPixReconciliacaoJob>.Instance);

        var processar = typeof(ContaReceberPixReconciliacaoJob)
            .GetMethod("ProcessarAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        await (Task)processar.Invoke(job, [CancellationToken.None])!;

        await AssertBaixadaAsync(empresaId, parcelaId);
    }

    // #4032: a parcela ja quitada na mao nao grava pagamento com o txid; o dinheiro fica no evento, uma vez so.
    [SkippableFact]
    public async Task Pix_de_parcela_ja_quitada_grava_um_so_excedente_e_nenhum_movimento()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var (empresaId, _, txid) = await SemearParcelaComPixAsync(quitada: true);

        for (var rodada = 0; rodada < 2; rodada++)
        {
            await using var db = CriarContextoSemUsuario();
            var processor = new EfiPixWebhookProcessor(CriarReconciliar(db, txid), db, new RowLevelSecurityBypass(db), NullLogger<EfiPixWebhookProcessor>.Instance);
            await processor.ProcessarAsync(Payload(txid), new Dictionary<string, string?>());
        }

        await using var leitura = CriarContextoSemUsuario();
        using var bypass = leitura.UseRowLevelSecurityBypass();
        var eventos = await leitura.ContasFinanceirasEventos.IgnoreQueryFilters().AsNoTracking()
            .Where(e => e.EmpresaId == empresaId).ToListAsync();
        eventos.Should().ContainSingle().Which.Descricao.Should().Contain("excedente").And.Contain(txid);
        (await leitura.MovimentosCaixa.IgnoreQueryFilters().AsNoTracking().CountAsync(m => m.EmpresaId == empresaId))
            .Should().Be(0);
    }

    private static string Payload(string txid) =>
        "{\"pix\":[{\"txid\":\"" + txid + "\",\"valor\":\"100.00\"}]}";

    // #3784: o valor do corpo nao vale; a conciliacao pergunta a Efi, que confirma os 100 pagos.
    private static ReconciliarPixParcelaReceberUseCase CriarReconciliar(EasyStockDbContext db, string txid)
    {
        var efi = Substitute.For<IEfiPixService>();
        efi.ConsultarCobrancaAsync(txid, Arg.Any<CancellationToken>()).Returns(
            new EfiCobrancaStatusResult(txid, EfiCobrancaStatus.Concluida, 100m, 100m, PagoEm: DateTime.UtcNow));
        return new(new ContaReceberRepository(db), new CaixaRepository(db), efi, db, NullLogger<ReconciliarPixParcelaReceberUseCase>.Instance);
    }

    // Como o escopo do webhook/job: rls_test_client (sujeito a RLS), interceptor e usuario nao autenticado.
    private EasyStockDbContext CriarContextoSemUsuario()
    {
        var options = new DbContextOptionsBuilder<EasyStockDbContext>()
            .UseNpgsql(fixture.RlsClientConnectionString)
            .AddInterceptors(new SetTenantOnConnectionInterceptor())
            .Options;
        return new EasyStockDbContext(options, Substitute.For<ICurrentUserAccessor>());
    }

    private async Task<(Guid EmpresaId, Guid ParcelaId, string Txid)> SemearParcelaComPixAsync(bool quitada = false)
    {
        await fixture.ResetDatabaseAsync();
        var empresaId = Guid.NewGuid();
        var txid = $"cr{Guid.NewGuid():N}";

        await using var db = CriarContextoSemUsuario();
        using var _ = db.UseRowLevelSecurityBypass();
        db.Empresas.Add(new Empresa
        {
            Id = empresaId, Nome = "Emp Pix", Documento = empresaId.ToString("N")[..14],
            CriadoEm = DateTime.UtcNow, AlteradoEm = DateTime.UtcNow,
        });
        var categoria = CategoriaFinanceira.Criar(empresaId, "Rec", TipoCategoriaFinanceira.Receita);
        db.CategoriasFinanceiras.Add(categoria);
        var conta = ContaReceber.Criar(empresaId, null, categoria.Id, "Encomenda Pix", DateTime.UtcNow.Date.AddDays(-10));
        conta.AdicionarParcela(1, 100m, DateTime.UtcNow.Date.AddDays(5));
        conta.Emitir();
        var parcela = conta.Parcelas.Single();
        parcela.AssociarPix(txid, "copia-cola", "qr", DateTime.UtcNow.AddDays(1));
        if (quitada)
            parcela.RegistrarPagamento(PagamentoParcela.CriarConfirmado(empresaId, TipoLadoFinanceiro.Receber,
                100m, "pix", DateTime.UtcNow), DateTime.UtcNow);
        db.ContasReceber.Add(conta);
        await db.SaveChangesAsync();
        return (empresaId, parcela.Id, txid);
    }

    private async Task AssertBaixadaAsync(Guid empresaId, Guid parcelaId)
    {
        await using var leitura = CriarContextoSemUsuario();
        using var _ = leitura.UseRowLevelSecurityBypass();
        var parcela = await leitura.ParcelasReceber.IgnoreQueryFilters().AsNoTracking().SingleAsync(p => p.Id == parcelaId);
        parcela.Status.Should().Be(StatusParcela.Paga, "o Pix pago sem usuario logado precisa baixar a parcela");
        var movimentos = await leitura.MovimentosCaixa.IgnoreQueryFilters().AsNoTracking()
            .Where(m => m.EmpresaId == empresaId && m.Tipo == "entrada").ToListAsync();
        movimentos.Should().ContainSingle("a baixa do Pix gera um movimento de caixa");
    }
}
