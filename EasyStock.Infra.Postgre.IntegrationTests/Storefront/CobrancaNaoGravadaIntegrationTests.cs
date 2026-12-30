using EasyStock.Application.Ports.Output.Pagamentos;
using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Application.Services.Storefront;
using EasyStock.Application.UseCases.Pedidos.Cobranca;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Pagamentos;
using EasyStock.Domain.Entities.Storefront;
using EasyStock.Domain.Sales;
using EasyStock.Infra.Postgre.Repositories;
using EasyStock.Infra.Postgre.Repositories.Pagamentos;
using EasyStock.Infra.Postgre.Repositories.Storefront;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace EasyStock.Infra.Postgre.IntegrationTests.Storefront;

/// <summary>
/// #3478: o Mercado Pago responde e a gravação da cobrança falha no Postgres. O pedido não pode ficar vivo sem
/// cobrança, e a compensação não pode regravar a cobrança que não entrou.
/// </summary>
[Collection("PostgreSqlTestCollection")]
public sealed class CobrancaNaoGravadaIntegrationTests(PostgreSqlDatabaseFixture fixture)
{
    [SkippableFact]
    public async Task CobrancaQueNaoGrava_CancelaOPedido_LiberaAVaga_ENaoDeixaCobranca()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");

        var empresaId = Guid.NewGuid();
        Domain.Entities.Storefront.Storefront storefront;
        Guid pedidoId;
        await using (var setup = fixture.CreateDbContext())
        {
            await setup.Database.MigrateAsync();
            setup.SetMobileTenantContext(empresaId);
            var empresa = Empresa.Criar($"Empresa {empresaId:N}", null);
            empresa.Id = empresaId;
            setup.Empresas.Add(empresa);
            storefront = Domain.Entities.Storefront.Storefront.Criar(empresaId, $"sf-{Guid.NewGuid():N}", "Loja", 0m);
            setup.Storefronts.Add(storefront);
            var janela = JanelaEntrega.Criar(storefront.Id, 1, new TimeOnly(9, 0), new TimeOnly(12, 0), 1, "Única vaga");
            setup.JanelasEntrega.Add(janela);
            var pedido = Pedido.Criar(empresaId, origem: "storefront-guest");
            pedido.Status = StatusPedidoMapper.AguardandoPagamento;
            setup.Pedidos.Add(pedido);
            await setup.SaveChangesAsync();
            pedidoId = pedido.Id;
            await new VagaOcupadaRepository(setup).OcuparAsync(janela.Id, new DateOnly(2026, 6, 1), pedidoId);
        }

        var mp = Substitute.For<IMercadoPagoClient>();
        // Referência maior que a coluna: a gravação da cobrança falha no banco, como numa queda no meio do commit.
        mp.CriarPreferenceAsync(Arg.Any<CriarPreferenceCommand>(), Arg.Any<CancellationToken>())
            .Returns(new PreferenceCriadaResult(new string('p', CobrancaPedido.ReferenciaTamanhoMaximo + 1), "https://mp.test/x"));

        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(empresaId);
            var pedido = await db.Pedidos.SingleAsync(p => p.Id == pedidoId);
            var reservado = new PedidoReservado(pedido, storefront, [], new PedidoItem(), 40m);
            var cobrar = new GerarCobrancaPedidoUseCase(new PedidoRepository(db), Substitute.For<IStorefrontRepository>(),
                new CobrancaPedidoRepository(db), mp, DesfazerReservaIntegrationTests.Nucleo(db), db, TimeProvider.System,
                NullLogger<GerarCobrancaPedidoUseCase>.Instance, SaldoDeTeste.Real(db));

            var agir = () => cobrar.ExecuteAsync(reservado, null);

            await agir.Should().ThrowAsync<Exception>();
        }

        await using var leitura = fixture.CreateDbContext();
        leitura.SetMobileTenantContext(empresaId);
        (await leitura.Pedidos.AsNoTracking().SingleAsync(p => p.Id == pedidoId)).Status
            .Should().Be(StatusPedidoMapper.Cancelado);
        (await leitura.VagasOcupadas.IgnoreQueryFilters().AsNoTracking().SingleAsync(v => v.PedidoId == pedidoId))
            .LiberadoEm.Should().NotBeNull("a vaga volta para a janela");
        (await leitura.Set<CobrancaPedido>().IgnoreQueryFilters().AsNoTracking().CountAsync(c => c.PedidoId == pedidoId))
            .Should().Be(0);
    }
}
