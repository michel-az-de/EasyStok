using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using EasyStock.Application.Common;
using EasyStock.Application.Ports.Output;
using EasyStock.Application.UseCases.AlterarAgendamentoPedido;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Mobile;
using EasyStock.Domain.Entities.Storefront;
using EasyStock.Domain.Enums;
using EasyStock.Infra.Postgre.Data;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StorefrontEntity = EasyStock.Domain.Entities.Storefront.Storefront;

namespace EasyStock.Api.IntegrationTests.Mobile;

/// <summary>
/// Bateria negativa do agendamento na API (login do app sujeito a RLS). Cada teste afirma o comportamento CORRETO.
/// </summary>
[Collection("MobileE2E")]
public class NegAgendamentoApiE2ETests(MobileE2EFixture fixture)
{
    private static DateOnly DiaFuturo => HorarioBrasil.DataOperacional(DateTime.UtcNow).AddDays(3);

    // ── Sync mobile ─────────────────────────────────────────────────

    [SkippableFact]
    public async Task N37_B01_cancelamento_pelo_celular_libera_a_vaga()
    {
        var a = await AparelhoAsync();
        var orderId = "neg_" + Guid.NewGuid().ToString("N")[..20];
        var criado = DateTime.UtcNow.AddMinutes(-5);
        await EnviarAsync(a, orderId, "aguardando", criado, criado, null);
        var pedido = await PedidoUnicoAsync(a.Empresa, orderId);
        pedido.Origem.Should().Be("mobile", "precondicao: pedido nascido no aparelho");
        var casa = await VitrineAsync(a.Empresa, capacidade: 1);
        using (var scope = fixture.Factory!.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<EasyStockDbContext>().SetMobileTenantContext(a.Empresa);
            var troca = await scope.ServiceProvider.GetRequiredService<TrocarJanelaPedidoUseCase>()
                .ExecuteAsync(new(a.Empresa, pedido.Id, casa.Janela, DiaFuturo));
            troca!.Alterado.Should().BeTrue("precondicao: o Console deu vaga ao pedido");
        }
        await EnviarAsync(a, orderId, "cancelado", criado, DateTime.UtcNow.AddSeconds(5), null);
        (await PedidoUnicoAsync(a.Empresa, orderId)).Status.Should().Be("cancelado", "precondicao: o cancelamento chegou ao ERP");
        var vaga = await LerAsync(db => db.VagasOcupadas.IgnoreQueryFilters().AsNoTracking().SingleAsync(v => v.PedidoId == pedido.Id));
        vaga.LiberadoEm.Should().NotBeNull("I2: pedido cancelado nao pode segurar vaga");
    }

    [SkippableFact]
    public async Task N38_sync_com_agenda_passada_reenviado_nao_duplica()
    {
        var a = await AparelhoAsync();
        var orderId = "neg_" + Guid.NewGuid().ToString("N")[..20];
        var criado = DateTime.UtcNow.AddHours(-3);
        var passada = DateTime.UtcNow.AddHours(-1);
        for (var i = 0; i < 3; i++) await EnviarAsync(a, orderId, "aguardando", criado, criado.AddSeconds(i), passada);
        (await PedidoUnicoAsync(a.Empresa, orderId)).AgendadoParaEm.Should().BeNull("agenda vencida nao agenda no ERP");
    }

    [SkippableFact]
    public async Task N39_reenvio_sem_o_campo_preserva_a_agenda()
    {
        var a = await AparelhoAsync();
        var orderId = "neg_" + Guid.NewGuid().ToString("N")[..20];
        var criado = DateTime.UtcNow.AddMinutes(-5);
        var s1 = HorarioBrasil.InstanteUtc(DiaFuturo, new(14, 0));
        await EnviarAsync(a, orderId, "aguardando", criado, criado, s1);
        await EnviarAsync(a, orderId, "aguardando", criado, DateTime.UtcNow.AddSeconds(5), null);
        (await PedidoUnicoAsync(a.Empresa, orderId)).AgendadoParaEm.Should().Be(s1);
        (await AgendaNoEspelhoAsync(orderId)).Should().Be(s1);
    }

