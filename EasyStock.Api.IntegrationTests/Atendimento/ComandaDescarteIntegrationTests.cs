using System.Net;
using System.Text.Json;
using EasyStock.Api.Services.Operacao;
using EasyStock.Application.UseCases.Atendimento.ChatSite;
using EasyStock.Application.UseCases.Atendimento.Comanda;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Infra.Postgre.Data;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EasyStock.Api.IntegrationTests.Atendimento;

public sealed partial class PedidoConversaConcorrenciaTests
{
    [SkippableFact]
    public async Task Comanda_DescarteVenceOLinkAvisaAConversaEMantemOSalvoSemEdicao()
    {
        Skip.If(!_isAvailable, "Docker/PostgreSQL unavailable");
        await using var factory = CriarFactory(Provedor(new()));
        using var client = factory.CreateClient();
        var c = await SemearAsync(factory);
        var vazio = await Link(factory, c.ConversaId);
        var salvo = await Link(factory, c.ConversaId);
        var semItens = await Estado(client, vazio);
        var comItens = await Estado(client, salvo);
        await Salvar(client, salvo, comItens, comItens.Rascunho with { Itens = [new(c.CardapioItemId, 1)] });
        var rota = $"/api/atendimento/conversas/{c.ConversaId}/comandas-cliente";

        (await client.DeleteAsync($"/api/atendimento/conversas/{Guid.NewGuid()}/comandas-cliente/{comItens.LinkId}"))
            .StatusCode.Should().Be(HttpStatusCode.NotFound, "o link é de outra conversa");
        (await client.GetAsync($"{Rota(salvo)}/comanda")).StatusCode.Should().Be(HttpStatusCode.OK, "a recusa não vence o link");

        using var aoVivo = factory.Services.GetRequiredService<OperacaoEventBroker>().SubscribeOperacao("descarte", EmpresaId);
        foreach (var linkId in new[] { comItens.LinkId, semItens.LinkId })
            (await client.DeleteAsync($"{rota}/{linkId}")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        aoVivo.Slot.Queue.Should().Contain(m => m.Evento == ComandaClienteUseCase.Evento && m.Dados.Contains(c.ConversaId.ToString()));
        (await client.GetAsync($"{Rota(salvo)}/comanda")).StatusCode.Should().Be(HttpStatusCode.Gone);
        using var json = JsonDocument.Parse(await client.GetStringAsync(rota));
        var lista = json.RootElement.GetProperty("data").Deserialize<List<ComandaClienteResult>>(ComandaClienteUseCase.Json)!;
        var restante = lista.Should().ContainSingle("o link sem salvamento sai da lista").Which;
        restante.LinkId.Should().Be(comItens.LinkId);
        restante.PodeEditar.Should().BeFalse();
    }

    [SkippableFact]
    public async Task Comanda_DescarteNaoAlcancaLinkDeOutraEmpresa()
    {
        Skip.If(!_isAvailable, "Docker/PostgreSQL unavailable");
        await using var factory = CriarFactory(Provedor(new()));
        using var client = factory.CreateClient();
        await SemearAsync(factory);
        var empresa = Empresa.Criar("Descarte de outra empresa", null);
        var conversa = Conversa.Abrir(empresa.Id, Guid.NewGuid().ToString("N"), DateTime.UtcNow,
            "Outra loja", canal: CanalConversa.ChatSite);
        var alheio = LinkCardapioConversa.Gerar(empresa.Id, conversa.Id,
            AcessoChatSite.HashDoToken(Guid.NewGuid().ToString("N")), DateTime.UtcNow);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
            using var semRls = db.UseRowLevelSecurityBypass();
            db.AddRange(empresa, conversa, alheio);
            await db.SaveChangesAsync();
        }

        using var resposta = await client.DeleteAsync($"/api/atendimento/conversas/{conversa.Id}/comandas-cliente/{alheio.Id}");

        resposta.StatusCode.Should().Be(HttpStatusCode.NotFound, await resposta.Content.ReadAsStringAsync());
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
            using var semRls = db.UseRowLevelSecurityBypass();
            var intacto = await db.LinksCardapioConversa.IgnoreQueryFilters().SingleAsync(l => l.Id == alheio.Id);
            intacto.ExpiraEm.Should().BeAfter(DateTime.UtcNow, "o link da outra empresa segue valendo");
        }
    }

    [SkippableFact]
    public async Task Comanda_DescarteDeLinkJaEnviadoRespondeConflito()
    {
        Skip.If(!_isAvailable, "Docker/PostgreSQL unavailable");
        await using var factory = CriarFactory(Provedor(new()));
        using var client = factory.CreateClient();
        var c = await SemearAsync(factory);
        var token = await Link(factory, c.ConversaId);
        var estado = await Estado(client, token);
        await Salvar(client, token, estado, estado.Rascunho with { Itens = [new(c.CardapioItemId, 1)], JanelaId = c.JanelaId, DataEntrega = c.DataEntrega });
        await Enviar(client, token, 1);

        var resposta = await client.DeleteAsync($"/api/atendimento/conversas/{c.ConversaId}/comandas-cliente/{estado.LinkId}");

        resposta.StatusCode.Should().Be(HttpStatusCode.Conflict, await resposta.Content.ReadAsStringAsync());
        (await Estado(client, token)).Pedido.Should().NotBeNull("o comprovante continua aberto");
    }
}
