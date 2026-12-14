using EasyStock.Api.Mobile.Controllers;
using EasyStock.Application.Ports.Output;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Mobile;
using EasyStock.Domain.Enums;
using EasyStock.Infra.Postgre.Data;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace EasyStock.Api.UnitTests.Mobile;

/// <summary>
/// #3762 (seguranca-sessao-6): pair-codes com o DeviceId de um aparelho que já existe estourava a PK (500) e,
/// com o de outra empresa, ainda mostrava por erro que o id existe lá.
/// </summary>
public sealed class DevicePairingCodigoComDeviceIdTests : IDisposable
{
    private readonly Guid _empresa = Guid.NewGuid();
    private readonly Guid _loja = Guid.NewGuid();
    private readonly EasyStockDbContext _db;
    private readonly DevicePairingController _controller;

    public DevicePairingCodigoComDeviceIdTests()
    {
        var usuario = Substitute.For<ICurrentUserAccessor>();
        usuario.IsAuthenticated.Returns(true);
        usuario.EmpresaId.Returns(_empresa);
        usuario.Nivel.Returns(NivelAcesso.Gerente);
        _db = new EasyStockDbContext(
            new DbContextOptionsBuilder<EasyStockDbContext>().UseInMemoryDatabase($"pair-devid-{Guid.NewGuid()}").Options, usuario);
        _db.Add(new Loja { Id = _loja, EmpresaId = _empresa, Nome = "Loja", Ativa = true });
        _db.SaveChanges();
        _controller = new DevicePairingController(_db, usuario, new ConfigurationBuilder().Build(),
            NullLogger<DevicePairingController>.Instance)
        { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() } };
    }

    public void Dispose() => _db.Dispose();

    private void Aparelho(string id, Guid empresa)
    {
        _db.Add(new MobileDevice { Id = id, ApiKeyHash = "h-" + id, EmpresaId = empresa, LojaId = _loja });
        _db.SaveChanges();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DeviceIdJaExistente_Devolve409ComAMesmaMensagemDeQualquerEmpresa(bool daMesmaEmpresa)
    {
        Aparelho("dev-existente", daMesmaEmpresa ? _empresa : Guid.NewGuid());

        var resposta = await _controller.CreatePairCode(new CreatePairCodeRequest(_empresa, _loja, "dev-existente", "Celular", null), default);

        var conflito = resposta.Result.Should().BeOfType<ConflictObjectResult>().Subject;
        conflito.Value!.ToString().Should().NotContain("empresa", "a mensagem não pode revelar onde o id existe");
        _db.Set<MobileDevice>().IgnoreQueryFilters().Should().ContainSingle("nada novo foi gravado");
    }

    [Fact]
    public async Task DeviceIdLivre_GeraOCodigo()
    {
        var resposta = await _controller.CreatePairCode(new CreatePairCodeRequest(_empresa, _loja, "dev-novo", "Celular", null), default);

        resposta.Result.Should().BeOfType<OkObjectResult>();
        _db.Set<MobileDevice>().IgnoreQueryFilters().Should().ContainSingle().Which.Id.Should().Be("dev-novo");
    }
}