    [SkippableFact]
    public async Task N39_B08_reenvio_com_outra_data_atualiza_o_ERP()
    {
        var a = await AparelhoAsync();
        var orderId = "neg_" + Guid.NewGuid().ToString("N")[..20];
        var criado = DateTime.UtcNow.AddMinutes(-5);
        var s1 = HorarioBrasil.InstanteUtc(DiaFuturo, new(14, 0));
        var s2 = s1.AddDays(2);
        await EnviarAsync(a, orderId, "aguardando", criado, criado, s1);
        (await PedidoUnicoAsync(a.Empresa, orderId)).AgendadoParaEm.Should().Be(s1, "precondicao: criado com S1");
        await EnviarAsync(a, orderId, "aguardando", criado, DateTime.UtcNow.AddSeconds(5), s2);
        (await AgendaNoEspelhoAsync(orderId)).Should().Be(s2, "precondicao: o espelho mobile aceitou S2");
        (await PedidoUnicoAsync(a.Empresa, orderId)).AgendadoParaEm.Should().Be(s2, "o Pedido do ERP deve acompanhar");
    }

    // ── API do ERP ──────────────────────────────────────────────────

    [SkippableFact]
    public async Task N26_status_invalido_e_erro_de_validacao()
    {
        var c = await ErpAsync();
        using var api = Api(c.Empresa);
        using var http = api.CreateClient();
        var r = await http.PatchAsJsonAsync($"/api/pedidos/{c.Pedido}/status", new { status = "banana" });
        await DeveSerAsync(r, HttpStatusCode.BadRequest, HttpStatusCode.UnprocessableEntity);
        (await PedidoAsync(c.Pedido)).Status.Should().Be(c.Status);
    }

    [SkippableFact]
    public async Task N27_agendamento_valido_responde_200()
    {
        var c = await ErpAsync();
        using var api = Api(c.Empresa);
        using var http = api.CreateClient();
        var nova = HorarioBrasil.InstanteUtc(DiaFuturo.AddDays(2), new(14, 0));
        var r = await http.PatchAsJsonAsync($"/api/pedidos/{c.Pedido}/agendamento", new { agendadoParaEm = nova });
        await DeveSerAsync(r, HttpStatusCode.OK);
        (await PedidoAsync(c.Pedido)).AgendadoParaEm.Should().Be(nova);
    }

    [SkippableTheory]
    [InlineData("{}")]
    [InlineData("{\"agendadoPara\":\"2026-12-20T15:00:00Z\"}")]
    public async Task N28_corpo_sem_agendadoParaEm_e_400_e_preserva_a_agenda(string corpo)
    {
        var c = await ErpAsync();
        using var api = Api(c.Empresa);
        using var http = api.CreateClient();
        var r = await http.PatchAsync($"/api/pedidos/{c.Pedido}/agendamento", Json(corpo));
        var texto = await r.Content.ReadAsStringAsync();
        var depois = (await PedidoAsync(c.Pedido)).AgendadoParaEm;
        r.StatusCode.Should().Be(HttpStatusCode.BadRequest, $"corpo {corpo}; agenda antes {c.Agenda:o}, depois {depois:o}; resposta {Corte(texto)}");
        depois.Should().Be(c.Agenda);
    }

    [SkippableTheory]
    [InlineData("sem_data")]
    [InlineData("janela_vazia")]
    [InlineData("data_br")]
    public async Task N29_payload_invalido_na_troca_de_janela(string caso)
    {
        var c = await ErpAsync();
        var casa = await VitrineAsync(c.Empresa, 5);
        var corpo = caso switch
        {
            "sem_data" => $"{{\"janelaId\":\"{casa.Janela}\"}}",
            "janela_vazia" => $"{{\"janelaId\":\"{Guid.Empty}\",\"data\":\"{DiaFuturo:yyyy-MM-dd}\"}}",
            _ => $"{{\"janelaId\":\"{casa.Janela}\",\"data\":\"{DiaFuturo:dd'/'MM'/'yyyy}\"}}",
        };
        using var api = Api(c.Empresa);
        using var http = api.CreateClient();
        var r = await http.PatchAsync($"/api/pedidos/{c.Pedido}/janela", Json(corpo));
        await DeveSerAsync(r, HttpStatusCode.BadRequest, HttpStatusCode.UnprocessableEntity);
        (await PedidoAsync(c.Pedido)).AgendadoParaEm.Should().Be(c.Agenda);
        (await VagasAsync(c.Pedido)).Should().Be(0);
        var valido = await http.PatchAsJsonAsync($"/api/pedidos/{c.Pedido}/janela", new { janelaId = casa.Janela, data = DiaFuturo.ToString("yyyy-MM-dd") });
        await DeveSerAsync(valido, HttpStatusCode.OK);
    }

