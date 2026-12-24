using System.Data.Common;
using EasyStock.Api.Mobile.Services;
using EasyStock.Application.Ports.Output;
using EasyStock.Application.Services.Pedidos;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Enums;
using EasyStock.Domain.Sales;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Infra.Postgre.Repositories;
using EasyStock.Infra.Postgre.Repositories.Atendimento;
using EasyStock.Infra.Postgre.Repositories.Pagamentos;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using NSubstitute;

namespace EasyStock.Infra.Postgre.IntegrationTests.Operacao;

/// <summary>#3802: o sync do app calcula o a receber da página inteira com o adaptador real do lote, em consultas que não crescem com os pedidos.</summary>
[Collection("PostgreSqlTestCollection")]
public sealed class SyncSaldoLotePostgresTests(PostgreSqlDatabaseFixture fixture)
{
    // SuperAdmin ignora o filtro global: prova os WHERE EmpresaId do lote. Sem ele, prova o caminho do usuário da empresa.
    [SkippableTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Sync_com_1_e_20_pedidos_faz_as_mesmas_consultas_e_desconta_a_baixa_da_conta(bool superAdmin)
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "PostgreSQL indisponível");
        var empresa = Guid.NewGuid();
        await using var seed = Contexto();
        seed.Empresas.Add(new Empresa { Id = empresa, Nome = "Empresa do sync", Documento = empresa.ToString("N")[..14], CriadoEm = DateTime.UtcNow, AlteradoEm = DateTime.UtcNow });
        var pedidos = Enumerable.Range(0, 20).Select(_ => NovoPedido(empresa)).ToList();
        seed.Pedidos.AddRange(pedidos);
        ContaDoPedidoComBaixa.Semear(seed, empresa, pedidos[0].Id, 40m);
        // #4032 (D): outra empresa com conta apontando para um pedido desta não pode abater o que ele deve.
        var outra = Guid.NewGuid();
        seed.Empresas.Add(new Empresa { Id = outra, Nome = "Outra empresa", Documento = outra.ToString("N")[..14], CriadoEm = DateTime.UtcNow, AlteradoEm = DateTime.UtcNow });
        ContaDoPedidoComBaixa.Semear(seed, outra, pedidos[1].Id, 25m);
        await seed.SaveChangesAsync();

        var contador = new ContadorConsultas();
        await using var db = Contexto(contador, superAdmin ? null : empresa);
        var saldos = new SaldoFinanceiroPedido(new PedidoRepository(db), new EstornoOnlineRepository(db), new CreditoClienteComandaRepository(db),
            new ContaReceberRepository(db), new SaldosFinanceirosPedidosEmLote(db));

        var um = await AReceberDoPedidoMobile.CalcularEmLoteAsync([pedidos[0]], saldos, CancellationToken.None);
        um[pedidos[0].Id].Should().Be(60m, "pedido sem pagamento com 40 baixados na conta deve 60");
        var consultasDeUm = contador.Total;
        consultasDeUm.Should().BeGreaterThan(0);

        contador.Total = 0;
        var vinte = await AReceberDoPedidoMobile.CalcularEmLoteAsync(pedidos, saldos, CancellationToken.None);
        vinte.Should().HaveCount(20);
        vinte[pedidos[0].Id].Should().Be(60m);
        vinte.Where(kv => kv.Key != pedidos[0].Id).Should().OnlyContain(kv => kv.Value == 100m);
        contador.Total.Should().Be(consultasDeUm, "o lote não faz uma leitura por pedido");
    }

    private EasyStockDbContext Contexto(ContadorConsultas? contador = null, Guid? tenant = null)
    {
        var options = new DbContextOptionsBuilder<EasyStockDbContext>().UseNpgsql(fixture.ConnectionString);
        if (contador is not null) options.AddInterceptors(contador);
        var user = Substitute.For<ICurrentUserAccessor>();
        user.IsAuthenticated.Returns(true);
        user.Nivel.Returns(tenant is null ? NivelAcesso.SuperAdmin : NivelAcesso.Admin);
        user.EmpresaId.Returns(tenant ?? Guid.Empty);
        return new(options.Options, user);
    }

    private static Pedido NovoPedido(Guid empresa)
    {
        var pedido = Pedido.Criar(empresa);
        pedido.Status = StatusPedidoMapper.Aguardando;
        pedido.Itens.Add(new PedidoItem { Id = Guid.NewGuid(), PedidoId = pedido.Id, Nome = "Lasanha", Quantidade = 1,
            PrecoUnitario = 100m, Subtotal = 100m, LinhaSnapshot = "prepararEmCasa", CriadoEm = DateTime.UtcNow });
        pedido.RecalcularTotal();
        return pedido;
    }

    private sealed class ContadorConsultas : DbCommandInterceptor
    {
        public int Total { get; set; }
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Total++;
            return ValueTask.FromResult(result);
        }
    }
}
