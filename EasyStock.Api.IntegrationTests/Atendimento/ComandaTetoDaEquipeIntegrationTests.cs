using System.Net;
using System.Net.Http.Json;
using EasyStock.Application.UseCases.Atendimento.Comanda;
using EasyStock.Domain.Entities.Storefront;
using EasyStock.Infra.Postgre.Data;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EasyStock.Api.IntegrationTests.Atendimento;

// #3499: a equipe lança até 9.999 unidades por prato; o cliente segue em 99, mas mantém sem aumentar o que a equipe
// já pôs no rascunho ou no pedido. Os números são literais de propósito: são o contrato visto de fora, pela API.
public sealed partial class PedidoConversaConcorrenciaTests
{
    [SkippableFact]
    public async Task Teto_EquipeGeraPedidoCom120PeloConsole()
    {
        Skip.If(!_isAvailable, "Docker/PostgreSQL unavailable");
        await using var factory = CriarFactory(Provedor(new()));
        using var client = factory.CreateClient();
        var c = await SemearAsync(factory);

        var simulado = await client.PostAsJsonAsync($"/api/atendimento/conversas/{c.ConversaId}/pedido/simulacao", new
        {
            itens = new[] { new { cardapioItemId = c.CardapioItemId, qtd = 120 } },
            janelaId = c.JanelaId, dataEntrega = c.DataEntrega.ToString("yyyy-MM-dd"),
        });
        simulado.StatusCode.Should().Be(HttpStatusCode.OK, await simulado.Content.ReadAsStringAsync());
        var gerado = await TetoGerarPeloConsole(client, c, 120);

        gerado.StatusCode.Should().Be(HttpStatusCode.OK, await gerado.Content.ReadAsStringAsync());
        (await TetoNoBanco(factory, c.CardapioItemId)).Should().Be((1, 120m));
    }

    [SkippableFact]
    public async Task Teto_EquipeSalva60Mais60DoMesmoPratoCombinaFreteEConfirma()
    {
        Skip.If(!_isAvailable, "Docker/PostgreSQL unavailable");
        await using var factory = CriarFactory(Provedor(new()));
        using var client = factory.CreateClient();
        var c = await SemearAsync(factory);
        var porcaoId = await TetoSemearPorcaoPadrao(factory, c.CardapioItemId);
        var token = await Link(factory, c.ConversaId);
        var estado = await Estado(client, token);
        var rota = $"/api/atendimento/conversas/{c.ConversaId}/comandas-cliente/{estado.LinkId}";

        // "Sem porção" e a porção padrão são a mesma porção de venda: o grupo soma 120.
        var salvo = await TetoSalvarPelaEquipe(client, c.ConversaId, estado, estado.Rascunho with
        {
            Itens = [new(c.CardapioItemId, 60), new(c.CardapioItemId, 60, null, porcaoId)],
            JanelaId = c.JanelaId, DataEntrega = c.DataEntrega,
            Endereco = new("20040002", "Rua da sprint", "42", "Centro", "Rio de Janeiro", "RJ", null),
        });
        salvo.StatusCode.Should().Be(HttpStatusCode.OK, await salvo.Content.ReadAsStringAsync());
        estado = await Estado(client, token);
        var encaminhado = await client.PostAsJsonAsync($"{rota}/encaminhar-entrega", new { estado.Revisao });
        encaminhado.StatusCode.Should().Be(HttpStatusCode.OK, await encaminhado.Content.ReadAsStringAsync());
        estado = await Estado(client, token);
        var frete = await client.PostAsJsonAsync($"{rota}/combinar-frete", new { estado.Revisao, Valor = 13.5m });
        frete.StatusCode.Should().Be(HttpStatusCode.OK, await frete.Content.ReadAsStringAsync());
        estado = await Estado(client, token);
        var confirmado = await client.PostAsJsonAsync($"{rota}/confirmar-pedido", new { estado.Revisao });

        confirmado.StatusCode.Should().Be(HttpStatusCode.OK, await confirmado.Content.ReadAsStringAsync());
        (await TetoNoBanco(factory, c.CardapioItemId)).Should().Be((1, 120m));
    }

