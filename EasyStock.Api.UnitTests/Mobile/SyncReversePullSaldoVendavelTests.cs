using EasyStock.Api.Mobile.DTOs;
using EasyStock.Api.Mobile.Services;
using EasyStock.Application.Ports.Output;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Enums;
using EasyStock.Domain.ValueObjects;
using EasyStock.Infra.Postgre.Data;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace EasyStock.Api.UnitTests.Mobile;

/// <summary>
/// mobile-sync-10 (#3760): o Stock que desce ao aparelho e o que a baixa de venda consegue consumir.
/// Lote bloqueado ou descartado a venda ignora, entao nao entra no saldo; vencido a venda do aparelho
/// baixa (permitirVencido), entao entra.
/// </summary>
public sealed class SyncReversePullSaldoVendavelTests : IDisposable
{
    private readonly EasyStockDbContext _db;
    private readonly SyncReversePullService _servico;
    private readonly Guid _empresaId = Guid.NewGuid();

    public SyncReversePullSaldoVendavelTests()
    {
        var currentUser = Substitute.For<ICurrentUserAccessor>();
        currentUser.IsAuthenticated.Returns(true);
        currentUser.EmpresaId.Returns(_empresaId);
        _db = new EasyStockDbContext(
            new DbContextOptionsBuilder<EasyStockDbContext>()
                .UseInMemoryDatabase($"reverse-pull-saldo-{Guid.NewGuid()}").Options,
            currentUser);
        _servico = new SyncReversePullService(
            _db, new ConfigurationBuilder().Build(), NullLogger<SyncReversePullService>.Instance,
            new NumeroCurtoDosLotesMobile(_db, Substitute.For<EasyStock.Application.Ports.Output.Persistence.ILoteNumeroCurtoRepository>(), NullLogger<NumeroCurtoDosLotesMobile>.Instance));
    }

    private ItemEstoque Lote(Produto produto, decimal qtd, StatusItemEstoque status, string codigo)
    {
        var lote = ItemEstoque.CriarParaEntrada(
            Guid.NewGuid(), _empresaId, produto, null, Quantidade.From(qtd), Dinheiro.Zero, null,
            DateTime.UtcNow, codigo, null, null, null, null, null, null, null, null, null, null, DateTime.UtcNow);
        lote.Status = status;
        return lote;
    }

    [Fact]
    public async Task ProdutoNovo_DesceSoComOSaldoQueAVendaConsegueBaixar()
    {
        var categoria = new Categoria { Id = Guid.NewGuid(), EmpresaId = _empresaId, Nome = "Molhos" };
        _db.Add(categoria);
        var produto = new Produto
        {
            Id = Guid.NewGuid(), EmpresaId = _empresaId, Nome = "Molho", Tipo = TipoProduto.Fisico,
            Status = StatusProduto.Ativo, CategoriaId = categoria.Id, CriadoEm = DateTime.UtcNow.AddDays(-10), AlteradoEm = DateTime.UtcNow
        };
        _db.AddRange(produto,
            Lote(produto, 2, StatusItemEstoque.Ok, "OK"),
            Lote(produto, 10, StatusItemEstoque.Descartado, "DESC"),
            Lote(produto, 5, StatusItemEstoque.Bloqueado, "BLOQ"),
            Lote(produto, 4, StatusItemEstoque.Vencido, "VENC"));
        await _db.SaveChangesAsync();

        var mutations = new List<MutationDto>();
        await _servico.AppendAsync(mutations, DateTime.UtcNow.AddDays(-1), _empresaId, null);

        mutations.Should().ContainSingle(m => m.Type == "product.upsert").Subject
            .Payload.GetProperty("stock").GetDecimal().Should().Be(6m,
                "2 vendaveis + 4 vencido (a venda do aparelho baixa vencido); bloqueado e descartado nao");
    }

    public void Dispose() => _db.Dispose();
}
