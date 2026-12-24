using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using EasyStock.Application.Ports.Output.Pagamentos;
using EasyStock.Domain.Enums;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Api.BackgroundServices;
using EasyStock.Application.UseCases.Atendimento.Comanda;
using EasyStock.Application.UseCases.CriarPedido;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Pagamentos;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Domain.Sales;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace EasyStock.Api.IntegrationTests.Atendimento;

public sealed partial class PedidoConversaConcorrenciaTests
{
    /// <summary>#4072: a rotina das 4h cancela antes de encerrar; o pedido da equipe e o com pagamento em análise seguem intocados.</summary>
    [SkippableTheory]
    [InlineData("site")]
    [InlineData("site com pagamento em análise")]
    [InlineData("equipe no WhatsApp")]
    [InlineData("equipe no chat do site")]
    public async Task RodadaNoturna_PedidoDoSiteVencidoEConversaSaemJuntos_OsDemaisFicam(string caso)
    {
        var sai = caso == "site";
        Skip.If(!_isAvailable, "Docker/PostgreSQL unavailable");
        var mp = Provedor(new ConcurrentDictionary<string, CriarPreferenceCommand>());
        mp.ObterContaRecebedoraAsync(Arg.Any<CancellationToken>()).Returns("conta-da-prova");
        await using var factory = CriarFactory(mp, NivelAcesso.Admin);
        using var client = factory.CreateClient();
        var c = await SemearAsync(factory);
        var criado = await client.PostAsJsonAsync($"/api/atendimento/conversas/{c.ConversaId}/pedido", new {
            c.ClienteId, c.VinculoRevisao,
            Itens = new[] { new { CardapioItemId = c.CardapioItemId, Qtd = 6 } },
            c.JanelaId, c.DataEntrega, Forma = "online" });
        criado.StatusCode.Should().Be(HttpStatusCode.OK, await criado.Content.ReadAsStringAsync());
        using var criacao = JsonDocument.Parse(await criado.Content.ReadAsStringAsync());
        var pedidoId = criacao.RootElement.GetProperty("data").Deserialize<PedidoConversaGeradoResult>(ComandaClienteUseCase.Json)!.PedidoId;

        var antes = DateTime.UtcNow.AddDays(-8);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
            db.SetMobileTenantContext(EmpresaId);
            if (caso != "equipe no WhatsApp")
                await db.Pedidos.Where(p => p.Id == pedidoId).ExecuteUpdateAsync(s => s.SetProperty(p => p.Origem, OrigemPedido.Storefront));
            if (caso.StartsWith("site", StringComparison.Ordinal))
                (await db.Set<PedidoEvento>().Where(e => e.PedidoId == pedidoId && e.Tipo == PedidoEvento.TipoCriado).ExecuteDeleteAsync())
                    .Should().Be(1, "o pedido lançado pelo atendimento grava quem o criou");
            if (caso == "site com pagamento em análise")
                mp.BuscarPagamentosPorReferenciaAsync(pedidoId.ToString(), Arg.Any<CancellationToken>()).Returns(
                    [new PagamentoMercadoPago("pay-1", "in_process", null, pedidoId.ToString(), 25m, null, "pix", "bank_transfer", CollectorId: "conta-da-prova")]);
            await db.Set<CobrancaPedido>().Where(p => p.PedidoId == pedidoId)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.ExpiraEm, DateTime.UtcNow.AddDays(-2)));
            await db.AtendimentoMensagens.Where(m => m.ConversaId == c.ConversaId)
                .ExecuteUpdateAsync(s => s.SetProperty(m => m.EnviadaEm, antes));
            await db.AtendimentoConversas.Where(x => x.Id == c.ConversaId).ExecuteUpdateAsync(s => s
                .SetProperty(x => x.IniciadaEm, antes)
                .SetProperty(x => x.UltimaMensagemEm, antes)
                .SetProperty(x => x.UltimaMensagemEntradaEm, (DateTime?)antes));
        }

        await new EncerramentoNoturnoBackgroundService(factory.Services, factory.Services.GetRequiredService<IConfiguration>(),
            TimeProvider.System, NullLogger<EncerramentoNoturnoBackgroundService>.Instance).RodadaAsync(CancellationToken.None);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
            db.SetMobileTenantContext(EmpresaId);
            var status = await db.Pedidos.Where(p => p.Id == pedidoId).Select(p => p.Status).SingleAsync();
            var situacao = await db.AtendimentoConversas.Where(x => x.Id == c.ConversaId).Select(x => x.Situacao).SingleAsync();
            status.Should().Be(sai ? StatusPedidoMapper.Cancelado : StatusPedidoMapper.AguardandoPagamento);
            (situacao == SituacaoConversa.Encerrada).Should().Be(sai);
            // Nada sai para o cliente de madrugada: a única mensagem nova é a nota interna do encerramento.
            var novas = await db.AtendimentoMensagens.Where(m => m.ConversaId == c.ConversaId && m.EnviadaEm > antes)
                .Select(m => new { m.Autor, m.ExternoId }).ToListAsync();
            novas.Should().HaveCount(sai ? 1 : 0);
            novas.Should().NotContain(m => m.ExternoId != null || m.Autor != AutorMensagem.Sistema);
        }
    }
}