    [SkippableFact]
    public async Task Teto_EquipeAceita9999ERecusa10000()
    {
        Skip.If(!_isAvailable, "Docker/PostgreSQL unavailable");
        await using var factory = CriarFactory(Provedor(new()));
        using var client = factory.CreateClient();
        var c = await SemearAsync(factory);
        var porcaoId = await TetoSemearPorcaoPadrao(factory, c.CardapioItemId);
        var token = await Link(factory, c.ConversaId);
        var estado = await Estado(client, token);

        var gerado = await TetoGerarPeloConsole(client, c, 10_000);
        var linha = await TetoSalvarPelaEquipe(client, c.ConversaId, estado,
            estado.Rascunho with { Itens = [new(c.CardapioItemId, 10_000)] });
        var soma = await TetoSalvarPelaEquipe(client, c.ConversaId, estado,
            estado.Rascunho with { Itens = [new(c.CardapioItemId, 5_000), new(c.CardapioItemId, 5_000, null, porcaoId)] });

        var corpoGerado = await gerado.Content.ReadAsStringAsync();
        gerado.StatusCode.Should().Be(HttpStatusCode.Conflict, corpoGerado);
        corpoGerado.Should().Contain("9999");
        linha.StatusCode.Should().Be(HttpStatusCode.BadRequest, await linha.Content.ReadAsStringAsync());
        ((int)soma.StatusCode).Should().BeInRange(400, 499, await soma.Content.ReadAsStringAsync());
        (await Estado(client, token)).Revisao.Should().Be(estado.Revisao, "nenhuma recusa grava o rascunho");
        (await TetoNoBanco(factory, c.CardapioItemId)).Should().Be((0, 0m));

        var limite = await TetoSalvarPelaEquipe(client, c.ConversaId, estado,
            estado.Rascunho with { Itens = [new(c.CardapioItemId, 9_999)] });
        limite.StatusCode.Should().Be(HttpStatusCode.OK, await limite.Content.ReadAsStringAsync());
    }

    [SkippableFact]
    public async Task Teto_AlteracaoDoClienteMantendo120EAprovadaPelaEquipe()
    {
        Skip.If(!_isAvailable, "Docker/PostgreSQL unavailable");
        await using var factory = CriarFactory(Provedor(new()));
        using var client = factory.CreateClient();
        var c = await SemearAsync(factory);
        var gerado = await TetoGerarPeloConsole(client, c, 120);
        gerado.StatusCode.Should().Be(HttpStatusCode.OK, await gerado.Content.ReadAsStringAsync());
        var token = await Link(factory, c.ConversaId);
        var estado = await Estado(client, token);

        await Salvar(client, token, estado,
            estado.Rascunho with { Itens = [new(c.CardapioItemId, 120, "sem granulado")] });
        estado = await Estado(client, token);
        var envio = await Enviar(client, token, estado.Revisao);
        envio.Situacao.Should().Be("alteracao_aguardando_confirmacao");
        var aprovado = await client.PostAsJsonAsync(
            $"/api/atendimento/conversas/{c.ConversaId}/comandas-cliente/{estado.LinkId}/confirmar", new { Aceitar = true });

        aprovado.StatusCode.Should().Be(HttpStatusCode.OK, await aprovado.Content.ReadAsStringAsync());
        (await Estado(client, token)).Pedido!.Itens.Should().ContainSingle().Which.Observacao.Should().Be("sem granulado");
        (await TetoNoBanco(factory, c.CardapioItemId)).Should().Be((1, 120m));
    }

    [SkippableFact]
    public async Task Teto_ClienteNaoAumentaAcimaDoQueOPedidoJaTem()
    {
        Skip.If(!_isAvailable, "Docker/PostgreSQL unavailable");
        await using var factory = CriarFactory(Provedor(new()));
        using var client = factory.CreateClient();
        var c = await SemearAsync(factory);
        var gerado = await TetoGerarPeloConsole(client, c, 120);
        gerado.StatusCode.Should().Be(HttpStatusCode.OK, await gerado.Content.ReadAsStringAsync());
        var token = await Link(factory, c.ConversaId);
        var estado = await Estado(client, token);

        var acima = await TetoSalvarPeloCliente(client, token, estado,
            estado.Rascunho with { Itens = [new(c.CardapioItemId, 121)] });

        var corpo = await acima.Content.ReadAsStringAsync();
        acima.StatusCode.Should().Be(HttpStatusCode.BadRequest, corpo);
        corpo.Should().Contain("99");
        (await Estado(client, token)).Revisao.Should().Be(estado.Revisao);
        // Manter e reduzir continuam permitidos, mesmo acima de 99.
        await Salvar(client, token, estado, estado.Rascunho with { Itens = [new(c.CardapioItemId, 120)] });
        estado = await Estado(client, token);
        await Salvar(client, token, estado, estado.Rascunho with { Itens = [new(c.CardapioItemId, 110)] });
        (await TetoNoBanco(factory, c.CardapioItemId)).Should().Be((1, 120m), "salvar o rascunho não muda o pedido");
    }

