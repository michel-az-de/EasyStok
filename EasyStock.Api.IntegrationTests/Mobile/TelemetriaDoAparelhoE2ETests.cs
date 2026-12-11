using System.Data.Common;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using EasyStock.Api.Mobile.DTOs;
using EasyStock.Api.Mobile.Services;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Mobile;
using EasyStock.Domain.Services;
using EasyStock.Infra.Postgre.Data;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.Tokens;

namespace EasyStock.Api.IntegrationTests.Mobile;

/// <summary>
/// #3713 (fase 1 do sincronismo unico, ADR-0073): o servidor guarda por aparelho o cursor do pull, a hora do
/// ultimo pull e push, o tamanho do lote, o atraso de envio, a fila e a versao de cache. Nada disso muda o sync.
/// A gravacao do pull e do heartbeat e em segundo plano ou fora do caminho critico: os testes esperam com prazo.
/// </summary>
[Collection("MobileE2E")]
public class TelemetriaDoAparelhoE2ETests(MobileE2EFixture fixture)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly TimeSpan Prazo = TimeSpan.FromSeconds(5);

    [SkippableFact]
    public async Task Pull_grava_cursor_e_hora_do_ultimo_pull()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresa, loja) = await fixture.SeedEmpresaELojaAsync();
        var a = await fixture.SeedMobileDeviceAsync(empresa, loja);
        var cursor = DateTimeOffset.UtcNow.AddMinutes(-3).ToUnixTimeMilliseconds();

        var resp = await fixture.CreateMobileClient(a.ApiKey).GetAsync($"/api/mobile/sync/pull?since={cursor}&deviceId={a.DeviceId}");
        resp.StatusCode.Should().Be(HttpStatusCode.OK, await resp.Content.ReadAsStringAsync());

        var d = await EsperarAsync(a.DeviceId, x => x.LastPullAt is not null);
        d.PullCursor.Should().Be(cursor);
        d.LastPullAt.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(30));
        d.LastPushAt.Should().BeNull("o pull nao mexe nas colunas do push");
    }

    [SkippableFact]
    public async Task Push_grava_tamanho_do_lote_e_atraso_das_mutacoes_aceitas()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresa, loja) = await fixture.SeedEmpresaELojaAsync();
        var a = await fixture.SeedMobileDeviceAsync(empresa, loja);
        var agora = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        var resp = await PushAsync(a, Mutacao(a, agora - 20_000), Mutacao(a, agora - 4_000));
        resp.GetProperty("acceptedIds").GetArrayLength().Should().Be(2, resp.ToString());

        var d = await EsperarAsync(a.DeviceId, x => x.LastPushAt is not null);
        d.LastPushTamanho.Should().Be(2);
        d.LastPushAtrasoMs.Should().BeInRange(19_000, 60_000, "o maior atraso das aceitas");
        d.LastPushReenviadas.Should().Be(0);
        d.LastPushAt.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(30));
    }

    [SkippableFact]
    public async Task Push_reenviado_conta_reenviadas_e_nao_infla_o_atraso()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresa, loja) = await fixture.SeedEmpresaELojaAsync();
        var a = await fixture.SeedMobileDeviceAsync(empresa, loja);
        var agora = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var antiga = Mutacao(a, agora - 600_000);
        (await PushAsync(a, antiga)).GetProperty("acceptedIds").GetArrayLength().Should().Be(1);

        var resp = await PushAsync(a, antiga, Mutacao(a, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - 1_000));
        resp.GetProperty("acceptedIds").GetArrayLength().Should().Be(2, resp.ToString());

        var d = await EsperarAsync(a.DeviceId, x => x.LastPushReenviadas == 1);
        d.LastPushTamanho.Should().Be(2);
        d.LastPushAtrasoMs.Should().BeLessThan(60_000, "a reenviada tem Ts de 10 minutos atras e nao entra na medida");
    }

    [SkippableFact]
    public async Task Heartbeat_com_chave_valida_grava_fila_e_versao_de_cache()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresa, loja) = await fixture.SeedEmpresaELojaAsync();
        var a = await fixture.SeedMobileDeviceAsync(empresa, loja);
        var outro = await fixture.SeedMobileDeviceAsync(empresa, loja);

        // O DeviceId do corpo aponta o OUTRO aparelho: a linha escolhida e a da chave, nunca a do corpo.
        var resp = await HeartbeatAsync(a.ApiKey, outro.DeviceId, cache: "cdb-v9-teste", fila: 7);
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var d = await EsperarAsync(a.DeviceId, x => x.QueueSize is not null);
        d.QueueSize.Should().Be(7);
        d.CacheVersion.Should().Be("cdb-v9-teste");
        (await LerAsync(outro.DeviceId)).QueueSize.Should().BeNull("o DeviceId do corpo nao escolhe a linha");
    }

    [SkippableFact]
    public async Task Heartbeat_com_chave_falsa_responde_igual_e_nao_grava()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresa, loja) = await fixture.SeedEmpresaELojaAsync();
        var a = await fixture.SeedMobileDeviceAsync(empresa, loja);

        var resp = await HeartbeatAsync("tk-falsa-" + Guid.NewGuid(), a.DeviceId, cache: "cdb-falso", fila: 99);

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        (await resp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("received").GetBoolean().Should().BeTrue();
        var d = await LerAsync(a.DeviceId);
        d.QueueSize.Should().BeNull();
        d.CacheVersion.Should().BeNull();
    }

    [SkippableFact]
    public async Task Heartbeat_com_chave_revogada_nao_grava()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresa, loja) = await fixture.SeedEmpresaELojaAsync();
        var a = await fixture.SeedMobileDeviceAsync(empresa, loja, revoked: true);

        var resp = await HeartbeatAsync(a.ApiKey, a.DeviceId, cache: "cdb-revogado", fila: 5);

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var d = await LerAsync(a.DeviceId);
        d.QueueSize.Should().BeNull();
        d.CacheVersion.Should().BeNull();
    }

    [SkippableFact]
    public async Task Pull_dentro_do_minuto_do_last_seen_grava_o_cursor_e_so_uma_vez_por_minuto()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresa, loja) = await fixture.SeedEmpresaELojaAsync();
        var a = await fixture.SeedMobileDeviceAsync(empresa, loja);
        // O app chama push e pending-commands antes do pull: o last_seen ja esta fresco e o corte dele nao vale para o pull.
        await GravarDiretoAsync(a.DeviceId, d => { d.LastSeenAt = DateTime.UtcNow; d.LastSeenIp = ""; });
        var cliente = fixture.CreateMobileClient(a.ApiKey);
        var cursor = DateTimeOffset.UtcNow.AddMinutes(-3).ToUnixTimeMilliseconds();

        (await cliente.GetAsync($"/api/mobile/sync/pull?since={cursor}&deviceId={a.DeviceId}")).StatusCode.Should().Be(HttpStatusCode.OK);
        var primeiro = await EsperarAsync(a.DeviceId, x => x.LastPullAt is not null);
        primeiro.PullCursor.Should().Be(cursor);

        (await cliente.GetAsync($"/api/mobile/sync/pull?since={cursor + 1000}&deviceId={a.DeviceId}")).StatusCode.Should().Be(HttpStatusCode.OK);
        await Task.Delay(500);
        var segundo = await LerAsync(a.DeviceId);
        segundo.PullCursor.Should().Be(cursor, "no maximo uma gravacao de pull por minuto");
        segundo.LastPullAt.Should().Be(primeiro.LastPullAt);
    }

    [SkippableFact]
    public async Task Pull_sozinho_dentro_do_minuto_preserva_last_seen_at_e_last_seen_ip()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresa, loja) = await fixture.SeedEmpresaELojaAsync();
        var a = await fixture.SeedMobileDeviceAsync(empresa, loja);
        // O host de teste nao tem IP remoto; o filtro de partida abaixo o toma do cabecalho X-Teste-Ip para o
        // MobileApiKeyAttribute (que le Connection.RemoteIpAddress) ver um IP conhecido e diferente do gravado.
        await GravarDiretoAsync(a.DeviceId, d => { d.LastSeenAt = DateTime.UtcNow.AddSeconds(-5); d.LastSeenIp = "10.1.2.3"; });
        var antes = await LerAsync(a.DeviceId);
        using var fabrica = fixture.Factory!.WithWebHostBuilder(b => b.ConfigureTestServices(servicos =>
            servicos.AddTransient<IStartupFilter, IpDeTesteFilter>()));
        var cliente = fabrica.CreateClient();
        cliente.DefaultRequestHeaders.Add("X-Mobile-Api-Key", a.ApiKey);
        cliente.DefaultRequestHeaders.Add("X-Teste-Ip", "10.1.2.3");

        (await cliente.GetAsync($"/api/mobile/sync/pull?since=0&deviceId={a.DeviceId}")).StatusCode.Should().Be(HttpStatusCode.OK);

        var depois = await EsperarAsync(a.DeviceId, x => x.LastPullAt is not null);
        depois.LastSeenAt.Should().Be(antes.LastSeenAt, "o pull dentro do minuto do ultimo contato nao reescreve o last_seen");
        depois.LastSeenIp.Should().Be("10.1.2.3");

        // Controle: com outro IP o mesmo cliente reescreve o last_seen_ip, entao o teste acima distingue preservado de reescrito.
        cliente.DefaultRequestHeaders.Remove("X-Teste-Ip");
        cliente.DefaultRequestHeaders.Add("X-Teste-Ip", "10.9.9.9");
        (await cliente.GetAsync($"/api/mobile/sync/pull?since=0&deviceId={a.DeviceId}")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await EsperarAsync(a.DeviceId, x => x.LastSeenIp == "10.9.9.9")).LastSeenIp.Should().Be("10.9.9.9");
    }

    private sealed class IpDeTesteFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> proximo) => app =>
        {
            app.Use(async (contexto, adiante) =>
            {
                if (contexto.Request.Headers.TryGetValue("X-Teste-Ip", out var ip) && IPAddress.TryParse(ip.ToString(), out var endereco))
                    contexto.Connection.RemoteIpAddress = endereco;
                await adiante();
            });
            proximo(app);
        };
    }

    [SkippableFact]
    public async Task Pull_sem_since_registra_cursor_zero()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresa, loja) = await fixture.SeedEmpresaELojaAsync();
        var a = await fixture.SeedMobileDeviceAsync(empresa, loja);

        (await fixture.CreateMobileClient(a.ApiKey).GetAsync($"/api/mobile/sync/pull?deviceId={a.DeviceId}")).StatusCode.Should().Be(HttpStatusCode.OK);

        (await EsperarAsync(a.DeviceId, x => x.LastPullAt is not null)).PullCursor.Should().Be(0);
    }

    [SkippableFact]
    public async Task Push_ignora_ts_zero_ou_no_futuro_no_atraso()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresa, loja) = await fixture.SeedEmpresaELojaAsync();
        var invalida = await fixture.SeedMobileDeviceAsync(empresa, loja);
        var mista = await fixture.SeedMobileDeviceAsync(empresa, loja);
        var agora = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        await PushAsync(invalida, Mutacao(invalida, 0), Mutacao(invalida, agora + 600_000));
        (await EsperarAsync(invalida.DeviceId, x => x.LastPushAt is not null)).LastPushAtrasoMs.Should().BeNull("nenhuma mutation tem Ts valido");

        await PushAsync(mista, Mutacao(mista, 0), Mutacao(mista, agora - 3_000));
        (await EsperarAsync(mista.DeviceId, x => x.LastPushAt is not null)).LastPushAtrasoMs.Should().BeInRange(2_000, 60_000, "o Ts zero nao vira atraso de 55 anos");
    }

    [SkippableFact]
    public async Task Heartbeat_sem_fila_e_sem_cache_nao_sobrescreve_o_que_ja_estava()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresa, loja) = await fixture.SeedEmpresaELojaAsync();
        var a = await fixture.SeedMobileDeviceAsync(empresa, loja);
        (await HeartbeatAsync(a.ApiKey, a.DeviceId, cache: "cdb-v9-teste", fila: 7)).StatusCode.Should().Be(HttpStatusCode.OK);
        await EsperarAsync(a.DeviceId, x => x.QueueSize == 7);

        using var http = fixture.CreateClient();
        http.DefaultRequestHeaders.Add("X-Mobile-Api-Key", a.ApiKey);
        var resp = await http.PostAsJsonAsync("/api/mobile/diagnostics/heartbeat", new { deviceId = a.DeviceId, schemaVersion = 3, online = true }, Json);
        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        (await resp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("received").GetBoolean().Should().BeTrue();

        var d = await LerAsync(a.DeviceId);
        d.QueueSize.Should().Be(7, "fila ausente nao vira 0");
        d.CacheVersion.Should().Be("cdb-v9-teste", "cache ausente nao vira nulo");
    }

    // #3734: o heartbeat tambem grava a versao do aplicativo e a do bundle.
    private async Task<HttpResponseMessage> HeartbeatDeVersaoAsync(string apiKey, string deviceId, object? app, object? bundle, object? cache = null)
    {
        using var http = fixture.CreateClient();
        http.DefaultRequestHeaders.Add("X-Mobile-Api-Key", apiKey);
        return await http.PostAsJsonAsync("/api/mobile/diagnostics/heartbeat",
            new { deviceId, schemaVersion = 3, online = true, appVersion = app, bundleVersion = bundle, cacheVersion = cache }, Json);
    }

    [SkippableFact]
    public async Task Heartbeat_grava_versao_do_app_e_do_bundle_com_corte_de_64_e_ausente_nao_sobrescreve()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresa, loja) = await fixture.SeedEmpresaELojaAsync();
        var a = await fixture.SeedMobileDeviceAsync(empresa, loja);

        (await HeartbeatDeVersaoAsync(a.ApiKey, a.DeviceId, "1.4.2", new string('b', 100))).StatusCode.Should().Be(HttpStatusCode.OK);
        var d = await EsperarAsync(a.DeviceId, x => x.AppVersion is not null);
        d.AppVersion.Should().Be("1.4.2");
        d.BundleVersion.Should().Be(new string('b', 64), "corte de 64 caracteres");

        (await HeartbeatDeVersaoAsync(a.ApiKey, a.DeviceId, null, null)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await HeartbeatDeVersaoAsync(a.ApiKey, a.DeviceId, "   ", "")).StatusCode.Should().Be(HttpStatusCode.OK);
        d = await LerAsync(a.DeviceId);
        d.AppVersion.Should().Be("1.4.2", "ausente ou em branco nao sobrescreve");
        d.BundleVersion.Should().Be(new string('b', 64));

        (await HeartbeatDeVersaoAsync(a.ApiKey, a.DeviceId, "  1.5.0  ", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await EsperarAsync(a.DeviceId, x => x.AppVersion == "1.5.0")).BundleVersion.Should().Be(new string('b', 64));
    }

    [SkippableFact]
    public async Task Heartbeat_de_cliente_novo_sem_cache_zera_o_cache_e_o_de_cliente_antigo_preserva()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresa, loja) = await fixture.SeedEmpresaELojaAsync();
        var a = await fixture.SeedMobileDeviceAsync(empresa, loja);
        (await HeartbeatAsync(a.ApiKey, a.DeviceId, cache: "cdb-v9-teste", fila: 7)).StatusCode.Should().Be(HttpStatusCode.OK);
        await EsperarAsync(a.DeviceId, x => x.CacheVersion == "cdb-v9-teste");

        // Cliente antigo (sem as duas versoes) e sem cache: preserva.
        (await HeartbeatDeVersaoAsync(a.ApiKey, a.DeviceId, null, null)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await LerAsync(a.DeviceId)).CacheVersion.Should().Be("cdb-v9-teste");

        // Versao em branco vale ausente: ainda e cliente antigo.
        (await HeartbeatDeVersaoAsync(a.ApiKey, a.DeviceId, "  ", "")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await LerAsync(a.DeviceId)).CacheVersion.Should().Be("cdb-v9-teste");

        // Cliente novo (traz appVersion) com cacheVersion nulo: cache desconhecido.
        (await HeartbeatDeVersaoAsync(a.ApiKey, a.DeviceId, "1.4.2", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        var d = await EsperarAsync(a.DeviceId, x => x.AppVersion == "1.4.2");
        d.CacheVersion.Should().BeNull("o APK nao tem cache; o eco antigo nao pode ficar");
        d.QueueSize.Should().Be(7, "so o cache zera; a fila ausente segue preservada");

        // cacheVersion so com espacos vale ausente: com versao do app, zera igual.
        (await HeartbeatAsync(a.ApiKey, a.DeviceId, cache: "cdb-v10-teste", fila: 7)).StatusCode.Should().Be(HttpStatusCode.OK);
        await EsperarAsync(a.DeviceId, x => x.CacheVersion == "cdb-v10-teste");
        (await HeartbeatDeVersaoAsync(a.ApiKey, a.DeviceId, "1.4.3", null, cache: "   ")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await EsperarAsync(a.DeviceId, x => x.AppVersion == "1.4.3")).CacheVersion.Should().BeNull("cache em branco vale ausente");
    }

    [SkippableFact]
    public async Task Heartbeat_com_chave_falsa_ou_revogada_nao_grava_versao()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresa, loja) = await fixture.SeedEmpresaELojaAsync();
        var a = await fixture.SeedMobileDeviceAsync(empresa, loja);
        var revogado = await fixture.SeedMobileDeviceAsync(empresa, loja, revoked: true);

        (await HeartbeatDeVersaoAsync("tk-falsa-" + Guid.NewGuid(), a.DeviceId, "9.9.9", "bundle-falso")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await HeartbeatDeVersaoAsync(revogado.ApiKey, revogado.DeviceId, "9.9.9", "bundle-revogado")).StatusCode.Should().Be(HttpStatusCode.OK);

        foreach (var id in new[] { a.DeviceId, revogado.DeviceId })
        {
            var d = await LerAsync(id);
            d.AppVersion.Should().BeNull();
            d.BundleVersion.Should().BeNull();
        }
    }

    [SkippableFact]
    public async Task Falha_ao_gravar_a_telemetria_do_push_nao_derruba_o_push()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresa, loja) = await fixture.SeedEmpresaELojaAsync();
        var a = await fixture.SeedMobileDeviceAsync(empresa, loja);
        var ids = new[] { "mut_" + Guid.NewGuid(), "mut_" + Guid.NewGuid() };
        var agora = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var vigia = new VigiaDaTelemetriaDoPush(falhar: true);
        await using var factory = fixture.Factory!.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
            s.ConfigureDbContext<EasyStockDbContext>((_, o) => o.AddInterceptors(vigia))));
        using var cliente = factory.CreateClient();
        cliente.DefaultRequestHeaders.Add("X-Mobile-Api-Key", a.ApiKey);

        var resp = await cliente.PostAsJsonAsync("/api/mobile/sync", new
        {
            deviceId = a.DeviceId, operatorName = "Thati",
            mutations = new[] { Mutacao(a, agora - 5_000, ids[0]), Mutacao(a, agora - 2_000, ids[1]) },
        }, Json);

        resp.StatusCode.Should().Be(HttpStatusCode.OK, await resp.Content.ReadAsStringAsync());
        (await resp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("acceptedIds").EnumerateArray()
            .Select(x => x.GetString()).Should().BeEquivalentTo(ids);
        vigia.Tentativas.Should().Be(1, "a gravacao foi tentada e falhou");
        (await LerAsync(a.DeviceId)).LastPushAt.Should().BeNull();
    }

    [SkippableFact]
    public async Task Push_que_termina_em_503_nao_grava_telemetria()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresa, loja) = await fixture.SeedEmpresaELojaAsync();
        var a = await fixture.SeedMobileDeviceAsync(empresa, loja);
        var vigia = new VigiaDaTelemetriaDoPush(falhar: false);
        await using var factory = fixture.Factory!.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
        {
            s.AddScoped<SyncMutationDispatcher>(_ => new DispatcherTransitorioQueFalha());
            s.ConfigureDbContext<EasyStockDbContext>((_, o) => o.AddInterceptors(vigia));
        }));
        using var cliente = factory.CreateClient();
        cliente.DefaultRequestHeaders.Add("X-Mobile-Api-Key", a.ApiKey);

        var resp = await cliente.PostAsJsonAsync("/api/mobile/sync", new
        {
            deviceId = a.DeviceId, operatorName = "Thati", mutations = new[] { Mutacao(a, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()) },
        }, Json);

        resp.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        vigia.Tentativas.Should().Be(0);
        (await LerAsync(a.DeviceId)).LastPushAt.Should().BeNull();
    }

    [SkippableFact]
    public async Task Aparelho_sem_campos_novos_continua_sincronizando()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresa, loja) = await fixture.SeedEmpresaELojaAsync();
        var a = await fixture.SeedMobileDeviceAsync(empresa, loja);
        (await LerAsync(a.DeviceId)).PullCursor.Should().BeNull();

        var push = await PushAsync(a, Mutacao(a, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
        push.GetProperty("acceptedIds").GetArrayLength().Should().Be(1, push.ToString());
        var pull = await fixture.CreateMobileClient(a.ApiKey).GetAsync($"/api/mobile/sync/pull?since=0&deviceId={a.DeviceId}");
        pull.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [SkippableFact]
    public async Task Lista_de_aparelhos_traz_telemetria_e_nao_cruza_empresas()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresaA, lojaA) = await fixture.SeedEmpresaELojaAsync();
        var (empresaB, lojaB) = await fixture.SeedEmpresaELojaAsync();
        var a = await fixture.SeedMobileDeviceAsync(empresaA, lojaA);
        var b = await fixture.SeedMobileDeviceAsync(empresaB, lojaB);
        await GravarDiretoAsync(a.DeviceId, d => { d.QueueSize = 4; d.CacheVersion = "cdb-lista"; d.PullCursor = 123456789; d.LastPushAtrasoMs = 8000; });
        await GravarDiretoAsync(b.DeviceId, d => { d.QueueSize = 99; d.CacheVersion = "cdb-da-outra"; });
        using var gestora = await ClienteAdminAsync(empresaA);

        var resp = await gestora.GetAsync($"/api/mobile/devices?empresaId={empresaA}");
        resp.StatusCode.Should().Be(HttpStatusCode.OK, await resp.Content.ReadAsStringAsync());
        var itens = (await resp.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray().ToList();

        itens.Select(i => i.GetProperty("id").GetString()).Should().Contain(a.DeviceId).And.NotContain(b.DeviceId);
        var meu = itens.Single(i => i.GetProperty("id").GetString() == a.DeviceId);
        meu.GetProperty("queueSize").GetInt32().Should().Be(4);
        meu.GetProperty("cacheVersion").GetString().Should().Be("cdb-lista");
        meu.GetProperty("pullCursor").GetInt64().Should().Be(123456789);
        meu.GetProperty("lastPushAtrasoMs").GetInt64().Should().Be(8000);

        (await gestora.GetAsync($"/api/mobile/devices?empresaId={empresaB}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [SkippableFact]
    public async Task Lista_de_aparelhos_traz_o_resultado_da_ultima_conferencia()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresa, loja) = await fixture.SeedEmpresaELojaAsync();
        var a = await fixture.SeedMobileDeviceAsync(empresa, loja);
        var nunca = await fixture.SeedMobileDeviceAsync(empresa, loja);
        var igual = await fixture.SeedMobileDeviceAsync(empresa, loja);
        var faltaTipo = await fixture.SeedMobileDeviceAsync(empresa, loja);
        await GravarDiretoAsync(a.DeviceId, d =>
        {
            d.ConferenciaEm = DateTime.UtcNow;
            d.Conferencia = "{\"tipos\":[{\"tipo\":\"pedido\",\"contagemAparelho\":1,\"contagemServidor\":2,\"igual\":false}],\"ignorados\":[]}";
        });
        await GravarDiretoAsync(igual.DeviceId, d =>
        {
            d.ConferenciaEm = DateTime.UtcNow;
            d.Conferencia = "{\"tipos\":[{\"tipo\":\"pedido\",\"contagemAparelho\":2,\"contagemServidor\":2,\"igual\":true},"
                + "{\"tipo\":\"cliente\",\"contagemAparelho\":1,\"contagemServidor\":1,\"igual\":true}]}";
        });
        await GravarDiretoAsync(faltaTipo.DeviceId, d =>
        {
            d.ConferenciaEm = DateTime.UtcNow;
            d.Conferencia = "{\"tipos\":[{\"tipo\":\"pedido\",\"contagemAparelho\":2,\"contagemServidor\":2,\"igual\":true}]}";
        });
        using var gestora = await ClienteAdminAsync(empresa);

        var resp = await gestora.GetAsync($"/api/mobile/devices?empresaId={empresa}");
        resp.StatusCode.Should().Be(HttpStatusCode.OK, await resp.Content.ReadAsStringAsync());
        var itens = (await resp.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray().ToList();

        var meu = itens.Single(i => i.GetProperty("id").GetString() == a.DeviceId);
        meu.GetProperty("conferenciaIgual").GetBoolean().Should().BeFalse();
        meu.GetProperty("conferenciaEm").ValueKind.Should().Be(JsonValueKind.String);
        itens.Single(i => i.GetProperty("id").GetString() == igual.DeviceId).GetProperty("conferenciaIgual").GetBoolean().Should().BeTrue();
        itens.Single(i => i.GetProperty("id").GetString() == faltaTipo.DeviceId).GetProperty("conferenciaIgual").GetBoolean().Should().BeFalse("falta um tipo que o servidor conhece");
        itens.Single(i => i.GetProperty("id").GetString() == nunca.DeviceId).GetProperty("conferenciaIgual").ValueKind.Should().Be(JsonValueKind.Null);
    }

    // ─── Helpers ────────────────────────────────────────────────────────────

    private static object Mutacao(MobileDeviceCredentials a, long ts, string? id = null) => new
    {
        id = id ?? "mut_" + Guid.NewGuid(),
        deviceId = a.DeviceId,
        type = "product.upsert",
        payload = JsonSerializer.SerializeToElement(
            new { id = $"p-{Guid.NewGuid():N}"[..24], name = "Lasanha", category = "massa", unit = "300g", price = 30m, stock = 4, custom = true }, Json),
        ts,
    };

    private async Task<JsonElement> PushAsync(MobileDeviceCredentials a, params object[] mutacoes)
    {
        var resp = await fixture.CreateMobileClient(a.ApiKey).PostAsJsonAsync("/api/mobile/sync",
            new { deviceId = a.DeviceId, operatorName = "Thati", mutations = mutacoes }, Json);
        resp.StatusCode.Should().Be(HttpStatusCode.OK, await resp.Content.ReadAsStringAsync());
        return await resp.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<HttpResponseMessage> HeartbeatAsync(string apiKey, string deviceIdDoCorpo, string cache, int fila)
    {
        using var http = fixture.CreateClient();
        http.DefaultRequestHeaders.Add("X-Mobile-Api-Key", apiKey);
        return await http.PostAsJsonAsync("/api/mobile/diagnostics/heartbeat", new
        {
            deviceId = deviceIdDoCorpo, cacheVersion = cache, schemaVersion = 3, queueSize = fila,
            lastSyncAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), online = true,
        }, Json);
    }

    private async Task<MobileDevice> LerAsync(string id)
    {
        using var scope = fixture.Factory!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
        using var bypass = db.UseRowLevelSecurityBypass();
        return await db.Set<MobileDevice>().AsNoTracking().SingleAsync(d => d.Id == id);
    }

    private async Task<MobileDevice> EsperarAsync(string id, Func<MobileDevice, bool> pronto)
    {
        var limite = DateTime.UtcNow + Prazo;
        MobileDevice d;
        while (!pronto(d = await LerAsync(id)) && DateTime.UtcNow < limite)
            await Task.Delay(100);
        pronto(d).Should().BeTrue("a telemetria deveria ter sido gravada em ate 5 s");
        return d;
    }

    private async Task GravarDiretoAsync(string id, Action<MobileDevice> ajuste)
    {
        using var scope = fixture.Factory!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
        using var bypass = db.UseRowLevelSecurityBypass();
        var d = await db.Set<MobileDevice>().SingleAsync(x => x.Id == id);
        ajuste(d);
        await db.SaveChangesAsync();
    }

    private async Task<HttpClient> ClienteAdminAsync(Guid empresa)
    {
        Guid usuarioId;
        using (var scope = fixture.Factory!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
            using var bypass = db.UseRowLevelSecurityBypass();
            var usuario = Usuario.Criar("Teste Admin", $"telemetria-{Guid.NewGuid():N}@example.test", "sem-login-por-senha");
            db.Usuarios.Add(usuario);
            await db.SaveChangesAsync();
            usuarioId = usuario.Id;
        }

        var definicao = PerfisCasaDaBaba.Iniciais.Single(p => p.Nome == PerfisCasaDaBaba.Administracao);
        var claims = new List<Claim>
        {
            new("sub", usuarioId.ToString()),
            new("nivel", definicao.Nivel.ToString()),
            new("empresaId", empresa.ToString()),
            new("iat", DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(), ClaimValueTypes.Integer64),
        };
        claims.AddRange(definicao.Permissoes.Select(p => new Claim("permissao", p.ToString())));
        var chave = new SymmetricSecurityKey(Encoding.UTF8.GetBytes("EasyStock-Test-SuperSecretKey-Min32Chars!!"));
        var jwt = new JwtSecurityToken("EasyStock", "EasyStock", claims, expires: DateTime.UtcNow.AddMinutes(20),
            signingCredentials: new SigningCredentials(chave, SecurityAlgorithms.HmacSha256));
        var cliente = fixture.CreateClient();
        cliente.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", new JwtSecurityTokenHandler().WriteToken(jwt));
        return cliente;
    }

    /// <summary>Conta (e opcionalmente derruba) o UPDATE da telemetria do push, que e o unico a tocar last_push_at.</summary>
    private sealed class VigiaDaTelemetriaDoPush(bool falhar) : DbCommandInterceptor
    {
        private int _tentativas;
        public int Tentativas => _tentativas;

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("UPDATE", StringComparison.Ordinal)
                && command.CommandText.Contains("last_push_at", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref _tentativas);
                if (falhar) throw new InvalidOperationException("Falha sintetica na telemetria do push");
            }
            return ValueTask.FromResult(result);
        }
    }

    private sealed class DispatcherTransitorioQueFalha()
        : SyncMutationDispatcher(null!, null!, null!, null!, null!, null!, null!, NullLogger<SyncMutationDispatcher>.Instance)
    {
        public override Task ApplyMutationAsync(MutationDto mutation, string deviceId, string? operatorName, Guid? empresaId, Guid? lojaId)
            => throw new TimeoutException("Falha sintetica transitoria");
    }
}