    [SkippableFact]
    public async Task N46_outro_tenant_nao_enxerga_nem_altera_pedido_alheio()
    {
        var a = await ErpAsync();
        var b = await ErpAsync();
        var vitrineA = await VitrineAsync(a.Empresa, 5);
        await VitrineAsync(b.Empresa, 5);
        using var api = Api(b.Empresa);
        using var http = api.CreateClient();
        var nova = HorarioBrasil.InstanteUtc(DiaFuturo.AddDays(2), new(14, 0));
        var dia = DiaFuturo.ToString("yyyy-MM-dd");
        var negados = new[] { HttpStatusCode.NotFound, HttpStatusCode.Forbidden };
        await DeveSerAsync(await http.GetAsync($"/api/pedidos/{a.Pedido}/janelas"), negados);
        await DeveSerAsync(await http.PatchAsJsonAsync($"/api/pedidos/{a.Pedido}/janela", new { janelaId = vitrineA.Janela, data = dia }), negados);
        await DeveSerAsync(await http.PatchAsJsonAsync($"/api/pedidos/{a.Pedido}/agendamento", new { agendadoParaEm = nova }), negados);
        await DeveSerAsync(await http.PatchAsJsonAsync($"/api/pedidos/{a.Pedido}/janela", new { janelaId = vitrineA.Janela, data = dia, empresaId = a.Empresa }), negados);
        await DeveSerAsync(await http.PatchAsJsonAsync($"/api/pedidos/{a.Pedido}/agendamento", new { agendadoParaEm = nova, empresaId = a.Empresa }), negados);
        var cruzada = await http.PatchAsJsonAsync($"/api/pedidos/{b.Pedido}/janela", new { janelaId = vitrineA.Janela, data = dia });
        await DeveSerAsync(cruzada, HttpStatusCode.BadRequest, HttpStatusCode.UnprocessableEntity);
        (await cruzada.Content.ReadAsStringAsync()).Should().Contain("indispon");
        (await PedidoAsync(a.Pedido)).AgendadoParaEm.Should().Be(a.Agenda);
        (await VagasAsync(a.Pedido)).Should().Be(0);
        (await VagasAsync(b.Pedido)).Should().Be(0);
    }

    // ── Apoio ───────────────────────────────────────────────────────

    private sealed record Aparelho(Guid Empresa, string DeviceId, HttpClient Http);
    private sealed record Erp(Guid Empresa, Guid Pedido, string Status, DateTime Agenda);
    private sealed record Vitrine(Guid Janela);

