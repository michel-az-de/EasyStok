using EasyStock.Api.Mobile.DTOs;
using EasyStock.Api.Mobile.Services;
using EasyStock.Application.Ports.Output;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Sales;
using EasyStock.Infra.Postgre.Data;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace EasyStock.Api.UnitTests.Mobile;

/// <summary>
/// #3835: o PWA só tem as raias aguardando, preparando, pronto, entregue e cancelado. Rascunho e
/// aguardando_aprovacao_baba (pedido ainda nao aceito pela Baba) nao descem para o aparelho; aprovado_baba entra
/// na raia aguardando.
/// </summary>
public sealed class SyncReversePullStatusSemRaiaTests : IDisposable
{
    private readonly EasyStockDbContext _db;
    private readonly SyncReversePullService _servico;
    private readonly Guid _empresaId = Guid.NewGuid();

    public SyncReversePullStatusSemRaiaTests()
    {
        var currentUser = Substitute.For<ICurrentUserAccessor>();
        currentUser.IsAuthenticated.Returns(true);
        currentUser.EmpresaId.Returns(_empresaId);
        _db = new EasyStockDbContext(
            new DbContextOptionsBuilder<EasyStockDbContext>()
                .UseInMemoryDatabase($"reverse-pull-status-sem-raia-{Guid.NewGuid()}")
                .Options,
            currentUser);
        _servico = new SyncReversePullService(
            _db, new ConfigurationBuilder().Build(), NullLogger<SyncReversePullService>.Instance,
            new NumeroCurtoDosLotesMobile(_db, Substitute.For<EasyStock.Application.Ports.Output.Persistence.ILoteNumeroCurtoRepository>(), NullLogger<NumeroCurtoDosLotesMobile>.Instance));
    }

    public void Dispose() => _db.Dispose();

    private Pedido NovoPedido(string status)
    {
        var pedido = Pedido.Criar(_empresaId, cliente: null, lojaId: null, "console");
        pedido.Itens.Add(new PedidoItem
        {
            Id = Guid.NewGuid(), PedidoId = pedido.Id, ProdutoId = Guid.NewGuid(), Nome = "Nhoque", Quantidade = 1m,
            PrecoUnitario = 30m, Subtotal = 30m, CriadoEm = DateTime.UtcNow
        });
        pedido.RecalcularTotal();
        pedido.Status = status;
        pedido.CriadoEm = DateTime.UtcNow;
        pedido.AlteradoEm = DateTime.UtcNow;
        _db.Add(pedido);
        return pedido;
    }

    private async Task<List<MutationDto>> PullAsync(DateTime? desde = null)
    {
        await _db.SaveChangesAsync();
        var mutations = new List<MutationDto>();
        await _servico.AppendAsync(mutations, desde ?? DateTime.UnixEpoch, _empresaId, null);
        return mutations;
    }

    [Fact]
    public async Task Pull_RascunhoEAguardandoAprovacaoBaba_NaoDescem()
    {
        var rascunho = NovoPedido(StatusPedidoMapper.Rascunho);
        var aguardandoBaba = NovoPedido(StatusPedidoMapper.AguardandoAprovacaoBaba);
        var aguardandoCanal = NovoPedido(StatusPedidoMapper.AguardandoAceiteCanal);
        var emAberto = NovoPedido(StatusPedidoMapper.Aguardando);

        var mutations = await PullAsync();

        var ids = mutations.Where(m => m.Type == "order.upsert")
            .Select(m => m.Payload.GetProperty("id").GetString()).ToList();
        ids.Should().Contain(emAberto.Id.ToString());
        ids.Should().NotContain(rascunho.Id.ToString());
        ids.Should().NotContain(aguardandoBaba.Id.ToString());
        ids.Should().NotContain(aguardandoCanal.Id.ToString());
    }

