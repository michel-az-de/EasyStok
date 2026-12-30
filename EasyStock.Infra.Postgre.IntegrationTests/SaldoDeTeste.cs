using EasyStock.Application.Services.Pedidos;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Infra.Postgre.Repositories;
using EasyStock.Infra.Postgre.Repositories.Atendimento;
using EasyStock.Infra.Postgre.Repositories.Pagamentos;

namespace EasyStock.Infra.Postgre.IntegrationTests;

/// <summary>#4142: o <see cref="SaldoFinanceiroPedido"/> real sobre os repositórios do banco do teste.</summary>
internal static class SaldoDeTeste
{
    public static SaldoFinanceiroPedido Real(EasyStockDbContext db) =>
        new(new PedidoRepository(db), new EstornoOnlineRepository(db), new CreditoClienteComandaRepository(db), new ContaReceberRepository(db));
}