    private async Task<Aparelho> AparelhoAsync()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresa, loja) = await fixture.SeedEmpresaELojaAsync();
        var d = await fixture.SeedMobileDeviceAsync(empresa, loja);
        return new(empresa, d.DeviceId, fixture.CreateMobileClient(d.ApiKey));
    }

    private static async Task EnviarAsync(Aparelho a, string orderId, string status, DateTime criado, DateTime alterado, DateTime? agenda)
    {
        var payload = new Dictionary<string, object?>
        {
            ["id"] = orderId,
            ["clientSnapshot"] = new { name = "Cliente Neg" },
            ["items"] = new[] { new { productId = "prod-neg", name = "Marmita", emoji = "m", unit = "un", qty = 1, unitPrice = 10m } },
            ["total"] = 10m,
            ["status"] = status,
            ["createdAt"] = Ms(criado),
            ["updatedAt"] = Ms(alterado),
        };
        if (agenda is { } quando) payload["scheduledDeliveryAt"] = Ms(quando);
        var mutacao = new { id = "mut_" + Guid.NewGuid(), deviceId = a.DeviceId, type = "order.upsert", payload, ts = Ms(DateTime.UtcNow) };
        var r = await a.Http.PostAsJsonAsync("/api/mobile/sync", new { deviceId = a.DeviceId, operatorName = "Neg", mutations = new[] { mutacao } });
        r.StatusCode.Should().Be(HttpStatusCode.OK, await r.Content.ReadAsStringAsync());
    }

    private static long Ms(DateTime utc) => new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToUnixTimeMilliseconds();
    private static StringContent Json(string corpo) => new(corpo, Encoding.UTF8, "application/json");
    private static string Corte(string texto) => texto.Length > 400 ? texto[..400] : texto;

    private static async Task DeveSerAsync(HttpResponseMessage r, params HttpStatusCode[] esperados)
    {
        var corpo = await r.Content.ReadAsStringAsync();
        r.StatusCode.Should().BeOneOf(esperados, $"{r.RequestMessage!.Method} {r.RequestMessage.RequestUri!.AbsolutePath} respondeu {Corte(corpo)}");
    }

    private async Task<T> LerAsync<T>(Func<EasyStockDbContext, Task<T>> consulta)
    {
        using var scope = fixture.Factory!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
        using var semRls = db.UseRowLevelSecurityBypass();
        return await consulta(db);
    }

    private async Task<Pedido> PedidoUnicoAsync(Guid empresa, string orderId)
    {
        var lista = await LerAsync(db => db.Pedidos.IgnoreQueryFilters().AsNoTracking()
            .Where(p => p.EmpresaId == empresa && p.MobileOrderId == orderId).ToListAsync());
        lista.Should().ContainSingle("o pedido do aparelho vira exatamente um Pedido do ERP");
        return lista[0];
    }

    private Task<DateTime?> AgendaNoEspelhoAsync(string orderId) => LerAsync(db => db.Set<Order>().IgnoreQueryFilters()
        .Where(o => o.Id == orderId).Select(o => o.ScheduledDeliveryAt).SingleAsync());

    private Task<Pedido> PedidoAsync(Guid id) => LerAsync(db => db.Pedidos.IgnoreQueryFilters().AsNoTracking().SingleAsync(p => p.Id == id));

    private Task<int> VagasAsync(Guid pedido) => LerAsync(db => db.VagasOcupadas.IgnoreQueryFilters().CountAsync(v => v.PedidoId == pedido));

    private async Task<Erp> ErpAsync()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresa, _) = await fixture.SeedEmpresaELojaAsync();
        var pedido = Pedido.Criar(empresa);
        var agenda = HorarioBrasil.InstanteUtc(DiaFuturo, new(10, 0));
        pedido.AgendadoParaEm = agenda;
        await LerAsync(async db => { db.Pedidos.Add(pedido); return await db.SaveChangesAsync(); });
        return new(empresa, pedido.Id, pedido.Status, agenda);
    }

    private async Task<Vitrine> VitrineAsync(Guid empresa, int capacidade)
    {
        var sf = StorefrontEntity.Criar(empresa, $"neg-{Guid.NewGuid():N}", "Neg agendamento", 0);
        sf.Ativar();
        var janela = JanelaEntrega.Criar(sf.Id, (int)DiaFuturo.DayOfWeek, new(15, 0), new(16, 0), capacidade, "Tarde");
        await LerAsync(async db => { db.Storefronts.Add(sf); db.JanelasEntrega.Add(janela); return await db.SaveChangesAsync(); });
        return new(janela.Id);
    }

    private WebApplicationFactory<Program> Api(Guid empresa) => fixture.Factory!.WithWebHostBuilder(b =>
        b.ConfigureTestServices(services =>
        {
            foreach (var d in services.Where(d => d.ServiceType == typeof(ICurrentUserAccessor)).ToList()) services.Remove(d);
            services.AddSingleton<ICurrentUserAccessor>(new Operadora(empresa));
            services.AddAuthentication(o =>
                {
                    o.DefaultAuthenticateScheme = AuthDeTeste.Esquema;
                    o.DefaultChallengeScheme = AuthDeTeste.Esquema;
                })
                .AddScheme<AuthenticationSchemeOptions, AuthDeTeste>(AuthDeTeste.Esquema, _ => { });
        }));

    private sealed class Operadora(Guid empresa) : ICurrentUserAccessor
    {
        private static readonly Guid Usuario = Guid.Parse("a1a1a1a1-0000-0000-0000-000000000001");
        public Guid EmpresaId => empresa;
        public bool IsAuthenticated => true;
        public Guid UsuarioId => Usuario;
        public NivelAcesso Nivel => NivelAcesso.Admin;
        public bool TemPermissao(Permissao permissao) => true;
    }

    private sealed class AuthDeTeste(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger,
        UrlEncoder encoder, ICurrentUserAccessor usuario)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string Esquema = "NegAuth";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var claims = new[]
            {
                new Claim(ClaimTypes.NameIdentifier, usuario.UsuarioId.ToString()),
                new Claim(ClaimTypes.Name, "Operadora"),
                new Claim("sub", usuario.UsuarioId.ToString()),
                new Claim("empresaId", usuario.EmpresaId.ToString()),
                new Claim("nivel", usuario.Nivel.ToString()),
            };
            var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, Esquema));
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, Esquema)));
        }
    }
}
