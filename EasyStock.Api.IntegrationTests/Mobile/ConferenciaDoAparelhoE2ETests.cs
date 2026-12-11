using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Mobile;
using EasyStock.Infra.Postgre.Data;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EasyStock.Api.IntegrationTests.Mobile;

/// <summary>
/// #3726 (fase 1 do sincronismo unico, ADR-0073): <c>GET api/mobile/sync/resumo</c> e
/// <c>POST api/mobile/sync/conferencia</c>. O resumo e deterministico, da empresa do aparelho, so de pedido nao
/// cancelado dos ultimos 30 dias e de cliente; a conferencia grava so o resultado na linha do aparelho.
/// </summary>
[Collection("MobileE2E")]
public class ConferenciaDoAparelhoE2ETests(MobileE2EFixture fixture)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [SkippableFact]
    public async Task Resumo_mede_o_conjunto_de_ids_e_nao_o_conteudo()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresa, loja) = await fixture.SeedEmpresaELojaAsync();
        var a = await fixture.SeedMobileDeviceAsync(empresa, loja);
        var pedido = "o-" + Guid.NewGuid().ToString("N");
        var cliente = "c-" + Guid.NewGuid().ToString("N");
        await SemearAsync(db =>
        {
            db.Set<Order>().Add(NovoPedido(pedido, empresa, loja));
            db.Set<Client>().Add(new Client { Id = cliente, Name = "Thati", EmpresaId = empresa, LojaId = loja });
        });

        var primeiro = await ResumoAsync(a);
        (await ResumoAsync(a)).Should().BeEquivalentTo(primeiro, "mesma base, mesmo hash");
        primeiro["pedido"].Contagem.Should().Be(1);
        primeiro["pedido"].Resumo.Should().Be(HashDeIds(pedido), "SHA-256 hex minusculo de 'id\\n' em ordem ordinal");
        primeiro["cliente"].Resumo.Should().Be(HashDeIds(cliente));

        await SemearAsync(async db =>
        {
            var o = await db.Set<Order>().SingleAsync(x => x.Id == pedido);
            o.Status = "preparando";
            o.Total = 99m;
            o.ServerUpdatedAt = DateTime.UtcNow.AddMinutes(5);
        });
        (await ResumoAsync(a)).Should().BeEquivalentTo(primeiro, "alterar o pedido nao muda o conjunto de ids");

        var novoPedido = "o-" + Guid.NewGuid().ToString("N");
        await SemearAsync(db => db.Set<Order>().Add(NovoPedido(novoPedido, empresa, loja)));
        var depoisDoNovo = await ResumoAsync(a);
        depoisDoNovo["pedido"].Contagem.Should().Be(2);
        depoisDoNovo["pedido"].Resumo.Should().Be(HashDeIds(pedido, novoPedido)).And.NotBe(primeiro["pedido"].Resumo);
        depoisDoNovo["cliente"].Should().Be(primeiro["cliente"], "o outro tipo nao mudou");

        await SemearAsync(async db => (await db.Set<Order>().SingleAsync(x => x.Id == novoPedido)).Status = "cancelado");
        (await ResumoAsync(a)).Should().BeEquivalentTo(primeiro, "pedido cancelado sai do conjunto");
    }

    [SkippableFact]
    public async Task Resumo_informa_o_inicio_da_janela_de_30_dias()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresa, loja) = await fixture.SeedEmpresaELojaAsync();
        var a = await fixture.SeedMobileDeviceAsync(empresa, loja);

        var resp = await fixture.CreateMobileClient(a.ApiKey).GetAsync("/api/mobile/sync/resumo");

        var corpo = await resp.Content.ReadFromJsonAsync<JsonElement>();
        var inicio = corpo.GetProperty("inicioDaJanela").GetDateTimeOffset();
        inicio.Offset.Should().Be(TimeSpan.Zero);
        inicio.UtcDateTime.Should().BeCloseTo(DateTime.UtcNow.AddDays(-30), TimeSpan.FromMinutes(1));
    }

    [SkippableFact]
    public async Task Conferencia_com_o_mesmo_inicio_da_janela_nos_dois_lados_e_igual()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresa, loja) = await fixture.SeedEmpresaELojaAsync();
        var a = await fixture.SeedMobileDeviceAsync(empresa, loja);
        var dentro = "o-dentro-" + Guid.NewGuid().ToString("N");
        var naBorda = "o-borda-" + Guid.NewGuid().ToString("N");
        var inicio = DateTime.UtcNow.AddDays(-30).AddHours(-12);
        await SemearAsync(db =>
        {
            db.Set<Order>().Add(NovoPedido(dentro, empresa, loja));
            var borda = NovoPedido(naBorda, empresa, loja);
            borda.CreatedAt = inicio.AddSeconds(30); // fora dos 30 dias do servidor, dentro do corte que o aparelho informa
            db.Set<Order>().Add(borda);
        });
        var tipos = new object[]
        {
            new { tipo = "pedido", contagem = 2, resumo = HashDeIds(dentro, naBorda) },
            new { tipo = "cliente", contagem = 0, resumo = HashDeIds() },
        };

        var comCorte = await (await ConferirAsync(a.ApiKey, new { inicioDaJanela = inicio, tipos })).Content.ReadFromJsonAsync<JsonElement>();
        var semCorte = await (await ConferirAsync(a.ApiKey, new { tipos })).Content.ReadFromJsonAsync<JsonElement>();

        comCorte.GetProperty("tipos").EnumerateArray().Should().OnlyContain(t => t.GetProperty("igual").GetBoolean());
        semCorte.GetProperty("tipos").EnumerateArray().Single(t => t.GetProperty("tipo").GetString() == "pedido")
            .GetProperty("igual").GetBoolean().Should().BeFalse("sem o corte o servidor usa a janela padrao e deixa o pedido da borda de fora");
    }

    [SkippableFact]
    public async Task Resumo_conta_loja_nula_e_nao_conta_outra_loja_da_mesma_empresa()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresa, loja) = await fixture.SeedEmpresaELojaAsync();
        var a = await fixture.SeedMobileDeviceAsync(empresa, loja);
        var outraLoja = Guid.NewGuid();
        await SemearAsync(db =>
        {
            db.Lojas.Add(new Loja { Id = outraLoja, EmpresaId = empresa, Nome = "Outra", Ativa = true, CriadoEm = DateTime.UtcNow, AlteradoEm = DateTime.UtcNow });
            db.Set<Order>().Add(NovoPedido("o-minha-" + Guid.NewGuid().ToString("N"), empresa, loja));
            db.Set<Order>().Add(NovoPedido("o-outra-" + Guid.NewGuid().ToString("N"), empresa, outraLoja));
            var semLoja = NovoPedido("o-sem-" + Guid.NewGuid().ToString("N"), empresa, loja);
            semLoja.LojaId = null;
            db.Set<Order>().Add(semLoja);
            db.Set<Client>().Add(new Client { Id = "c-minha-" + Guid.NewGuid().ToString("N"), Name = "A", EmpresaId = empresa, LojaId = loja });
            db.Set<Client>().Add(new Client { Id = "c-outra-" + Guid.NewGuid().ToString("N"), Name = "B", EmpresaId = empresa, LojaId = outraLoja });
            db.Set<Client>().Add(new Client { Id = "c-sem-" + Guid.NewGuid().ToString("N"), Name = "C", EmpresaId = empresa, LojaId = null });
        });

        var resumo = await ResumoAsync(a);

        resumo["pedido"].Contagem.Should().Be(2, "a da loja e a sem loja; a da outra loja fica fora");
        resumo["cliente"].Contagem.Should().Be(2, "o da loja e o sem loja; o da outra loja fica fora");
    }

    [SkippableFact]
    public async Task Resumo_nao_conta_pedido_cancelado_nem_fora_da_janela_de_30_dias()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresa, loja) = await fixture.SeedEmpresaELojaAsync();
        var a = await fixture.SeedMobileDeviceAsync(empresa, loja);
        await SemearAsync(db =>
        {
            db.Set<Order>().Add(NovoPedido("o-ok-" + Guid.NewGuid().ToString("N"), empresa, loja));
            var cancelado = NovoPedido("o-canc-" + Guid.NewGuid().ToString("N"), empresa, loja);
            cancelado.Status = "cancelado";
            db.Set<Order>().Add(cancelado);
            var velho = NovoPedido("o-velho-" + Guid.NewGuid().ToString("N"), empresa, loja);
            velho.CreatedAt = DateTime.UtcNow.AddDays(-40);
            db.Set<Order>().Add(velho);
            var retroativo = NovoPedido("o-retro-" + Guid.NewGuid().ToString("N"), empresa, loja);
            retroativo.FactAt = DateTime.UtcNow.AddDays(-45);
            db.Set<Order>().Add(retroativo);
            var recente = NovoPedido("o-recente-" + Guid.NewGuid().ToString("N"), empresa, loja);
            recente.CreatedAt = DateTime.UtcNow.AddDays(-29);
            db.Set<Order>().Add(recente);
        });

        (await ResumoAsync(a))["pedido"].Contagem.Should().Be(2, "so o de hoje e o de 29 dias; cancelado, de 40 dias e retroativo de 45 dias ficam fora");
    }

    [SkippableFact]
    public async Task Resumo_nao_cruza_empresas()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresaA, lojaA) = await fixture.SeedEmpresaELojaAsync();
        var (empresaB, lojaB) = await fixture.SeedEmpresaELojaAsync();
        var a = await fixture.SeedMobileDeviceAsync(empresaA, lojaA);
        var b = await fixture.SeedMobileDeviceAsync(empresaB, lojaB);
        await SemearAsync(db =>
        {
            db.Set<Order>().Add(NovoPedido("o-b1-" + Guid.NewGuid().ToString("N"), empresaB, lojaB));
            db.Set<Order>().Add(NovoPedido("o-b2-" + Guid.NewGuid().ToString("N"), empresaB, lojaB));
            db.Set<Client>().Add(new Client { Id = "c-" + Guid.NewGuid().ToString("N"), Name = "Da B", EmpresaId = empresaB, LojaId = lojaB });
        });

        var daA = await ResumoAsync(a);
        daA["pedido"].Contagem.Should().Be(0);
        daA["cliente"].Contagem.Should().Be(0);
        var daB = await ResumoAsync(b);
        daB["pedido"].Contagem.Should().Be(2);
        daB["cliente"].Contagem.Should().Be(1);
    }

    [SkippableFact]
    public async Task Conferencia_igual_grava_igual_e_a_hora()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresa, loja) = await fixture.SeedEmpresaELojaAsync();
        var a = await fixture.SeedMobileDeviceAsync(empresa, loja);
        await SemearAsync(db => db.Set<Order>().Add(NovoPedido("o-" + Guid.NewGuid().ToString("N"), empresa, loja)));
        var meu = (await ResumoAsync(a)).Values;

        var resp = await ConferirAsync(a.ApiKey, new { tipos = meu });

        resp.StatusCode.Should().Be(HttpStatusCode.OK, await resp.Content.ReadAsStringAsync());
        var corpo = await resp.Content.ReadFromJsonAsync<JsonElement>();
        corpo.GetProperty("tipos").EnumerateArray().Should().OnlyContain(t => t.GetProperty("igual").GetBoolean());
        corpo.GetProperty("ignorados").GetArrayLength().Should().Be(0);
        var d = await LerAsync(a.DeviceId);
        d.ConferenciaEm.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(30));
        d.Conferencia.Should().NotBeNull();
        JsonDocument.Parse(d.Conferencia!).RootElement.GetProperty("tipos").EnumerateArray()
            .Should().OnlyContain(t => t.GetProperty("igual").GetBoolean());
    }

    [SkippableFact]
    public async Task Conferencia_divergente_grava_as_duas_contagens_e_igual_falso()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresa, loja) = await fixture.SeedEmpresaELojaAsync();
        var a = await fixture.SeedMobileDeviceAsync(empresa, loja);
        await SemearAsync(db =>
        {
            db.Set<Order>().Add(NovoPedido("o1-" + Guid.NewGuid().ToString("N"), empresa, loja));
            db.Set<Order>().Add(NovoPedido("o2-" + Guid.NewGuid().ToString("N"), empresa, loja));
        });
        var meu = await ResumoAsync(a);

        var resp = await ConferirAsync(a.ApiKey, new
        {
            tipos = new object[]
            {
                new { tipo = "pedido", contagem = 1, resumo = "0000" },
                new { tipo = "cliente", contagem = meu["cliente"].Contagem, resumo = meu["cliente"].Resumo },
                new { tipo = "caixa", contagem = 3, resumo = "abc" },
            },
        });

        resp.StatusCode.Should().Be(HttpStatusCode.OK, await resp.Content.ReadAsStringAsync());
        var corpo = await resp.Content.ReadFromJsonAsync<JsonElement>();
        var tipos = corpo.GetProperty("tipos").EnumerateArray().ToDictionary(t => t.GetProperty("tipo").GetString()!);
        tipos["pedido"].GetProperty("igual").GetBoolean().Should().BeFalse();
        tipos["pedido"].GetProperty("contagemAparelho").GetInt32().Should().Be(1);
        tipos["pedido"].GetProperty("contagemServidor").GetInt32().Should().Be(2);
        tipos["cliente"].GetProperty("igual").GetBoolean().Should().BeTrue();
        tipos.Should().NotContainKey("caixa");
        corpo.GetProperty("ignorados").EnumerateArray().Select(x => x.GetString()).Should().BeEquivalentTo(["caixa"]);

        var d = await LerAsync(a.DeviceId);
        d.ConferenciaEm.Should().NotBeNull();
        var gravado = JsonDocument.Parse(d.Conferencia!).RootElement;
        gravado.GetProperty("tipos").EnumerateArray().Single(t => t.GetProperty("tipo").GetString() == "pedido")
            .GetProperty("contagemServidor").GetInt32().Should().Be(2);
        gravado.TryGetProperty("ignorados", out _).Should().BeFalse("o texto do aparelho nao vai para o jsonb");
        d.Conferencia.Should().NotContain("caixa");
    }

    [SkippableFact]
    public async Task Tipo_que_o_servidor_conhece_e_o_aparelho_omitiu_volta_diferente_com_contagem_nula()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresa, loja) = await fixture.SeedEmpresaELojaAsync();
        var a = await fixture.SeedMobileDeviceAsync(empresa, loja);

        var resp = await ConferirAsync(a.ApiKey, new { tipos = new[] { new { tipo = "pedido", contagem = 0, resumo = HashDeIds() } } });

        resp.StatusCode.Should().Be(HttpStatusCode.OK, await resp.Content.ReadAsStringAsync());
        var tipos = (await resp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("tipos").EnumerateArray()
            .ToDictionary(t => t.GetProperty("tipo").GetString()!);
        tipos["pedido"].GetProperty("igual").GetBoolean().Should().BeTrue();
        tipos["cliente"].GetProperty("igual").GetBoolean().Should().BeFalse();
        tipos["cliente"].GetProperty("contagemAparelho").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [SkippableFact]
    public async Task Ignorados_vem_sem_repeticao_e_cortados_a_32_caracteres()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresa, loja) = await fixture.SeedEmpresaELojaAsync();
        var a = await fixture.SeedMobileDeviceAsync(empresa, loja);
        var longo = new string('x', 100);

        var resp = await ConferirAsync(a.ApiKey, new
        {
            tipos = new object[]
            {
                new { tipo = "pedido", contagem = 0, resumo = HashDeIds() },
                new { tipo = longo, contagem = 1, resumo = "a" },
                new { tipo = longo + "y", contagem = 1, resumo = "a" },
            },
        });

        resp.StatusCode.Should().Be(HttpStatusCode.OK, await resp.Content.ReadAsStringAsync());
        var corpo = await resp.Content.ReadFromJsonAsync<JsonElement>();
        corpo.GetProperty("ignorados").EnumerateArray().Select(x => x.GetString()).Should().Equal(new string('x', 32));
    }

    [SkippableFact]
    public async Task Chave_falsa_ou_revogada_da_401_e_nao_grava()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresa, loja) = await fixture.SeedEmpresaELojaAsync();
        var revogado = await fixture.SeedMobileDeviceAsync(empresa, loja, revoked: true);
        var corpo = new { tipos = new[] { new { tipo = "pedido", contagem = 0, resumo = "x" } } };

        foreach (var chave in new[] { "tk-falsa-" + Guid.NewGuid(), revogado.ApiKey })
        {
            (await ConferirAsync(chave, corpo)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
            (await fixture.CreateMobileClient(chave).GetAsync("/api/mobile/sync/resumo")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        }

        var d = await LerAsync(revogado.DeviceId);
        d.Conferencia.Should().BeNull();
        d.ConferenciaEm.Should().BeNull();
    }

    [SkippableFact]
    public async Task Corpo_invalido_ou_vazio_da_400_e_nao_grava()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresa, loja) = await fixture.SeedEmpresaELojaAsync();
        var a = await fixture.SeedMobileDeviceAsync(empresa, loja);
        var cliente = fixture.CreateMobileClient(a.ApiKey);
        var valido = new { tipos = new[] { new { tipo = "pedido", contagem = 0, resumo = HashDeIds() } } };
        (await ConferirAsync(a.ApiKey, valido)).StatusCode.Should().Be(HttpStatusCode.OK);
        var antes = await LerAsync(a.DeviceId);
        antes.Conferencia.Should().NotBeNull();

        var dezessete = Enumerable.Range(0, 17).Select(n => new { tipo = n == 0 ? "pedido" : "t" + n, contagem = 0, resumo = "a" }).ToArray();
        var corpos = new[]
        {
            "{}", "{\"tipos\":[]}", "{\"tipos\":[{\"contagem\":1}]}", "isto nao e json", "[1,2",
            "{\"tipos\":[{\"tipo\":\"caixa\",\"contagem\":1,\"resumo\":\"a\"}]}",
            "{\"tipos\":[{\"tipo\":\"pedido\",\"contagem\":-1,\"resumo\":\"a\"}]}",
            "{\"tipos\":[{\"tipo\":\"pedido\",\"contagem\":0,\"resumo\":\"" + new string('a', 65) + "\"}]}",
            "{\"tipos\":[{\"tipo\":\"pedido\",\"contagem\":0,\"resumo\":\"a\"},{\"tipo\":\"pedido\",\"contagem\":0,\"resumo\":\"a\"}]}",
            JsonSerializer.Serialize(new { tipos = dezessete }, Json),
            JsonSerializer.Serialize(new { inicioDaJanela = DateTime.UtcNow.AddHours(1), tipos = valido.tipos }, Json),
            JsonSerializer.Serialize(new { inicioDaJanela = DateTime.UtcNow.AddDays(-32), tipos = valido.tipos }, Json),
        };
        foreach (var texto in corpos)
        {
            using var conteudo = new StringContent(texto, Encoding.UTF8, "application/json");
            (await cliente.PostAsync("/api/mobile/sync/conferencia", conteudo)).StatusCode
                .Should().Be(HttpStatusCode.BadRequest, texto);
        }

        var depois = await LerAsync(a.DeviceId);
        depois.Conferencia.Should().Be(antes.Conferencia, "400 nao grava: a conferencia anterior fica intacta");
        depois.ConferenciaEm.Should().Be(antes.ConferenciaEm);
    }

    [SkippableFact]
    public async Task Inicio_da_janela_fora_de_29_a_31_dias_ou_sem_offset_da_400_e_nao_grava()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresa, loja) = await fixture.SeedEmpresaELojaAsync();
        var a = await fixture.SeedMobileDeviceAsync(empresa, loja);
        var tipos = new[] { new { tipo = "pedido", contagem = 0, resumo = HashDeIds() } };
        (await ConferirAsync(a.ApiKey, new { tipos })).StatusCode.Should().Be(HttpStatusCode.OK);
        var antes = await LerAsync(a.DeviceId);

        var semOffset = DateTime.UtcNow.AddDays(-30).ToString("yyyy-MM-dd'T'HH:mm:ss");
        var corpos = new object[]
        {
            new { inicioDaJanela = DateTime.UtcNow, tipos },
            new { inicioDaJanela = DateTime.UtcNow.AddDays(-28), tipos },
            new { inicioDaJanela = DateTime.UtcNow.AddDays(-32), tipos },
            new { inicioDaJanela = semOffset, tipos },
        };
        foreach (var corpo in corpos)
            (await ConferirAsync(a.ApiKey, corpo)).StatusCode.Should().Be(HttpStatusCode.BadRequest, JsonSerializer.Serialize(corpo, Json));

        var depois = await LerAsync(a.DeviceId);
        depois.Conferencia.Should().Be(antes.Conferencia);
        depois.ConferenciaEm.Should().Be(antes.ConferenciaEm);
    }

    [SkippableFact]
    public async Task Conferencia_grava_a_janela_usada_e_aceita_offset()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresa, loja) = await fixture.SeedEmpresaELojaAsync();
        var a = await fixture.SeedMobileDeviceAsync(empresa, loja);
        var meu = await ResumoAsync(a);
        var inicio = DateTimeOffset.UtcNow.AddDays(-30).AddHours(-3).ToOffset(TimeSpan.FromHours(-3));

        var resp = await ConferirAsync(a.ApiKey, new { inicioDaJanela = inicio.ToString("O"), tipos = meu.Values });

        resp.StatusCode.Should().Be(HttpStatusCode.OK, await resp.Content.ReadAsStringAsync());
        var gravado = JsonDocument.Parse((await LerAsync(a.DeviceId)).Conferencia!).RootElement.GetProperty("inicioDaJanela");
        gravado.GetString().Should().EndWith("Z");
        gravado.GetDateTimeOffset().Should().BeCloseTo(inicio, TimeSpan.FromSeconds(1));
    }

    // ─── #3734: o resumo conta o que o pull reverso entrega (Pedido e Cliente do ERP sem espelho) ──────

    private static Pedido NovoPedidoErp(Guid empresa, Guid? loja, DateTime? criadoEm = null, string? status = null, string? mobileOrderId = null)
    {
        var p = Pedido.Criar(empresa, lojaId: loja, origem: "web");
        if (criadoEm is { } c) p.CriadoEm = c;
        if (status is not null) p.Status = status;
        p.MobileOrderId = mobileOrderId;
        return p;
    }

    [SkippableFact]
    public async Task Resumo_conta_pedido_e_cliente_do_erp_sem_espelho_e_a_conferencia_com_eles_e_igual()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresa, loja) = await fixture.SeedEmpresaELojaAsync();
        var a = await fixture.SeedMobileDeviceAsync(empresa, loja);
        var espelhoPedido = "o-" + Guid.NewGuid().ToString("N");
        var espelhoCliente = "c-" + Guid.NewGuid().ToString("N");
        var pedidoErp = NovoPedidoErp(empresa, loja);
        var clienteErp = Cliente.Criar(empresa, "Dona Ana");
        await SemearAsync(db =>
        {
            db.Set<Order>().Add(NovoPedido(espelhoPedido, empresa, loja));
            db.Set<Client>().Add(new Client { Id = espelhoCliente, Name = "Thati", EmpresaId = empresa, LojaId = loja });
            db.Pedidos.Add(pedidoErp);
            db.Set<Cliente>().Add(clienteErp);
        });

        var resumo = await ResumoAsync(a);

        resumo["pedido"].Contagem.Should().Be(2);
        resumo["pedido"].Resumo.Should().Be(HashDeIds(espelhoPedido, pedidoErp.Id.ToString()), "o id do ERP vai em texto Guid 'D' minusculo, o mesmo do pull");
        resumo["cliente"].Contagem.Should().Be(2);
        resumo["cliente"].Resumo.Should().Be(HashDeIds(espelhoCliente, clienteErp.Id.ToString()));

        var tipos = new object[]
        {
            new { tipo = "pedido", contagem = 2, resumo = HashDeIds(espelhoPedido, pedidoErp.Id.ToString()) },
            new { tipo = "cliente", contagem = 2, resumo = HashDeIds(espelhoCliente, clienteErp.Id.ToString()) },
        };
        var corpo = await (await ConferirAsync(a.ApiKey, new { tipos })).Content.ReadFromJsonAsync<JsonElement>();
        corpo.GetProperty("tipos").EnumerateArray().Should().OnlyContain(t => t.GetProperty("igual").GetBoolean());
    }

    [SkippableFact]
    public async Task Resumo_nao_conta_pedido_do_erp_cancelado_de_outra_loja_de_outra_empresa_com_espelho_ou_fora_da_janela()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresa, loja) = await fixture.SeedEmpresaELojaAsync();
        var (outraEmpresa, lojaDeOutraEmpresa) = await fixture.SeedEmpresaELojaAsync();
        var a = await fixture.SeedMobileDeviceAsync(empresa, loja);
        var outraLoja = Guid.NewGuid();
        var entra = NovoPedidoErp(empresa, loja);
        var semLoja = NovoPedidoErp(empresa, null);
        var vazio = NovoPedidoErp(empresa, loja, mobileOrderId: "");
        await SemearAsync(db =>
        {
            db.Lojas.Add(new Loja { Id = outraLoja, EmpresaId = empresa, Nome = "Outra", Ativa = true, CriadoEm = DateTime.UtcNow, AlteradoEm = DateTime.UtcNow });
            db.Pedidos.AddRange(entra, semLoja,
                NovoPedidoErp(empresa, loja, status: "cancelado"),
                NovoPedidoErp(empresa, outraLoja),
                NovoPedidoErp(outraEmpresa, lojaDeOutraEmpresa),
                NovoPedidoErp(empresa, loja, mobileOrderId: "o-" + Guid.NewGuid().ToString("N")),
                vazio,
                NovoPedidoErp(empresa, loja, criadoEm: DateTime.UtcNow.AddDays(-45)));
        });

        var resumo = await ResumoAsync(a);

        // O de MobileOrderId vazio entra (o pull trata nulo e vazio igual); o com MobileOrderId preenchido tem espelho e fica fora.
        resumo["pedido"].Contagem.Should().Be(3, "da loja, sem loja e MobileOrderId vazio");
        resumo["pedido"].Resumo.Should().Be(HashDeIds(entra.Id.ToString(), semLoja.Id.ToString(), vazio.Id.ToString()));
    }

    [SkippableFact]
    public async Task Resumo_nao_conta_cliente_do_erp_inativo_nem_o_que_ja_tem_espelho_em_dobro()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresa, loja) = await fixture.SeedEmpresaELojaAsync();
        var (outraEmpresa, lojaDeOutraEmpresa) = await fixture.SeedEmpresaELojaAsync();
        var a = await fixture.SeedMobileDeviceAsync(empresa, loja);
        var ativo = Cliente.Criar(empresa, "Ativo");
        var inativo = Cliente.Criar(empresa, "Inativo");
        inativo.Ativo = false;
        var comEspelho = Cliente.Criar(empresa, "Com espelho");
        var deOutraEmpresa = Cliente.Criar(outraEmpresa, "Outra empresa");
        var espelho = "c-" + Guid.NewGuid().ToString("N");
        await SemearAsync(db =>
        {
            db.Set<Cliente>().AddRange(ativo, inativo, comEspelho, deOutraEmpresa);
            db.Set<Client>().Add(new Client { Id = espelho, Name = "Com espelho", EmpresaId = empresa, LojaId = loja, ErpClienteId = comEspelho.Id });
            // Espelho de OUTRA empresa apontando para o cliente ativo desta: nao e espelho deste tenant, o ativo continua contado.
            db.Set<Client>().Add(new Client { Id = "c-" + Guid.NewGuid().ToString("N"), Name = "Alheio", EmpresaId = outraEmpresa, LojaId = lojaDeOutraEmpresa, ErpClienteId = ativo.Id });
        });

        var resumo = await ResumoAsync(a);

        resumo["cliente"].Contagem.Should().Be(2, "o espelho (uma vez) e o cliente ativo sem espelho do tenant");
        resumo["cliente"].Resumo.Should().Be(HashDeIds(espelho, ativo.Id.ToString()), "espelho de outra empresa nao tira o ativo da contagem");
    }

    [SkippableFact]
    public async Task Pull_da_primeira_carga_entrega_exatamente_os_ids_extras_que_o_resumo_conta()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresa, loja) = await fixture.SeedEmpresaELojaAsync();
        var (outraEmpresa, lojaDeOutraEmpresa) = await fixture.SeedEmpresaELojaAsync();
        var a = await fixture.SeedMobileDeviceAsync(empresa, loja);
        var outraLoja = Guid.NewGuid();
        var espelhoPedido = "o-" + Guid.NewGuid().ToString("N");
        var espelhoCliente = "c-" + Guid.NewGuid().ToString("N");
        var clienteBom = Cliente.Criar(empresa, "Bom");
        var clienteInativo = Cliente.Criar(empresa, "Inativo");
        clienteInativo.Ativo = false;
        var clienteComEspelho = Cliente.Criar(empresa, "Com espelho");
        await SemearAsync(db =>
        {
            db.Lojas.Add(new Loja { Id = outraLoja, EmpresaId = empresa, Nome = "Outra", Ativa = true, CriadoEm = DateTime.UtcNow, AlteradoEm = DateTime.UtcNow });
            db.Set<Order>().Add(NovoPedido(espelhoPedido, empresa, loja));
            db.Set<Client>().Add(new Client { Id = espelhoCliente, Name = "Com espelho", EmpresaId = empresa, LojaId = loja, ErpClienteId = clienteComEspelho.Id });
            db.Pedidos.AddRange(NovoPedidoErp(empresa, loja), NovoPedidoErp(empresa, null), NovoPedidoErp(empresa, loja, mobileOrderId: ""),
                NovoPedidoErp(empresa, loja, status: "cancelado"), NovoPedidoErp(empresa, outraLoja), NovoPedidoErp(outraEmpresa, lojaDeOutraEmpresa),
                NovoPedidoErp(empresa, loja, mobileOrderId: espelhoPedido), NovoPedidoErp(empresa, loja, criadoEm: DateTime.UtcNow.AddDays(-45)));
            db.Set<Cliente>().AddRange(clienteBom, clienteInativo, clienteComEspelho);
        });

        var cliente = fixture.CreateMobileClient(a.ApiKey);
        var pull = await cliente.GetFromJsonAsync<JsonElement>($"/api/mobile/sync/pull?since=0&deviceId={a.DeviceId}");
        var bruto = await cliente.GetFromJsonAsync<JsonElement>("/api/mobile/sync/resumo");
        var inicio = bruto.GetProperty("inicioDaJanela").GetDateTimeOffset().ToUnixTimeMilliseconds();
        var muts = pull.GetProperty("mutations").EnumerateArray().ToList();
        // Filtro local do aparelho: pedido nao cancelado e dentro da janela; cliente, todos.
        string[] Ids(string tipo, Func<JsonElement, bool> fica) => muts.Where(m => m.GetProperty("type").GetString() == tipo)
            .Select(m => m.GetProperty("payload")).Where(fica).Select(p => p.GetProperty("id").GetString()!).Distinct().ToArray();
        var pedidosDoPull = Ids("order.upsert", p => p.GetProperty("status").GetString() != "cancelado" && p.GetProperty("createdAt").GetInt64() >= inicio);
        var clientesDoPull = Ids("client.upsert", _ => true);

        var resumo = await ResumoAsync(a);
        resumo["pedido"].Contagem.Should().Be(pedidosDoPull.Length, "o pull entrega os mesmos pedidos que o resumo conta: [{0}]", string.Join(", ", pedidosDoPull));
        resumo["pedido"].Resumo.Should().Be(HashDeIds(pedidosDoPull));
        resumo["cliente"].Contagem.Should().Be(clientesDoPull.Length, "o pull entrega os mesmos clientes que o resumo conta: [{0}]", string.Join(", ", clientesDoPull));
        resumo["cliente"].Resumo.Should().Be(HashDeIds(clientesDoPull));
    }

    // ─── Helpers ────────────────────────────────────────────────────────────

    private static Order NovoPedido(string id, Guid empresa, Guid loja) => new()
    {
        Id = id, ClientSnapshotName = "Thatiane", Total = 30m, Status = "aguardando", EmpresaId = empresa, LojaId = loja,
        Items = [new OrderItem { OrderId = id, ProductId = "p-x", Name = "Lasanha", Unit = "300g", Qty = 1, UnitPrice = 30m }],
    };

    /// <summary>Contrato do resumo: SHA-256 hex minusculo de cada id seguido de \n, em ordem ordinal.</summary>
    private static string HashDeIds(params string[] ids) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
            string.Concat(ids.Order(StringComparer.Ordinal).Select(i => i + "\n")))));

    private sealed record ResumoLido(string Tipo, int Contagem, string Resumo);

    private async Task<Dictionary<string, ResumoLido>> ResumoAsync(MobileDeviceCredentials a)
    {
        var resp = await fixture.CreateMobileClient(a.ApiKey).GetAsync("/api/mobile/sync/resumo");
        resp.StatusCode.Should().Be(HttpStatusCode.OK, await resp.Content.ReadAsStringAsync());
        var corpo = await resp.Content.ReadFromJsonAsync<JsonElement>();
        return corpo.GetProperty("tipos").Deserialize<List<ResumoLido>>(Json)!.ToDictionary(r => r.Tipo);
    }

    private async Task<HttpResponseMessage> ConferirAsync(string apiKey, object corpo) =>
        await fixture.CreateMobileClient(apiKey).PostAsJsonAsync("/api/mobile/sync/conferencia", corpo, Json);

    private Task SemearAsync(Action<EasyStockDbContext> ajuste) => SemearAsync(db => { ajuste(db); return Task.CompletedTask; });

    private async Task SemearAsync(Func<EasyStockDbContext, Task> ajuste)
    {
        using var scope = fixture.Factory!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
        using var bypass = db.UseRowLevelSecurityBypass();
        await ajuste(db);
        await db.SaveChangesAsync();
    }

    private async Task<MobileDevice> LerAsync(string id)
    {
        using var scope = fixture.Factory!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
        using var bypass = db.UseRowLevelSecurityBypass();
        return await db.Set<MobileDevice>().AsNoTracking().SingleAsync(d => d.Id == id);
    }
}
