using EasyStock.Api.Mobile.DTOs;
using EasyStock.Api.Mobile.Services;
using EasyStock.Application.Ports.Output;
using EasyStock.Domain.Entities;
using EasyStock.Infra.Postgre.Data;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace EasyStock.Api.UnitTests.Mobile;

/// <summary>
/// #3760 (pwa-mobile-2): o PWA só tem as raias aguardando/preparando/pronto/entregue/cancelado; o status cru do
/// ERP (aguardando_pagamento, saiu_para_entrega) fazia o pedido sumir do quadro.
/// #3760 (mobile-sync-8): o fechamento (marcador, sinal 0 no caixa) descia como saída e divergia do console.
/// </summary>
public sealed class SyncReversePullStatusECaixaTests : IDisposable
{
    private readonly EasyStockDbContext _db;
    private readonly SyncReversePullService _servico;
    private readonly Guid _empresaId = Guid.NewGuid();

    public SyncReversePullStatusECaixaTests()
    {
        var currentUser = Substitute.For<ICurrentUserAccessor>();
        currentUser.IsAuthenticated.Returns(true);
        currentUser.EmpresaId.Returns(_empresaId);
        _db = new EasyStockDbContext(
            new DbContextOptionsBuilder<EasyStockDbContext>()
                .UseInMemoryDatabase($"reverse-pull-status-{Guid.NewGuid()}")
                .Options,
            currentUser);
        _servico = new SyncReversePullService(
            _db, new ConfigurationBuilder().Build(), NullLogger<SyncReversePullService>.Instance,
            new NumeroCurtoDosLotesMobile(_db, Substitute.For<EasyStock.Application.Ports.Output.Persistence.ILoteNumeroCurtoRepository>(), NullLogger<NumeroCurtoDosLotesMobile>.Instance));
    }

    [Theory]
    [InlineData("aguardando_pagamento", "aguardando")]
    [InlineData("saiu_para_entrega", "pronto")]
    [InlineData("preparando", "preparando")]
    [InlineData("entregue", "entregue")]
    public async Task PedidoDoConsole_DesceComStatusQueOPwaConhece(string statusErp, string statusPwa)
    {
        var pedido = Pedido.Criar(_empresaId, cliente: null, lojaId: null, "console");
        pedido.Status = statusErp;
        _db.Add(pedido);
        await _db.SaveChangesAsync();

        var mutations = new List<MutationDto>();
        await _servico.AppendAsync(mutations, DateTime.UtcNow.AddDays(-1), _empresaId, null);

        mutations.Should().ContainSingle(m => m.Type == "order.upsert").Subject
            .Payload.GetProperty("status").GetString().Should().Be(statusPwa);
    }

    [Theory]
    [InlineData("entrada", "income")]
    [InlineData("abertura", "income")]
    [InlineData("saida", "expense")]
    public async Task MovimentoDoConsole_DesceComOSinalDoCaixa(string tipo, string tipoNoAparelho)
    {
        _db.Add(MovimentoCaixa.Criar(_empresaId, tipo, 50m));
        await _db.SaveChangesAsync();

        var mutations = new List<MutationDto>();
        await _servico.AppendAsync(mutations, DateTime.UtcNow.AddDays(-1), _empresaId, null);

        mutations.Should().ContainSingle(m => m.Type == "cashEntry.upsert").Subject
            .Payload.GetProperty("type").GetString().Should().Be(tipoNoAparelho);
    }

    [Fact]
    public async Task Fechamento_NaoDesceComoSaida()
    {
        _db.Add(MovimentoCaixa.Criar(_empresaId, "fechamento", 300m));
        await _db.SaveChangesAsync();

        var mutations = new List<MutationDto>();
        await _servico.AppendAsync(mutations, DateTime.UtcNow.AddDays(-1), _empresaId, null);

        mutations.Should().NotContain(m => m.Type == "cashEntry.upsert",
            "o fechamento não move saldo (SinalNoCaixa = 0) e tem mutação própria");
    }

    public void Dispose() => _db.Dispose();
}
