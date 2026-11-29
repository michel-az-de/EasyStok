using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using EasyStock.Domain.Entities.Storefront;
using EasyStock.Infra.Postgre.Data;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace EasyStock.Api.IntegrationTests.Atendimento;

/// <summary>#3479: o preço que a comanda guardou é o combinado; se mudou até o envio, o envio recusa uma vez com o valor novo.</summary>
public sealed partial class PedidoConversaConcorrenciaTests
{
    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)] // o site salva de novo logo antes de confirmar; um preço mandado pelo cliente não conta
    public async Task Comanda_PrecoSobeDepoisDeSalvar_RecusaUmaVezEOSegundoEnvioPassa(bool salvaDeNovo)
    {
        Skip.If(!_isAvailable, "Docker/PostgreSQL unavailable");
        await using var factory = CriarFactory(Provedor(new()));
        using var client = factory.CreateClient();
        var c = await SemearAsync(factory);
        var token = await Link(factory, c.ConversaId);
        var estado = await Estado(client, token);
        await Salvar(client, token, estado,
            estado.Rascunho with { Itens = [new(c.CardapioItemId, 2)], JanelaId = c.JanelaId, DataEntrega = c.DataEntrega });
        await MudarPreco<CardapioItem>(factory, c.CardapioItemId, 12m);
        estado = await Estado(client, token);
        if (salvaDeNovo)
        {
            var salvo = await client.PutAsJsonAsync($"{Rota(token)}/rascunho", new
            {
                estado.Revisao,
                Rascunho = new
                {
                    itens = new[] { new { cardapioItemId = c.CardapioItemId, qtd = 2 } },
                    janelaId = c.JanelaId, dataEntrega = c.DataEntrega,
                    precosVistos = new[] { new { cardapioItemId = c.CardapioItemId, preco = 12m } },
                },
            });
            salvo.StatusCode.Should().Be(HttpStatusCode.OK, await salvo.Content.ReadAsStringAsync());
            estado = await Estado(client, token);
        }
        (await client.GetStringAsync($"{Rota(token)}/comanda")).Should().NotContain("precosVistos");
        var antes = await ContarPedidosAtivos(factory);

        var recusa = await client.PostAsJsonAsync($"{Rota(token)}/confirmar", new { estado.Revisao });

        var corpo = await recusa.Content.ReadAsStringAsync();
        recusa.StatusCode.Should().Be(HttpStatusCode.Conflict, corpo);
        corpo.Should().Contain("Brigadeiro").And.Contain("12,00");
        (await ContarPedidosAtivos(factory)).Should().Be(antes);
        var depois = await Estado(client, token);
        depois.Revisao.Should().BeGreaterThan(estado.Revisao);
        (await Enviar(client, token, depois.Revisao)).Total.Should().Be(29m, "2 × 12 + frete 5");
    }

    [SkippableFact]
    public async Task Comanda_PorcaoPadraoSobeDepoisDeSalvar_Recusa()
    {
        Skip.If(!_isAvailable, "Docker/PostgreSQL unavailable");
        await using var factory = CriarFactory(Provedor(new()));
        using var client = factory.CreateClient();
        var c = await SemearAsync(factory);
        Guid porcaoId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
            db.SetMobileTenantContext(EmpresaId);
            var porcao = CardapioItemVariacao.Criar(c.CardapioItemId, "Caixa com 6", 30m, ehPadrao: true);
            db.Set<CardapioItemVariacao>().Add(porcao);
            await db.SaveChangesAsync();
            porcaoId = porcao.Id;
        }
        var token = await Link(factory, c.ConversaId);
        var estado = await Estado(client, token);
        await Salvar(client, token, estado,
            estado.Rascunho with { Itens = [new(c.CardapioItemId, 1)], JanelaId = c.JanelaId, DataEntrega = c.DataEntrega });
        await MudarPreco<CardapioItemVariacao>(factory, porcaoId, 36m);

        var recusa = await client.PostAsJsonAsync($"{Rota(token)}/confirmar", new { (await Estado(client, token)).Revisao });

        var corpo = await recusa.Content.ReadAsStringAsync();
        recusa.StatusCode.Should().Be(HttpStatusCode.Conflict, corpo);
        corpo.Should().Contain("36,00");
    }

    // A linha que o pedido já reservou segue no preço dele; só o prato acrescentado acompanha o cardápio.
    [SkippableFact]
    public async Task Comanda_AlteracaoComPratoNovoQueSobe_RecusaUmaVez()
    {
        Skip.If(!_isAvailable, "Docker/PostgreSQL unavailable");
        await using var factory = CriarFactory(Provedor(new()));
        using var client = factory.CreateClient();
        var c = await SemearAsync(factory);
        var token = await Link(factory, c.ConversaId);
        var estado = await Estado(client, token);
        await Salvar(client, token, estado,
            estado.Rascunho with { Itens = [new(c.CardapioItemId, 2)], JanelaId = c.JanelaId, DataEntrega = c.DataEntrega });
        await Enviar(client, token, 1);
        Guid coxinhaId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
            db.SetMobileTenantContext(EmpresaId);
            var brigadeiro = await db.CardapioItens.FindAsync(c.CardapioItemId);
            var coxinha = CardapioItem.CriarAvulso(brigadeiro!.StorefrontId, "Coxinha", 6m);
            coxinha.TornarVisivel();
            db.CardapioItens.Add(coxinha);
            await db.SaveChangesAsync();
            coxinhaId = coxinha.Id;
        }
        var ajuste = await Link(factory, c.ConversaId);
        estado = await Estado(client, ajuste);
        await Salvar(client, ajuste, estado, estado.Rascunho with { Itens = [new(c.CardapioItemId, 2), new(coxinhaId, 1)] });
        await MudarPreco<CardapioItem>(factory, c.CardapioItemId, 15m);
        await MudarPreco<CardapioItem>(factory, coxinhaId, 8m);

        var recusa = await client.PostAsJsonAsync($"{Rota(ajuste)}/confirmar", new { revisao = 1 });

        var corpo = await recusa.Content.ReadAsStringAsync();
        recusa.StatusCode.Should().Be(HttpStatusCode.Conflict, corpo);
        corpo.Should().Contain("Coxinha").And.Contain("8,00").And.NotContain("Brigadeiro");
        var depois = await Estado(client, ajuste);
        (await Enviar(client, ajuste, depois.Revisao)).Total.Should().Be(33m, "2 × 10 do pedido + 8 + frete 5");
    }

    [SkippableFact]
    public async Task Comanda_AtendenteConfirmaComPrecoNovo_RecusaEMantemOFreteCombinado()
    {
        Skip.If(!_isAvailable, "Docker/PostgreSQL unavailable");
        await using var factory = CriarFactory(Provedor(new()));
        using var client = factory.CreateClient();
        var c = await SemearAsync(factory);
        var token = await Link(factory, c.ConversaId);
        var combinado = await FreteCombinadoSemHorario(client, token, c.ConversaId, c.CardapioItemId);
        await Salvar(client, token, combinado,
            RascunhoSemHorario(c.CardapioItemId) with { JanelaId = c.JanelaId, DataEntrega = c.DataEntrega });
        await MudarPreco<CardapioItem>(factory, c.CardapioItemId, 12m);
        var estado = await Estado(client, token);
        var rota = $"/api/atendimento/conversas/{c.ConversaId}/comandas-cliente/{estado.LinkId}/confirmar-pedido";

        var recusa = await client.PostAsJsonAsync(rota, new { estado.Revisao });

        recusa.StatusCode.Should().Be(HttpStatusCode.Conflict, await recusa.Content.ReadAsStringAsync());
        var depois = await Estado(client, token);
        depois.FreteCombinado.Should().Be(13.5m);
        var aceito = await client.PostAsJsonAsync(rota, new { depois.Revisao });
        aceito.StatusCode.Should().Be(HttpStatusCode.OK, await aceito.Content.ReadAsStringAsync());
        using var json = JsonDocument.Parse(await aceito.Content.ReadAsStringAsync());
        json.RootElement.GetProperty("data").GetProperty("total").GetDecimal().Should().Be(37.5m, "2 × 12 + frete combinado 13,50");
    }

    [SkippableFact]
    public async Task Comanda_RecusaPorPreco_MantemAEntregaACombinar()
    {
        Skip.If(!_isAvailable, "Docker/PostgreSQL unavailable");
        await using var factory = CriarFactory(Provedor(new()));
        using var client = factory.CreateClient();
        var c = await SemearAsync(factory);
        var token = await Link(factory, c.ConversaId);
        var estado = await Estado(client, token);
        await Salvar(client, token, estado,
            RascunhoSemHorario(c.CardapioItemId) with { JanelaId = c.JanelaId, DataEntrega = c.DataEntrega });
        estado = await Estado(client, token);
        (await client.PostAsJsonAsync($"{Rota(token)}/encaminhar-entrega", new { estado.Revisao })).StatusCode.Should().Be(HttpStatusCode.OK);
        await MudarPreco<CardapioItem>(factory, c.CardapioItemId, 12m);

        var recusa = await client.PostAsJsonAsync($"{Rota(token)}/confirmar", new { estado.Revisao });

        var corpo = await recusa.Content.ReadAsStringAsync();
        recusa.StatusCode.Should().Be(HttpStatusCode.Conflict, corpo);
        corpo.Should().Contain("12,00");
        var depois = await Estado(client, token);
        depois.Revisao.Should().BeGreaterThan(estado.Revisao);
        depois.EntregaACombinar.Should().BeTrue();
    }

    private static async Task MudarPreco<T>(WebApplicationFactory<Program> factory, Guid id, decimal preco) where T : class
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
        db.SetMobileTenantContext(EmpresaId);
        var entidade = await db.Set<T>().FindAsync(id);
        db.Entry(entidade!).Property("PrecoStorefront").CurrentValue = preco;
        await db.SaveChangesAsync();
    }
}
