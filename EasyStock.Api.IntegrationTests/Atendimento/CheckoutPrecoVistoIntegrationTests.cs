using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using EasyStock.Application.UseCases.FeatureFlags;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Storefront;
using EasyStock.Infra.Postgre.Data;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;

namespace EasyStock.Api.IntegrationTests.Atendimento;

/// <summary>#3479: o subtotal dos itens que o cliente viu, quando enviado, tem de bater com o cardápio na hora do pedido.</summary>
public sealed partial class PedidoConversaConcorrenciaTests
{
    [SkippableFact]
    public async Task CheckoutGuest_PrecoMudouDepoisDoCarrinho_RecusaComOValorAtualEAceitaOSegundoEnvio()
    {
        Skip.If(!_isAvailable, "Docker/PostgreSQL unavailable");
        await using var factory = CriarFactory(Provedor(new()));
        using var client = factory.CreateClient();
        var slug = $"sf-preco-{Guid.NewGuid():N}"[..20];
        var c = await SemearAsync(factory, slug);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
            db.SetMobileTenantContext(EmpresaId);
            db.TenantFeatureFlags.AddRange(
                TenantFeatureFlag.Criar(EmpresaId, FeatureCatalogo.ModuloAtendimento, true, "teste@local.invalid"),
                TenantFeatureFlag.Criar(EmpresaId, FeatureCatalogo.CanalChatSite, true, "teste@local.invalid"));
            await db.SaveChangesAsync();
        }
        await MudarPreco<CardapioItem>(factory, c.CardapioItemId, 12m);
        var antes = await ContarPedidosAtivos(factory);
        var chave = Guid.NewGuid();
        Task<HttpResponseMessage> Pedir(decimal subtotal)
        {
            var pedido = new HttpRequestMessage(HttpMethod.Post, $"/api/storefront/{slug}/checkout/guest")
            {
                Content = JsonContent.Create(new
                {
                    nome = "Visitante", telefone = "11988887777", cep = "01310100", numero = "10",
                    items = new[] { new { cardapioItemId = c.CardapioItemId, qtd = 2 } },
                    janelaId = c.JanelaId, dataEntrega = c.DataEntrega, subtotalItensVisto = subtotal,
                }),
            };
            pedido.Headers.Add("X-Idempotency-Key", chave.ToString());
            return client.SendAsync(pedido);
        }

        var recusa = await Pedir(20m);

        var corpo = await recusa.Content.ReadAsStringAsync();
        recusa.StatusCode.Should().Be(HttpStatusCode.Conflict, corpo);
        using (var erro = JsonDocument.Parse(corpo))
        {
            var detalhe = erro.RootElement.GetProperty("error");
            detalhe.GetProperty("code").GetString().Should().Be("PRECO_ALTERADO");
            detalhe.GetProperty("subtotalItens").GetDecimal().Should().Be(24m);
        }
        (await ContarPedidosAtivos(factory)).Should().Be(antes);
        var aceito = await Pedir(24m);
        aceito.StatusCode.Should().Be(HttpStatusCode.Created, await aceito.Content.ReadAsStringAsync());
    }

    [SkippableFact]
    public async Task LinkDaConversa_PrecoMudouDepoisDoCardapio_RecusaEOMesmoLinkServe()
    {
        Skip.If(!_isAvailable, "Docker/PostgreSQL unavailable");
        await using var factory = CriarFactory(Provedor(new()));
        using var client = factory.CreateClient();
        var c = await SemearAsync(factory);
        var token = await Link(factory, c.ConversaId);
        await MudarPreco<CardapioItem>(factory, c.CardapioItemId, 12m);
        var antes = await ContarPedidosAtivos(factory);
        Task<HttpResponseMessage> Pedir(decimal subtotal) => client.PostAsJsonAsync($"{Rota(token)}/pedido", new
        {
            itens = new[] { new { cardapioItemId = c.CardapioItemId, qtd = 2 } },
            janelaId = c.JanelaId, dataEntrega = c.DataEntrega, subtotalItensVisto = subtotal,
        });

        var recusa = await Pedir(20m);

        var corpo = await recusa.Content.ReadAsStringAsync();
        recusa.StatusCode.Should().Be(HttpStatusCode.Conflict, corpo);
        corpo.Should().Contain("PRECO_ALTERADO");
        (await ContarPedidosAtivos(factory)).Should().Be(antes);
        var aceito = await Pedir(24m);
        aceito.IsSuccessStatusCode.Should().BeTrue(await aceito.Content.ReadAsStringAsync());
    }
}
