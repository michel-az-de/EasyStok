using EasyStock.Api.Mobile.Services.Linkers;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Mobile;
using EasyStock.Infra.Postgre.Data;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace EasyStock.Infra.Postgre.IntegrationTests.Workflows;

/// <summary>
/// #3492: o vínculo só grava quando o pedido do ERP é da empresa do aparelho.
/// </summary>
public partial class PedidoDoPwaNoConsoleIntegrationTests
{
    private const string PedidoComOutroVinculo = "o-vinculo";

    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task VinculoComPedidoDeOutraEmpresa_NaoGravaNada(bool sobRls)
    {
        var (dona, provider) = await ComecarAsync();
        await using var _ = provider;
        await AparelhoManda(provider, dona, "aguardando");
        await OcuparVagaAsync(dona, await SemearJanelaAsync(dona), DiaDaEntrega);
        var pedidoId = await PedidoDoErp(dona);
        // Cadastrado depois do pedido: é o nome que o vínculo usaria para ligar o cliente.
        await using (var seed = fixture.CreateDbContext())
        {
            seed.SetMobileTenantContext(dona.EmpresaId);
            seed.Add(Cliente.Criar(dona.EmpresaId, "Ana"));
            await seed.SaveChangesAsync();
        }

        var outra = new Semente(Guid.NewGuid(), Guid.NewGuid(), []);
        await using (var seed = fixture.CreateDbContext())
        {
            seed.SetMobileTenantContext(outra.EmpresaId);
            var agora = DateTime.UtcNow;
            seed.Add(new Empresa { Id = outra.EmpresaId, Nome = "Outra", Documento = outra.EmpresaId.ToString("N")[..14], CriadoEm = agora, AlteradoEm = agora });
            seed.Add(new Categoria { Id = outra.CategoriaId, EmpresaId = outra.EmpresaId, Nome = "Massas", CriadoEm = agora, AlteradoEm = agora });
            await seed.SaveChangesAsync();
        }
        await SemearProdutoAsync(provider, outra, "Torta", estoque: 10m);
        await SemearEntregaNoAparelhoAsync(outra.EmpresaId, pedidoId, "Torta");
        var antes = await Retratar(pedidoId, dona.EmpresaId, outra.EmpresaId);

        // O superuser ignora a RLS; o login rls_test_client é o que passa pelas policies do banco.
        var avisos = new List<string>();
        await using var doVinculo = BuildProductionProvider(sobRls ? fixture.RlsClientConnectionString : null, avisos);
        await VincularSemDeixarPendencia(doVinculo, outra.EmpresaId);

        (await Retratar(pedidoId, dona.EmpresaId, outra.EmpresaId)).Should().BeEquivalentTo(antes);
        ATravaAtuou(avisos, pedidoId);
    }

    [SkippableFact]
    public async Task VinculoComPedidoQueNaoExiste_NaoGravaNada()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        var inexistente = Guid.NewGuid();
        await SemearEntregaNoAparelhoAsync(s.EmpresaId, inexistente, Lasanha);
        var antes = await Retratar(inexistente, s.EmpresaId);

        var avisos = new List<string>();
        await using var doVinculo = BuildProductionProvider(avisos: avisos);
        await VincularSemDeixarPendencia(doVinculo, s.EmpresaId);

        (await Retratar(inexistente, s.EmpresaId)).Should().BeEquivalentTo(antes);
        ATravaAtuou(avisos, inexistente);
    }

    private async Task SemearEntregaNoAparelhoAsync(Guid empresaId, Guid erpPedidoId, string prato)
    {
        var agora = DateTime.UtcNow;
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(empresaId);
        db.Add(new Order
        {
            Id = PedidoComOutroVinculo, EmpresaId = empresaId, ErpPedidoId = erpPedidoId, ClientSnapshotName = "Ana",
            Status = "entregue", Metodo = "dinheiro", Total = 30m, LastDeviceId = "dev-b", LastOperatorName = "Bia",
            CreatedAt = agora, UpdatedAt = agora,
            Items = [new OrderItem { OrderId = PedidoComOutroVinculo, ProductId = NoAparelho(prato), Name = prato, Qty = 1, UnitPrice = 30m }]
        });
        await db.SaveChangesAsync();
    }

    private static Task VincularSemDeixarPendencia(ServiceProvider provider, Guid empresaId) =>
        Escopo(provider, empresaId, async sp =>
        {
            await sp.GetRequiredService<OrderLinker>().ExecuteAsync([PedidoComOutroVinculo], empresaId);
            sp.GetRequiredService<EasyStockDbContext>().ChangeTracker.HasChanges().Should().BeFalse();
        });

    /// <summary>Sem o aviso, "nada mudou" também valeria para um vínculo que nem chegou à conferência.</summary>
    private static void ATravaAtuou(List<string> avisos, Guid pedidoId) =>
        avisos.Should().ContainSingle(a => a.Contains("não encontrado na empresa") && a.Contains(pedidoId.ToString()));

    private sealed class CapturaDeAvisos(List<string> avisos) : ILoggerProvider, ILogger
    {
        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel)) lock (avisos) avisos.Add(formatter(state, exception));
        }
        public void Dispose() { }
    }

    private sealed record RetratoDoVinculo(
        string? Status, Guid? ClienteId, Guid? VendaId, int Pagamentos, int VagasOcupadas,
        int Vendas, int MovimentosDeEstoque, Guid? VendaNoAparelho);

    /// <summary>O pedido do ERP, o que nasceu de venda e estoque nas empresas e o espelho do aparelho.</summary>
    private async Task<RetratoDoVinculo> Retratar(Guid pedidoId, params Guid[] empresas)
    {
        await using var db = fixture.CreateDbContext();
        var pedido = await db.Set<Pedido>().IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(p => p.Id == pedidoId);
        return new RetratoDoVinculo(
            pedido?.Status, pedido?.ClienteId, pedido?.VendaId,
            await db.Set<PedidoPagamento>().IgnoreQueryFilters().CountAsync(p => p.PedidoId == pedidoId),
            await db.VagasOcupadas.IgnoreQueryFilters().CountAsync(v => v.PedidoId == pedidoId && v.LiberadoEm == null),
            await db.Set<Venda>().IgnoreQueryFilters().CountAsync(v => empresas.Contains(v.EmpresaId)),
            await db.Set<MovimentacaoEstoque>().IgnoreQueryFilters().CountAsync(m => empresas.Contains(m.EmpresaId)),
            await db.Set<Order>().IgnoreQueryFilters().Where(o => o.Id == PedidoComOutroVinculo).Select(o => o.ErpVendaId).SingleOrDefaultAsync());
    }
}
