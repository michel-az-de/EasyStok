using System.Net;
using System.Net.Http.Json;
using EasyStock.Application.Ports.Output.Pagamentos;
using EasyStock.Application.UseCases.FeatureFlags;
using EasyStock.Application.UseCases.Storefront.Checkout;
using EasyStock.Domain.Entities;
using EasyStock.Infra.Postgre.Data;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace EasyStock.Api.IntegrationTests.Atendimento;

public sealed partial class PedidoConversaConcorrenciaTests
{
    // #3478: três linhas de 99 do mesmo prato viravam um pedido de 297 unidades.
    [SkippableFact]
    public async Task CheckoutGuest_TresLinhasDe99DoMesmoPrato_RecusaSemCriarPedido()
    {
        Skip.If(!_isAvailable, "Docker/PostgreSQL unavailable");
        var mp = Substitute.For<IMercadoPagoClient>();
        await using var factory = CriarFactory(mp);
        using var client = factory.CreateClient();
        var (rota, c) = await SemearSiteComChatAsync(factory);
        var antes = await ContarPedidosAtivos(factory);

        var resposta = await client.SendAsync(Guest(rota, c, Guid.NewGuid(), 99, 99, 99));

        var corpo = await resposta.Content.ReadAsStringAsync();
        ((int)resposta.StatusCode).Should().BeInRange(400, 499, corpo);
        corpo.Should().Contain("99");
        (await ContarPedidosAtivos(factory)).Should().Be(antes);
        await mp.DidNotReceive().CriarPreferenceAsync(Arg.Any<CriarPreferenceCommand>(), Arg.Any<CancellationToken>());
    }

    // #3478: o cliente fecha a página com o Mercado Pago respondendo e reenvia com a mesma chave.
    [SkippableFact]
    public async Task CheckoutGuest_PaginaFechadaDuranteOMercadoPago_ReenvioRecuperaOMesmoPedido()
    {
        Skip.If(!_isAvailable, "Docker/PostgreSQL unavailable");
        var chamou = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var liberar = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<PreferenceCriadaResult> Responder(CancellationToken token)
        {
            chamou.TrySetResult();
            await liberar.Task.WaitAsync(token);
            return new PreferenceCriadaResult("pref-fechada", "https://www.mercadopago.com.br/checkout/fechada");
        }
        var mp = Substitute.For<IMercadoPagoClient>();
        mp.CriarPreferenceAsync(Arg.Any<CriarPreferenceCommand>(), Arg.Any<CancellationToken>())
            .Returns(x => Responder(x.Arg<CancellationToken>()));
        await using var factory = CriarFactory(mp);
        using var client = factory.CreateClient();
        var (rota, c) = await SemearSiteComChatAsync(factory);
        var antes = await ContarPedidosAtivos(factory);
        var chave = Guid.NewGuid();

        using var pagina = new CancellationTokenSource();
        var primeiro = client.SendAsync(Guest(rota, c, chave, 1), pagina.Token);
        await chamou.Task.WaitAsync(TimeSpan.FromSeconds(60));
        await pagina.CancelAsync();
        await FluentActions.Awaiting(() => primeiro).Should().ThrowAsync<OperationCanceledException>();
        await Task.Delay(300);
        liberar.SetResult();

        // O servidor segue depois que o cliente saiu; espera a cobrança aparecer.
        for (var i = 0; i < 100 && await ContarCobrancas(factory) == 0; i++) await Task.Delay(100);
        var reenvio = await client.SendAsync(Guest(rota, c, chave, 1));

        var corpo = await reenvio.Content.ReadAsStringAsync();
        reenvio.StatusCode.Should().Be(HttpStatusCode.Created, corpo);
        var pedido = (await reenvio.Content.ReadFromJsonAsync<IniciarCheckoutGuestResult>())!;
        pedido.LinkPagamento.Should().Be("https://www.mercadopago.com.br/checkout/fechada");
        (await ContarPedidosAtivos(factory)).Should().Be(antes + 1);
        (await ContarCobrancas(factory)).Should().Be(1);
    }

    private static async Task<(string Rota, Cenario Cenario)> SemearSiteComChatAsync(WebApplicationFactory<Program> factory)
    {
        var slug = $"sf-guest-{Guid.NewGuid():N}"[..20];
        var cenario = await SemearAsync(factory, slug);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
        db.SetMobileTenantContext(EmpresaId);
        db.TenantFeatureFlags.AddRange(
            TenantFeatureFlag.Criar(EmpresaId, FeatureCatalogo.ModuloAtendimento, true, "teste@local.invalid"),
            TenantFeatureFlag.Criar(EmpresaId, FeatureCatalogo.CanalChatSite, true, "teste@local.invalid"));
        await db.SaveChangesAsync();
        return ($"/api/storefront/{slug}/checkout/guest", cenario);
    }

    private static HttpRequestMessage Guest(string rota, Cenario c, Guid chave, params int[] quantidades)
    {
        var pedido = new HttpRequestMessage(HttpMethod.Post, rota)
        {
            Content = JsonContent.Create(new
            {
                nome = "Visitante", telefone = "11988887777", cep = "01310100", numero = "10",
                items = quantidades.Select(qtd => new { cardapioItemId = c.CardapioItemId, qtd }),
                janelaId = c.JanelaId, dataEntrega = c.DataEntrega,
            }),
        };
        pedido.Headers.Add("X-Idempotency-Key", chave.ToString());
        return pedido;
    }

    private static async Task<int> ContarCobrancas(WebApplicationFactory<Program> factory)
    {
        using var scope = factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<EasyStockDbContext>().CobrancasPedido.IgnoreQueryFilters()
            .CountAsync(p => p.EmpresaId == EmpresaId);
    }
}
