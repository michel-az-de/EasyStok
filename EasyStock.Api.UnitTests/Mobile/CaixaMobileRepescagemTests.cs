using EasyStock.Api.Mobile.Services;
using EasyStock.Api.Mobile.Services.Linkers;
using EasyStock.Application.Ports.Output;
using EasyStock.Domain.Entities.Mobile;
using EasyStock.Infra.Postgre.Data;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace EasyStock.Api.UnitTests.Mobile;

/// <summary>#3760 (mobile-sync-3): o envio do aparelho refaz o vínculo do lançamento de caixa que ficou pendente.</summary>
public sealed class CaixaMobileRepescagemTests : IDisposable
{
    private readonly EasyStockDbContext _db;
    private readonly SyncAutoLinker _autoLinker;
    private readonly Guid _empresaId = Guid.NewGuid();

    public CaixaMobileRepescagemTests()
    {
        var currentUser = Substitute.For<ICurrentUserAccessor>();
        currentUser.IsAuthenticated.Returns(true);
        currentUser.EmpresaId.Returns(_empresaId);
        _db = new EasyStockDbContext(
            new DbContextOptionsBuilder<EasyStockDbContext>().UseInMemoryDatabase($"caixa-repesca-{Guid.NewGuid()}").Options,
            currentUser);
        _autoLinker = new SyncAutoLinker(_db, new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build(),
            NullLogger<SyncAutoLinker>.Instance, new CashEntryLinker(_db, NullLogger<CashEntryLinker>.Instance),
            null!, null!, null!, null!);
    }

    public void Dispose() => _db.Dispose();

    private CashEntry Lancamento(string id, DateTime atualizadoEm, bool apagado = false) => new()
    {
        Id = id,
        Type = "expense",
        Amount = 10m,
        Description = "Gelo",
        EmpresaId = _empresaId,
        LastDeviceId = "dev-1",
        ServerUpdatedAt = atualizadoEm,
        DeletedAt = apagado ? atualizadoEm : null
    };

    private Task EnviarSemLancamentoAsync() =>
        _autoLinker.RunAsync([], [], [], [], [], _empresaId, null, "dev-1");

    private string? Vinculo(string id) => _db.Set<CashEntry>().IgnoreQueryFilters()
        .Single(c => c.Id == id).ErpMovimentoCaixaId?.ToString();

    [Fact]
    public async Task EnvioSemOLancamento_RepescaOLancamentoPendenteDoMesmoAparelho()
    {
        _db.Add(Lancamento("ce-1", DateTime.UtcNow));
        await _db.SaveChangesAsync();

        await EnviarSemLancamentoAsync();

        Vinculo("ce-1").Should().NotBeNull("o próximo envio do aparelho refaz o lançamento pendente");
    }

    [Fact]
    public async Task LancamentoApagadoNoPwa_NaoOcupaVagaDaRepescagem()
    {
        var agora = DateTime.UtcNow;
        _db.Add(Lancamento("ce-pendente", agora.AddDays(-10)));
        for (var i = 0; i < 50; i++) _db.Add(Lancamento($"ce-apagado-{i}", agora.AddMinutes(-i), apagado: true));
        await _db.SaveChangesAsync();

        await EnviarSemLancamentoAsync();

        Vinculo("ce-pendente").Should().NotBeNull("os 50 apagados mais recentes não podem esgotar as vagas da repescagem");
    }
}
