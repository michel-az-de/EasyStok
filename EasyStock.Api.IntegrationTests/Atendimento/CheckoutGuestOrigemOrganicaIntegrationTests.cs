using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using EasyStock.Application.Ports.Output.Pagamentos;
using EasyStock.Application.UseCases.Storefront.Checkout;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Domain.ValueObjects;
using EasyStock.Infra.Postgre.Data;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace EasyStock.Api.IntegrationTests.Atendimento;

/// <summary>
/// #3972: o site manda origem orgânica em todo pedido. Prova, pelo POST real do checkout de convidado e com Postgres real,
/// que a orgânica é gravada quando não há origem, que não apaga o anúncio da conversa e que não entra no relatório de anúncios.
/// </summary>
public sealed partial class PedidoConversaConcorrenciaTests
{
    private static readonly Dictionary<string, object> Organica = new() { ["utm_source"] = "instagram", ["utm_medium"] = "organico" };

    [SkippableFact]
    public async Task CheckoutGuest_CampanhaOrganicaSemOrigemAnterior_GravaAOrganicaNoPedidoEFicaForaDoRelatorioDeAnuncios()
    {
        Skip.If(!_isAvailable, "Docker/PostgreSQL unavailable");
        await using var factory = CriarFactory(MpQueResponde());
        using var client = factory.CreateClient();
        var (rota, c) = await SemearSiteComChatAsync(factory);

        var resposta = await client.SendAsync(GuestComCampanha(rota, c, Organica));

        var corpo = await resposta.Content.ReadAsStringAsync();
        resposta.StatusCode.Should().Be(HttpStatusCode.Created, corpo);
        var pedidoId = (await resposta.Content.ReadFromJsonAsync<IniciarCheckoutGuestResult>())!.PedidoId;
        using var leitura = factory.Services.CreateScope();
        var db = leitura.ServiceProvider.GetRequiredService<EasyStockDbContext>();
        db.SetMobileTenantContext(EmpresaId);
        var pedido = await db.Pedidos.AsNoTracking().SingleAsync(p => p.Id == pedidoId);
        var origem = pedido.OrigemAnuncio!;
        origem.Meio.Should().Be(OrigemAnuncio.MeioOrganico);
        origem.Fonte.Should().Be("instagram");
        origem.Via.Should().Be(OrigemAnuncio.ViaSiteChat);
        origem.CapturadaEm.Should().NotBe(default);
        origem.EhOrganica.Should().BeTrue();

        var hoje = EasyStock.Application.Common.HorarioBrasil.Hoje();
        using var relatorio = await client.GetAsync($"/api/relatorios/pedidos-por-anuncio?de={hoje.AddDays(-1):yyyy-MM-dd}&ate={hoje.AddDays(1):yyyy-MM-dd}");
        var json = await relatorio.Content.ReadAsStringAsync();
        relatorio.StatusCode.Should().Be(HttpStatusCode.OK, json);
        using var doc = JsonDocument.Parse(json);
        doc.RootElement.GetProperty("data").GetArrayLength().Should().Be(0, "pedido de origem orgânica não é pedido de anúncio");
    }

    [SkippableFact]
    public async Task CheckoutGuest_SessaoDeAnuncioECampanhaOrganicaNoPedido_PedidoEConversaMantemOAnuncio()
    {
        Skip.If(!_isAvailable, "Docker/PostgreSQL unavailable");
        await using var factory = CriarFactory(MpQueResponde());
        using var client = factory.CreateClient();
        var (rota, c) = await SemearSiteComChatAsync(factory);
        var slug = rota.Split('/')[3];
        var abrir = await client.PostAsJsonAsync($"/api/public/chat/{slug}/sessoes", new
        {
            campanha = new Dictionary<string, object> { ["utm_source"] = "google", ["utm_medium"] = "cpc", ["utm_campaign"] = "fondue-de-natal" },
        });
        abrir.StatusCode.Should().Be(HttpStatusCode.OK);
        using var aberta = JsonDocument.Parse(await abrir.Content.ReadAsStringAsync());
        var token = aberta.RootElement.GetProperty("data").GetProperty("token").GetString()!;
        var pedidoHttp = GuestComCampanha(rota, c, Organica);
        pedidoHttp.Headers.Add("X-Chat-Token", token);

        var resposta = await client.SendAsync(pedidoHttp);

        var corpo = await resposta.Content.ReadAsStringAsync();
        resposta.StatusCode.Should().Be(HttpStatusCode.Created, corpo);
        var pedidoId = (await resposta.Content.ReadFromJsonAsync<IniciarCheckoutGuestResult>())!.PedidoId;
        using var leitura = factory.Services.CreateScope();
        var db = leitura.ServiceProvider.GetRequiredService<EasyStockDbContext>();
        db.SetMobileTenantContext(EmpresaId);
        var pedido = await db.Pedidos.AsNoTracking().SingleAsync(p => p.Id == pedidoId);
        var conversa = await db.AtendimentoConversas.AsNoTracking().SingleAsync(x => x.EmpresaId == EmpresaId && x.Canal == CanalConversa.ChatSite);
        conversa.Canal.Should().Be(CanalConversa.ChatSite);
        conversa.OrigemAnuncio!.Meio.Should().Be("cpc");
        conversa.OrigemAnuncio.Campanha.Should().Be("fondue-de-natal");
        pedido.OrigemAnuncio.Should().Be(conversa.OrigemAnuncio);
        pedido.OrigemAnuncio!.EhOrganica.Should().BeFalse();
    }

    private static IMercadoPagoClient MpQueResponde()
    {
        var mp = Substitute.For<IMercadoPagoClient>();
        mp.CriarPreferenceAsync(Arg.Any<CriarPreferenceCommand>(), Arg.Any<CancellationToken>())
            .Returns(new PreferenceCriadaResult("pref-origem", "https://www.mercadopago.com.br/checkout/origem"));
        return mp;
    }

    private static HttpRequestMessage GuestComCampanha(string rota, Cenario c, Dictionary<string, object> campanha)
    {
        var pedido = new HttpRequestMessage(HttpMethod.Post, rota)
        {
            Content = JsonContent.Create(new
            {
                nome = "Visitante", telefone = "11988887777", cep = "01310100", numero = "10",
                items = new[] { new { cardapioItemId = c.CardapioItemId, qtd = 1 } },
                janelaId = c.JanelaId, dataEntrega = c.DataEntrega, campanha,
            }),
        };
        pedido.Headers.Add("X-Idempotency-Key", Guid.NewGuid().ToString());
        return pedido;
    }
}
