using System.Reflection;
using System.Text.Json;
using EasyStock.Api.Mobile.Controllers;
using EasyStock.Application.Ports.Output;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Mobile;
using EasyStock.Infra.Postgre.Data;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace EasyStock.Api.UnitTests.Mobile;

/// <summary>
/// Diagnóstico do aparelho: o trace anônimo não revela se o aparelho existe nem deixa o texto forjar linha de log.
/// </summary>
public sealed class DevicePairingSegurancaTests : IDisposable
{
    private readonly EasyStockDbContext _db;
    private readonly Guid _empresaId = Guid.NewGuid();
    private readonly Guid _lojaId = Guid.NewGuid();

    public DevicePairingSegurancaTests()
    {
        var anonimo = Substitute.For<ICurrentUserAccessor>();
        anonimo.IsAuthenticated.Returns(false);
        _db = new EasyStockDbContext(
            new DbContextOptionsBuilder<EasyStockDbContext>()
                .UseInMemoryDatabase($"pairing-seguranca-{Guid.NewGuid()}")
                .Options,
            anonimo);
        _db.Set<Empresa>().Add(new Empresa { Id = _empresaId, Nome = "Casa da Baba Ltda" });
        _db.Set<Loja>().Add(new Loja { Id = _lojaId, EmpresaId = _empresaId, Nome = "Centro", Ativa = true });
        _db.SaveChanges();
    }

    public void Dispose() => _db.Dispose();

    private async Task AparelhoAtivoAsync(DateTime pareadoEm)
    {
        _db.Set<MobileDevice>().Add(new MobileDevice
        {
            Id = "dev-tablet", ApiKeyHash = "chave-atual", EmpresaId = _empresaId, LojaId = _lojaId,
            Label = "Tablet balcão", PairedAt = pareadoEm, CreatedAt = pareadoEm, UpdatedAt = pareadoEm,
        });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
    }

    [Fact]
    public async Task DiagTrace_nao_revela_se_o_aparelho_existe()
    {
        await AparelhoAtivoAsync(DateTime.UtcNow.AddHours(-1));
        var controller = new MobileDiagTraceController(NullLogger<MobileDiagTraceController>.Instance);
        var trace = JsonDocument.Parse("[]").RootElement;

        var result = await controller.UploadTrace(
            new MobileDiagTraceController.TraceUploadRequest("dev-tablet", null, null, null, "ua\r\nFAKE", trace, "nota\nFAKE"),
            CancellationToken.None);

        var corpo = JsonSerializer.Serialize(result.Should().BeOfType<OkObjectResult>().Which.Value);
        corpo.Should().NotContain("deviceKnown");
    }

    [Fact]
    public void DiagTrace_limita_o_tamanho_do_corpo()
    {
        var limite = typeof(MobileDiagTraceController).GetMethod(nameof(MobileDiagTraceController.UploadTrace))!
            .GetCustomAttribute<RequestSizeLimitAttribute>();

        limite.Should().NotBeNull();
    }

    [Theory]
    [InlineData("linha\r\nFORJADA", "linha  FORJADA")]
    [InlineData(null, "")]
    public void DiagTrace_tira_quebra_de_linha_do_que_vai_para_o_log(string? entrada, string esperado) =>
        MobileDiagTraceController.ParaLog(entrada, 200).Should().Be(esperado);
}
