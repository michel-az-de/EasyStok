using System.Net;
using System.Net.Http.Json;
using EasyStock.Application.UseCases.Atendimento.Comanda;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Entities.Storefront;
using EasyStock.Infra.Postgre.Data;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EasyStock.Api.IntegrationTests.Atendimento;

/// <summary>#3604: o aceite da equipe confere o preço que o cliente viu, e o envio da alteração confere o cupom.</summary>
public sealed partial class PedidoConversaConcorrenciaTests
{
    // Redução com prato novo espera a equipe; se o preço do prato mudou nesse meio tempo, o aceite recusa e a recusa segue possível.
    [SkippableFact]
    public async Task Comanda_AceiteDaEquipeComPratoNovoQueSubiu_RecusaSemMudarOPedido()
    {
        Skip.If(!_isAvailable, "Docker/PostgreSQL unavailable");
        await using var factory = CriarFactory(Provedor(new()));
        using var client = factory.CreateClient();
        var c = await SemearAsync(factory);
        var pedidoId = await PedidoComDoisAsync(factory, client, c);
        var coxinhaId = await NovoPratoAsync(factory, c.CardapioItemId, "Coxinha", 6m);
        var ajuste = await Link(factory, c.ConversaId);
        var estado = await Estado(client, ajuste);
        await Salvar(client, ajuste, estado, estado.Rascunho with { Itens = [new(c.CardapioItemId, 1), new(coxinhaId, 1)] });
        (await Enviar(client, ajuste, (await Estado(client, ajuste)).Revisao)).Situacao
            .Should().Be(ConfirmarAlteracaoComandaUseCase.SituacaoAguardandoConfirmacao);
        await MudarPreco<CardapioItem>(factory, coxinhaId, 8m);
        var rota = $"/api/atendimento/conversas/{c.ConversaId}/comandas-cliente/{estado.LinkId}/confirmar";

        var aceite = await client.PostAsJsonAsync(rota, new { Aceitar = true });

        var corpo = await aceite.Content.ReadAsStringAsync();
        aceite.StatusCode.Should().Be(HttpStatusCode.Conflict, corpo);
        corpo.Should().Contain("Coxinha").And.Contain("8,00").And.Contain("Recuse");
        (await TotalAsync(factory, pedidoId)).Should().Be(25m, "2 × 10 + frete 5, sem a alteração");
        var recusa = await client.PostAsJsonAsync(rota, new { Aceitar = false });
        recusa.StatusCode.Should().Be(HttpStatusCode.OK, await recusa.Content.ReadAsStringAsync());
    }

    // O cupom que não vale recusava só no aceite: a equipe não conseguia aceitar e o automático devolvia erro com o
    // envio já gravado. Agora o envio recusa e o link segue aberto para mandar sem o cupom.
    [SkippableFact]
    public async Task Comanda_AlteracaoComCupomIndisponivel_RecusaNoEnvioEOReenvioPassa()
    {
        Skip.If(!_isAvailable, "Docker/PostgreSQL unavailable");
        await using var factory = CriarFactory(Provedor(new()));
        using var client = factory.CreateClient();
        var c = await SemearAsync(factory);
        var pedidoId = await PedidoComDoisAsync(factory, client, c);
        var ajuste = await Link(factory, c.ConversaId);
        var estado = await Estado(client, ajuste);
        await Salvar(client, ajuste, estado, estado.Rascunho with { Itens = [new(c.CardapioItemId, 3)], CodigoCupom = "CB-NAOEXISTE" });

        var recusa = await client.PostAsJsonAsync($"{Rota(ajuste)}/confirmar", new { (await Estado(client, ajuste)).Revisao });

        recusa.StatusCode.Should().Be(HttpStatusCode.BadRequest, await recusa.Content.ReadAsStringAsync());
        (await TotalAsync(factory, pedidoId)).Should().Be(25m, "o envio recusado não grava nada");
        estado = await Estado(client, ajuste);
        await Salvar(client, ajuste, estado, estado.Rascunho with { CodigoCupom = null });
        (await Enviar(client, ajuste, (await Estado(client, ajuste)).Revisao)).Total.Should().Be(35m, "3 × 10 + frete 5");
    }

    // A conferência do cupom no envio usa o total proposto: pedido já pago que ganha um prato ainda usa o cupom.
    [SkippableFact]
    public async Task Comanda_PedidoPagoComAcrescimoECupom_PassaNoEnvio()
    {
        Skip.If(!_isAvailable, "Docker/PostgreSQL unavailable");
        await using var factory = CriarFactory(Provedor(new()));
        using var client = factory.CreateClient();
        var c = await SemearAsync(factory);
        var primeiro = await PedidoComDoisAsync(factory, client, c);
        string codigo;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
            db.SetMobileTenantContext(EmpresaId);
            var credito = CreditoClienteComanda.Criar(EmpresaId, c.ClienteId, primeiro, Guid.NewGuid(), 5m, DateTime.UtcNow);
            db.Add(credito);
            (await db.Pedidos.SingleAsync(p => p.Id == primeiro)).Status = "entregue";
            await db.SaveChangesAsync();
            codigo = credito.Codigo;
        }
        var pedidoId = await PedidoComDoisAsync(factory, client, c);
        await ConfirmarPagamento(factory, pedidoId, "cupom-pago-3604", 25m);
        var ajuste = await Link(factory, c.ConversaId);
        var estado = await Estado(client, ajuste);
        await Salvar(client, ajuste, estado, estado.Rascunho with { Itens = [new(c.CardapioItemId, 3)], CodigoCupom = codigo });

        var envio = await Enviar(client, ajuste, (await Estado(client, ajuste)).Revisao);

        envio.CupomAplicado!.Valor.Should().Be(5m);
        (await TotalAsync(factory, pedidoId)).Should().Be(35m);
    }

    private static async Task<Guid> PedidoComDoisAsync(WebApplicationFactory<Program> factory, HttpClient client, Cenario c)
    {
        var token = await Link(factory, c.ConversaId);
        var estado = await Estado(client, token);
        await Salvar(client, token, estado,
            estado.Rascunho with { Itens = [new(c.CardapioItemId, 2)], JanelaId = c.JanelaId, DataEntrega = c.DataEntrega });
        return (await Enviar(client, token, (await Estado(client, token)).Revisao)).PedidoId;
    }

    private static async Task<Guid> NovoPratoAsync(WebApplicationFactory<Program> factory, Guid modeloId, string nome, decimal preco)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
        db.SetMobileTenantContext(EmpresaId);
        var modelo = await db.CardapioItens.FindAsync(modeloId);
        var prato = CardapioItem.CriarAvulso(modelo!.StorefrontId, nome, preco);
        prato.TornarVisivel();
        db.CardapioItens.Add(prato);
        await db.SaveChangesAsync();
        return prato.Id;
    }

    private static async Task<decimal> TotalAsync(WebApplicationFactory<Program> factory, Guid pedidoId)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
        db.SetMobileTenantContext(EmpresaId);
        return (await db.Pedidos.AsNoTracking().SingleAsync(p => p.Id == pedidoId)).Total.Valor;
    }
}