    [SkippableFact]
    public async Task Teto_ClienteMantemORascunhoDaEquipeSemAumentarEEnvia()
    {
        Skip.If(!_isAvailable, "Docker/PostgreSQL unavailable");
        await using var factory = CriarFactory(Provedor(new()));
        using var client = factory.CreateClient();
        var c = await SemearAsync(factory);
        var token = await Link(factory, c.ConversaId);
        var estado = await Estado(client, token);
        var daEquipe = await TetoSalvarPelaEquipe(client, c.ConversaId, estado, estado.Rascunho with
        {
            Itens = [new(c.CardapioItemId, 120)], JanelaId = c.JanelaId, DataEntrega = c.DataEntrega,
        });
        daEquipe.StatusCode.Should().Be(HttpStatusCode.OK, await daEquipe.Content.ReadAsStringAsync());
        estado = await Estado(client, token);

        var acima = await TetoSalvarPeloCliente(client, token, estado,
            estado.Rascunho with { Itens = [new(c.CardapioItemId, 121)] });

        acima.StatusCode.Should().Be(HttpStatusCode.BadRequest, await acima.Content.ReadAsStringAsync());
        (await Estado(client, token)).Revisao.Should().Be(estado.Revisao);
        await Salvar(client, token, estado,
            estado.Rascunho with { Itens = [new(c.CardapioItemId, 120, "sem granulado")] });
        estado = await Estado(client, token);
        await Enviar(client, token, estado.Revisao);
        (await TetoNoBanco(factory, c.CardapioItemId)).Should().Be((1, 120m));
    }

    // Antes do #3499: a linha de 100 caía em Validar (400) e a soma 60+60 na regra de domínio (422).
    [SkippableTheory]
    [InlineData(false, HttpStatusCode.BadRequest)]
    [InlineData(true, HttpStatusCode.UnprocessableEntity)]
    public async Task Teto_ClienteSemExistenteERecusadoComOMesmoStatusDeAntes(bool somaDeDuasLinhas, HttpStatusCode status)
    {
        Skip.If(!_isAvailable, "Docker/PostgreSQL unavailable");
        await using var factory = CriarFactory(Provedor(new()));
        using var client = factory.CreateClient();
        var c = await SemearAsync(factory);
        var porcaoId = await TetoSemearPorcaoPadrao(factory, c.CardapioItemId);
        var token = await Link(factory, c.ConversaId);
        var estado = await Estado(client, token);

        var recusa = await TetoSalvarPeloCliente(client, token, estado, estado.Rascunho with
        {
            Itens = somaDeDuasLinhas
                ? [new(c.CardapioItemId, 60), new(c.CardapioItemId, 60, null, porcaoId)]
                : [new(c.CardapioItemId, 100)],
        });

        var corpo = await recusa.Content.ReadAsStringAsync();
        (await Estado(client, token)).Revisao.Should().Be(estado.Revisao, "a recusa não grava o rascunho");
        corpo.Should().Contain("99");
        recusa.StatusCode.Should().Be(status, corpo);
    }

    [SkippableFact]
    public async Task Teto_PedidoPeloLinkDoCardapioRecusa100()
    {
        Skip.If(!_isAvailable, "Docker/PostgreSQL unavailable");
        await using var factory = CriarFactory(Provedor(new()));
        using var client = factory.CreateClient();
        var c = await SemearAsync(factory);
        var token = await Link(factory, c.ConversaId);
        Task<HttpResponseMessage> Pedir(params int[] quantidades) => client.PostAsJsonAsync($"{Rota(token)}/pedido", new
        {
            itens = quantidades.Select(qtd => new { cardapioItemId = c.CardapioItemId, qtd }),
            janelaId = c.JanelaId, dataEntrega = c.DataEntrega,
        });

        foreach (var recusa in new[] { await Pedir(100), await Pedir(60, 60) })
        {
            var corpo = await recusa.Content.ReadAsStringAsync();
            recusa.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, corpo);
            corpo.Should().Contain("99");
        }