    [Fact]
    public async Task Pull_AprovadoBaba_DesceNaRaiaAguardando()
    {
        var aprovado = NovoPedido(StatusPedidoMapper.AprovadoBaba);

        var mutations = await PullAsync();

        var mutation = mutations.Single(m => m.Type == "order.upsert"
            && m.Payload.GetProperty("id").GetString() == aprovado.Id.ToString());
        mutation.Payload.GetProperty("status").GetString().Should().Be(StatusPedidoMapper.Aguardando);
    }

    [Theory]
    [InlineData(StatusPedidoMapper.AguardandoAprovacaoBaba)]
    [InlineData(StatusPedidoMapper.Rascunho)]
    [InlineData(StatusPedidoMapper.AguardandoAceiteCanal)]
    public async Task Pull_PedidoQueJaDesceuEViraPreOperacional_SaiDaFilaComOrderDelete(string statusPreOperacional)
    {
        var pedido = NovoPedido(StatusPedidoMapper.AguardandoPagamento);
        var primeira = await PullAsync();
        primeira.Single(m => m.Type == "order.upsert").Payload.GetProperty("status").GetString()
            .Should().Be(StatusPedidoMapper.Aguardando);

        var ultimoPull = pedido.AlteradoEm.AddMinutes(1);
        pedido.Status = statusPreOperacional;
        pedido.AlteradoEm = ultimoPull.AddMinutes(1);

        var incremental = await PullAsync(ultimoPull);

        incremental.Should().NotContain(m => m.Type == "order.upsert");
        incremental.Single(m => m.Type == "order.delete").Payload.GetProperty("id").GetString()
            .Should().Be(pedido.Id.ToString());
    }

    [Fact]
    public async Task Pull_PedidoJaEcoadoPeloAparelhoQueViraPreOperacional_SaiDaFilaPeloIdDoAparelho()
    {
        var pedido = NovoPedido(StatusPedidoMapper.AguardandoPagamento);
        pedido.MobileOrderId = "mob_eco_1";
        var ultimoPull = pedido.AlteradoEm.AddMinutes(1);
        pedido.Status = StatusPedidoMapper.AguardandoAprovacaoBaba;
        pedido.AlteradoEm = ultimoPull.AddMinutes(1);

        var incremental = await PullAsync(ultimoPull);

        incremental.Should().NotContain(m => m.Type == "order.upsert");
        incremental.Where(m => m.Type == "order.delete").Select(m => m.Payload.GetProperty("id").GetString())
            .Should().BeEquivalentTo(new[] { pedido.Id.ToString(), "mob_eco_1" });
    }

    [Fact]
    public async Task Pull_PedidoJaEcoadoQueABabaAprovou_VoltaComoUpsertPeloIdDoAparelhoNaRaiaAguardando()
    {
        var pedido = NovoPedido(StatusPedidoMapper.AguardandoAprovacaoBaba);
        pedido.MobileOrderId = "mob_eco_1";
        var ultimoPull = pedido.AlteradoEm.AddMinutes(1);
        pedido.Status = StatusPedidoMapper.AprovadoBaba;
        pedido.AlteradoEm = ultimoPull.AddMinutes(1);

        var incremental = await PullAsync(ultimoPull);

        var upsert = incremental.Single(m => m.Type == "order.upsert");
        upsert.Payload.GetProperty("id").GetString().Should().Be("mob_eco_1");
        upsert.Payload.GetProperty("status").GetString().Should().Be(StatusPedidoMapper.Aguardando);
        incremental.Should().NotContain(m => m.Type == "order.delete");
    }

    [Fact]
    public async Task Pull_PedidoEcoadoAprovado_NaPrimeiraCargaOuForaDoCursor_NaoDescePeloReverso()
    {
        var pedido = NovoPedido(StatusPedidoMapper.AprovadoBaba);
        pedido.MobileOrderId = "mob_eco_2";

        (await PullAsync()).Should().NotContain(m => m.Type == "order.upsert");
        (await PullAsync(pedido.AlteradoEm.AddMinutes(1))).Should().NotContain(m => m.Type == "order.upsert");
    }
}
