using EasyStock.Api.Mobile.Controllers;
using EasyStock.Api.Services.Operacao;
using EasyStock.Application.Common;
using EasyStock.Application.Ports.Output;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Mobile;
using EasyStock.Domain.Enums;
using EasyStock.Domain.ValueObjects;
using EasyStock.Infra.Postgre.Data;
using FluentAssertions;
using FluentAssertions.Execution;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace EasyStock.Api.UnitTests.Mobile;

/// <summary>
/// #3809: as vendas de hoje do painel de Operação seguem a regra única do faturamento; o saldo do caixa do aparelho não muda.
/// </summary>
public sealed class PainelOperacaoVendasRegraUnicaTests : IDisposable
{
    private readonly Guid _empresaId = Guid.NewGuid();
    private readonly ICurrentUserAccessor _currentUser = Substitute.For<ICurrentUserAccessor>();
    private readonly EasyStockDbContext _db;

    public PainelOperacaoVendasRegraUnicaTests()
    {
        _currentUser.IsAuthenticated.Returns(true);
        _currentUser.EmpresaId.Returns(_empresaId);
        // SuperAdmin desliga o filtro global do EF: só o filtro explícito por empresa segura a outra empresa fora.
        _currentUser.Nivel.Returns(NivelAcesso.SuperAdmin);
        _db = new EasyStockDbContext(
            new DbContextOptionsBuilder<EasyStockDbContext>()
                .UseInMemoryDatabase($"painel-regra-unica-{Guid.NewGuid()}").Options,
            _currentUser);
    }

    public void Dispose() => _db.Dispose();

    [Fact]
    public async Task Vendas_de_hoje_contam_pedido_entregue_e_venda_avulsa_sem_mudar_o_saldo_do_caixa()
    {
        var (ini, _) = HorarioBrasil.JanelaDiaUtc();
        var pedido = Domain.Entities.Pedido.Criar(_empresaId);
        (pedido.Status, pedido.Total, pedido.EntreguEm) = ("entregue", Dinheiro.FromDecimal(57m), ini.AddMinutes(1));
        _db.Add(pedido);
        _db.Add(new Venda
        {
            Id = Guid.NewGuid(), EmpresaId = _empresaId, Natureza = NaturezaMovimentacaoEstoque.Venda,
            DataVenda = ini.AddMinutes(2), ValorTotal = Dinheiro.FromDecimal(30m), CriadoEm = ini
        });
        _db.Add(new Order
        {
            Id = Guid.NewGuid().ToString(), EmpresaId = _empresaId, ClientSnapshotName = "Cliente Ficticio", Status = "entregue", Total = 40m, UpdatedAt = DateTime.UtcNow
        });
        _db.Add(new CashEntry
        {
            Id = Guid.NewGuid().ToString(), EmpresaId = _empresaId, Type = "income", Amount = 5m, Description = "teste",
            CreatedAt = DateTime.UtcNow
        });
        // ini é 00h00 de Brasília: 23h30 de ontem fica fora, 00h10 de hoje entra.
        foreach (var (empresa, total, em) in new[]
        {
            (_empresaId, 900m, ini.AddMinutes(-30)),
            (_empresaId, 8m, ini.AddMinutes(10)),
            (Guid.NewGuid(), 100m, ini.AddMinutes(1))
        })
        {
            var p = Domain.Entities.Pedido.Criar(empresa);
            (p.Status, p.Total, p.EntreguEm) = ("entregue", Dinheiro.FromDecimal(total), em);
            _db.Add(p);
        }
        _db.Add(new Venda
        {
            Id = Guid.NewGuid(), EmpresaId = Guid.NewGuid(), Natureza = NaturezaMovimentacaoEstoque.Venda,
            DataVenda = ini.AddMinutes(2), ValorTotal = Dinheiro.FromDecimal(200m), CriadoEm = ini
        });
        await _db.SaveChangesAsync();
        var controller = new OperationController(_db, new OperacaoEventBroker(NullLogger<OperacaoEventBroker>.Instance),
            _currentUser, Substitute.For<IConfiguration>(), NullLogger<OperationController>.Instance);

        var painel = (OperationDashboard)((OkObjectResult)(await controller.GetDashboard(_empresaId, null, default)).Result!).Value!;

        using var escopo = new AssertionScope();
        painel.VendasHojeValor.Should().Be(95m);
        painel.VendasHojeCount.Should().Be(3);
        painel.CaixaSaldoHoje.Should().Be(45m);
    }
}
