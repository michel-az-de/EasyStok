using EasyStock.Application.UseCases.CriarPedido;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Pagamentos;
using EasyStock.Domain.Sales;
using EasyStock.Infra.Postgre.Repositories.Pagamentos;
using FluentAssertions;

namespace EasyStock.Infra.Postgre.IntegrationTests.Repositories;

/// <summary>#3964: a consulta da rotina da madrugada separa o pedido do site que não finalizou do que não pode ser cancelado.</summary>
[Collection("PostgreSqlTestCollection")]
public class PedidosNaoFinalizadosPostgresTests(PostgreSqlDatabaseFixture fixture)
{
    private static readonly DateTime Criada = new(2026, 12, 21, 13, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Corte = new(2026, 12, 22, 3, 0, 0, DateTimeKind.Utc);

    private async Task<Guid> SemearAsync(Guid empresaId, Action<CobrancaPedido>? ajusta = null, Guid? conversaId = null,
        DateTime? expiraEm = null, string status = StatusPedidoMapper.AguardandoPagamento, string origem = "web")
    {
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(empresaId);
        var pedido = Pedido.Criar(empresaId, origem: origem);
        pedido.Status = status;
        db.Pedidos.Add(pedido);
        var cobranca = CobrancaPedido.CriarOnline(empresaId, pedido.Id, 50m, $"pref-{Guid.NewGuid():N}", "https://mp.test/pref",
            expiraEm ?? Criada.AddMinutes(30), 1, Criada, conversaId);
        ajusta?.Invoke(cobranca);
        db.CobrancasPedido.Add(cobranca);
        await db.SaveChangesAsync();
        return pedido.Id;
    }

    [SkippableFact]
    public async Task Lista_so_o_pedido_do_site_sem_pagamento_vencido_antes_do_corte()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var empresaId = Guid.NewGuid();
        await using (var db = fixture.CreateDbContext())
        {
            db.Empresas.Add(new Empresa { Id = empresaId, Nome = "Empresa Noite", Documento = empresaId.ToString("N")[..14], CriadoEm = Criada, AlteradoEm = Criada });
            await db.SaveChangesAsync();
        }
        var entra = await SemearAsync(empresaId);
        var paga = await SemearAsync(empresaId, c => c.MarcarPaga("pg-1", 50m, "pix", Criada.AddMinutes(5)));
        var daConversa = await SemearAsync(empresaId, conversaId: Guid.NewGuid(), origem: OrigemPedido.StorefrontGuest);
        var daEquipe = await SemearAsync(empresaId, conversaId: Guid.NewGuid(), origem: OrigemPedido.WhatsApp);
        var daEquipeNoChatDoSite = await SemearAsync(empresaId, conversaId: Guid.NewGuid(), origem: OrigemPedido.Storefront);
        var aguardaCredencial = await SemearAsync(empresaId, c => c.AguardarCredencial(Criada.AddMinutes(31)));
        var deHoje = await SemearAsync(empresaId, expiraEm: Corte.AddHours(2));
        var comManualPendente = await SemearAsync(empresaId, conversaId: Guid.NewGuid(), origem: OrigemPedido.StorefrontGuest);
        var reemitidoValido = await SemearAsync(empresaId, conversaId: Guid.NewGuid(), origem: OrigemPedido.StorefrontGuest);
        var jaCancelado = await SemearAsync(empresaId, status: StatusPedidoMapper.Cancelado);
        var pagoNoBalcao = await SemearAsync(empresaId);
        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(empresaId);
            db.Set<PedidoEvento>().Add(new PedidoEvento { Id = Guid.NewGuid(), PedidoId = daEquipeNoChatDoSite, Tipo = PedidoEvento.TipoCriado, OcorridoEm = Criada });
            db.CobrancasPedido.Add(CobrancaPedido.CriarNaEntrega(empresaId, comManualPendente, 50m, Criada.AddHours(1), Guid.NewGuid()));
            db.CobrancasPedido.Add(CobrancaPedido.CriarOnline(empresaId, reemitidoValido, 50m, $"pref-{Guid.NewGuid():N}", "https://mp.test/pref",
                Corte.AddHours(2), 2, Criada, Guid.NewGuid()));
            db.Set<PedidoPagamento>().Add(new PedidoPagamento { Id = Guid.NewGuid(), PedidoId = pagoNoBalcao, Metodo = "dinheiro", Valor = 10m, PagoEm = Criada });
            await db.SaveChangesAsync();
        }

        await using var leitura = fixture.CreateDbContext();
        var lista = await new CobrancaPedidoRepository(leitura).ListarPedidosNaoFinalizadosAsync(Corte, 500);

        var ids = lista.Where(p => p.EmpresaId == empresaId).Select(p => p.PedidoId).ToList();
        ids.Should().BeEquivalentTo([entra, daConversa]);
        ids.Should().NotContain([paga, daEquipe, daEquipeNoChatDoSite, comManualPendente, reemitidoValido, aguardaCredencial, deHoje, jaCancelado, pagoNoBalcao]);
    }
}
