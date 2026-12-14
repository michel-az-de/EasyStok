using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using EasyStock.Api.Data;
using EasyStock.Application.Ports.Output.Pagamentos;
using EasyStock.Application.Ports.Output;
using EasyStock.Application.UseCases.Atendimento.Comanda;
using EasyStock.Application.UseCases.Pedidos.Cobranca;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Notifications;
using EasyStock.Domain.Enums;
using EasyStock.Domain.Enums.Notifications;
using EasyStock.Infra.Postgre.Data;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace EasyStock.Api.IntegrationTests.Atendimento;

public sealed partial class PedidoConversaConcorrenciaTests
{
    private static async Task PrepararAvisos(WebApplicationFactory<Program> factory, Guid conversaId)
    {
        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ITenantContextAccessor>().SetCurrentTenant(EmpresaId);
        var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
        await NotificacoesGlobaisSeed.ExecutarAsync(db, NullLogger.Instance);
        db.NotifConfiguracoesCanal.Add(ConfiguracaoCanal.Criar(CanalNotificacao.WhatsApp, "meta", EmpresaId));
        (await db.AtendimentoConversas.SingleAsync(c => c.Id == conversaId)).RegistrarEntrada(DateTime.UtcNow);
        await db.SaveChangesAsync();
    }

    /// <summary>O estorno que o Mercado Pago confirma depois chega ao recibo aberto pelo cliente (GET eventos), sem novo clique.</summary>
    [SkippableFact]
    public async Task Comanda_ConciliacaoExternaAtualizaReciboEStreamSemNovoClique()
    {
        Skip.If(!_isAvailable, "Docker/PostgreSQL unavailable");
        var mp = Provedor(new());
        await using var factory = CriarFactory(mp, NivelAcesso.Admin); using var client = factory.CreateClient();
        var c = await SemearAsync(factory); var token = await Link(factory, c.ConversaId); var estado = await Estado(client, token);
        await Salvar(client, token, estado, estado.Rascunho with { Itens = [new(c.CardapioItemId, 3)], JanelaId = c.JanelaId, DataEntrega = c.DataEntrega });
        var envio = await Enviar(client, token, 1);
        var pagamento = new PagamentoMercadoPago("600001", "approved", null, envio.PedidoId.ToString(), 35, DateTime.UtcNow, "pix", "bank_transfer");
        mp.ConsultarPagamentoAsync("600001", Arg.Any<CancellationToken>()).Returns(pagamento);
        mp.ListarEstornosAsync("600001", Arg.Any<CancellationToken>()).Returns(Array.Empty<EstornoMercadoPagoResult>());
        mp.EstornarAsync("600001", 20, Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new EstornoMercadoPagoResult("960001", 20, "pending", "600001", DateTime.UtcNow));
        await ConfirmarPagamento(factory, envio.PedidoId, "600001", 35);
        var ajuste = await Link(factory, c.ConversaId); estado = await Estado(client, ajuste);
        await Salvar(client, ajuste, estado, estado.Rascunho with { Itens = [new(c.CardapioItemId, 1)], Acerto = "estorno" }); await Enviar(client, ajuste, 1);
        var resposta = await client.PostAsJsonAsync($"/api/atendimento/conversas/{c.ConversaId}/comandas-cliente/{estado.LinkId}/confirmar", new { Aceitar = true });
        resposta.StatusCode.Should().Be(HttpStatusCode.OK, await resposta.Content.ReadAsStringAsync());
        estado = await Estado(client, ajuste);
        estado.Acerto!.Valor.Should().Be(20); estado.Acerto.Situacao.Should().Be("pendente");
        estado.Financeiro!.Devolvido.Should().Be(0); estado.Financeiro.Reservado.Should().Be(20);

        using var prazo = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        using var stream = await client.GetAsync($"{Rota(ajuste)}/eventos", HttpCompletionOption.ResponseHeadersRead, prazo.Token);
        using var leitor = new StreamReader(await stream.Content.ReadAsStreamAsync(prazo.Token));
        await leitor.ReadLineAsync(prazo.Token); await leitor.ReadLineAsync(prazo.Token);
        mp.ConsultarEstornoAsync("600001", "960001", Arg.Any<CancellationToken>()).Returns(new EstornoMercadoPagoResult("960001", 20, "approved", "600001", DateTime.UtcNow));
        for (var i = 0; i < 2; i++)
        {
            using var scope = factory.Services.CreateScope();
            (await scope.ServiceProvider.GetRequiredService<IEstornosOnlineService>().SincronizarPagamentoAsync(pagamento)).Should().BeTrue();
        }
        string? linha;
        do { linha = await leitor.ReadLineAsync(prazo.Token); } while (linha is not null && !linha.StartsWith("data:", StringComparison.Ordinal));
        var recebido = JsonSerializer.Deserialize<ComandaClienteResult>(linha![5..], ComandaClienteUseCase.Json)!;
        recebido.Envio!.Situacao.Should().Be("estorno_confirmado");
        recebido.Acerto!.Devolucoes.Should().ContainSingle().Which.Meio.Should().Be("pix");
        recebido.Financeiro!.Devolvido.Should().Be(20); recebido.Financeiro.Alocado.Should().Be(15);
        using (var scope = factory.Services.CreateScope())
            (await scope.ServiceProvider.GetRequiredService<EasyStockDbContext>().Set<PedidoEstornoOnline>().SingleAsync())
                .Situacao.Should().Be(PedidoEstornoOnline.Confirmado);
        (await client.PostAsJsonAsync($"{Rota(ajuste)}/nova-edicao", new { })).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [SkippableFact]
    public async Task Comanda_AcertoMistoNaoContaOperacaoRecusadaComoDinheiroDevolvido()
    {
        Skip.If(!_isAvailable, "Docker/PostgreSQL unavailable");
        var mp = Provedor(new());
        await using var factory = CriarFactory(mp, NivelAcesso.Admin); using var client = factory.CreateClient();
        var c = await SemearAsync(factory); var token = await Link(factory, c.ConversaId); var estado = await Estado(client, token);
        await Salvar(client, token, estado, estado.Rascunho with { Itens = [new(c.CardapioItemId, 3)], JanelaId = c.JanelaId, DataEntrega = c.DataEntrega });
        var envio = await Enviar(client, token, 1);
        mp.ConsultarPagamentoAsync("610001", Arg.Any<CancellationToken>()).Returns(new PagamentoMercadoPago("610001", "approved", null, envio.PedidoId.ToString(), 35, DateTime.UtcNow, "pix", "bank_transfer"));
        await ConfirmarPagamento(factory, envio.PedidoId, "610001", 35);
        var acrescimo = await Link(factory, c.ConversaId); estado = await Estado(client, acrescimo);
        await Salvar(client, acrescimo, estado, estado.Rascunho with { Itens = [new(c.CardapioItemId, 4)] }); await Enviar(client, acrescimo, 1);
        (await client.PostAsJsonAsync($"/api/atendimento/conversas/{c.ConversaId}/comandas-cliente/{estado.LinkId}/confirmar", new { Aceitar = true })).EnsureSuccessStatusCode();
        mp.ConsultarPagamentoAsync("610002", Arg.Any<CancellationToken>()).Returns(new PagamentoMercadoPago("610002", "approved", null, envio.PedidoId.ToString(), 10, DateTime.UtcNow, "pix", "bank_transfer"));
        await ConfirmarPagamento(factory, envio.PedidoId, "610002", 10);
        mp.ListarEstornosAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Array.Empty<EstornoMercadoPagoResult>());
        mp.EstornarAsync(Arg.Any<string>(), Arg.Any<decimal>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(call =>
            new EstornoMercadoPagoResult(call.ArgAt<string>(0) == "610001" ? "961001" : "961002", call.Arg<decimal>(),
                call.ArgAt<string>(0) == "610002" ? "approved" : "rejected", call.ArgAt<string>(0), DateTime.UtcNow));
        var ajuste = await Link(factory, c.ConversaId); estado = await Estado(client, ajuste);
        await Salvar(client, ajuste, estado, estado.Rascunho with { Itens = [new(c.CardapioItemId, 1)], Acerto = "estorno" }); await Enviar(client, ajuste, 1);
        (await client.PostAsJsonAsync($"/api/atendimento/conversas/{c.ConversaId}/comandas-cliente/{estado.LinkId}/confirmar", new { Aceitar = true })).EnsureSuccessStatusCode();
        estado = await Estado(client, ajuste);
        estado.Envio!.Situacao.Should().Be("estorno_recusado"); estado.Acerto!.Valor.Should().Be(30);
        estado.Acerto.Devolucoes.Should().HaveCount(2);
        estado.Acerto.Devolucoes.Where(d => d.Situacao == "confirmado").Sum(d => d.Valor).Should().Be(10);
        estado.Acerto.Devolucoes.Where(d => d.Situacao == "recusado").Sum(d => d.Valor).Should().Be(20);
        estado.Financeiro!.Devolvido.Should().Be(10); estado.Financeiro.Reservado.Should().Be(0); estado.Financeiro.Alocado.Should().Be(35);
    }
}