        (await TetoNoBanco(factory, c.CardapioItemId)).Should().Be((0, 0m));
        var aceito = await Pedir(99);
        aceito.StatusCode.Should().Be(HttpStatusCode.Created, await aceito.Content.ReadAsStringAsync());
    }

    [SkippableFact]
    public async Task Teto_CampoExtraNoCorpoNaoLibera()
    {
        Skip.If(!_isAvailable, "Docker/PostgreSQL unavailable");
        await using var factory = CriarFactory(Provedor(new()));
        using var client = factory.CreateClient();
        var (rotaGuest, c) = await SemearSiteComChatAsync(factory);
        var token = await Link(factory, c.ConversaId);
        var estado = await Estado(client, token);
        var itens = new[] { new { cardapioItemId = c.CardapioItemId, qtd = 100, tetoPorItem = 9999 } };

        var rascunho = await client.PutAsJsonAsync($"{Rota(token)}/rascunho", new
        {
            estado.Revisao, tetoPorItem = 9999, teto = 9999, peloCliente = false,
            rascunho = new { itens, acerto = "estorno", tetoPorItem = 9999, teto = 9999, peloCliente = false },
        });
        var cardapio = await client.PostAsJsonAsync($"{Rota(token)}/pedido", new
        {
            itens, janelaId = c.JanelaId, dataEntrega = c.DataEntrega, tetoPorItem = 9999, teto = 9999,
        });
        using var visitante = new HttpRequestMessage(HttpMethod.Post, rotaGuest)
        {
            Content = JsonContent.Create(new
            {
                nome = "Visitante", telefone = "11988887777", cep = "01310100", numero = "10",
                items = itens, janelaId = c.JanelaId, dataEntrega = c.DataEntrega, tetoPorItem = 9999, teto = 9999,
            }),
        };
        visitante.Headers.Add("X-Idempotency-Key", Guid.NewGuid().ToString());
        var guest = await client.SendAsync(visitante);
        var equipe = await TetoGerarPeloConsole(client, c, 10_000, tetoExtra: 20_000);

        foreach (var (resposta, status) in new[]
        {
            (rascunho, HttpStatusCode.BadRequest), (cardapio, HttpStatusCode.UnprocessableEntity),
            (equipe, HttpStatusCode.Conflict),
        })
            resposta.StatusCode.Should().Be(status, await resposta.Content.ReadAsStringAsync());
        var corpoGuest = await guest.Content.ReadAsStringAsync();
        ((int)guest.StatusCode).Should().BeInRange(400, 499, corpoGuest);
        corpoGuest.Should().Contain("99");
        (await Estado(client, token)).Revisao.Should().Be(estado.Revisao);
        (await TetoNoBanco(factory, c.CardapioItemId)).Should().Be((0, 0m));
    }

    private static Task<HttpResponseMessage> TetoGerarPeloConsole(HttpClient client, Cenario c, int qtd, int? tetoExtra = null) =>
        client.PostAsJsonAsync($"/api/atendimento/conversas/{c.ConversaId}/pedido", new
        {
            clienteId = c.ClienteId, vinculoRevisao = c.VinculoRevisao,
            itens = new[] { new { cardapioItemId = c.CardapioItemId, qtd } },
            janelaId = c.JanelaId, dataEntrega = c.DataEntrega.ToString("yyyy-MM-dd"), forma = "na_entrega",
            tetoPorItem = tetoExtra,
        });

    private static Task<HttpResponseMessage> TetoSalvarPelaEquipe(HttpClient client, Guid conversaId, ComandaClienteResult estado,
        RascunhoComandaCliente dados) =>
        client.PutAsJsonAsync($"/api/atendimento/conversas/{conversaId}/comandas-cliente/{estado.LinkId}/rascunho",
            new { estado.Revisao, Rascunho = dados });

    private static Task<HttpResponseMessage> TetoSalvarPeloCliente(HttpClient client, string token, ComandaClienteResult estado,
        RascunhoComandaCliente dados) =>
        client.PutAsJsonAsync($"{Rota(token)}/rascunho", new { estado.Revisao, Rascunho = dados });

    private static async Task<Guid> TetoSemearPorcaoPadrao(WebApplicationFactory<Program> factory, Guid itemId)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
        db.SetMobileTenantContext(EmpresaId);
        var porcao = CardapioItemVariacao.Criar(itemId, "Unidade", 10m, ehPadrao: true);
        db.Set<CardapioItemVariacao>().Add(porcao);
        await db.SaveChangesAsync();
        return porcao.Id;
    }

    private static async Task<(int Pedidos, decimal Unidades)> TetoNoBanco(WebApplicationFactory<Program> factory, Guid itemId)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
        db.SetMobileTenantContext(EmpresaId);
        var pedidos = await db.Pedidos.IgnoreQueryFilters().Include(p => p.Itens)
            .Where(p => p.EmpresaId == EmpresaId).ToListAsync();
        return (pedidos.Count,
            pedidos.SelectMany(p => p.Itens).Where(i => i.CardapioItemId == itemId).Sum(i => (decimal)i.Quantidade));
    }
}
