using EasyStock.Api.Controllers;
using EasyStock.Api.Http;
using EasyStock.Api.Services;
using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.UseCases.FeatureFlags;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Enums;
using EasyStock.Infra.Postgre.Data;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace EasyStock.Api.UnitTests.Controllers;

/// <summary>#3963: PATCH da feature sem "ativo" não pode virar desligar em silêncio (bool sem valor vira false).</summary>
public class AdminTenantsControllerPatchFeatureTests : IDisposable
{
    private readonly EasyStockDbContext _db;
    private readonly ITenantFeatureFlagRepository _flags = Substitute.For<ITenantFeatureFlagRepository>();
    private readonly AdminTenantsController _controller;
    private readonly Guid _empresaId;

    public AdminTenantsControllerPatchFeatureTests()
    {
        var sistema = Substitute.For<ICurrentUserAccessor>();
        sistema.IsAuthenticated.Returns(true);
        sistema.Nivel.Returns(NivelAcesso.SuperAdmin);
        _db = new EasyStockDbContext(
            new DbContextOptionsBuilder<EasyStockDbContext>().UseInMemoryDatabase($"admin-tenants-{Guid.NewGuid()}").Options, sistema);
        var empresa = Empresa.Criar("Loja teste", null);
        _db.Empresas.Add(empresa);
        _db.SaveChanges();
        _empresaId = empresa.Id;

        _flags.DefinirAsync(Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ci => new TenantFeatureFlagItem(ci.ArgAt<string>(1), ci.ArgAt<bool>(2), DateTime.UtcNow, ci.ArgAt<string>(3)));

        var usuarioAtual = Substitute.For<ICurrentUserAccessor>();
        usuarioAtual.UsuarioId.Returns(Guid.NewGuid());
        var auditoria = new AdminAuditService(_db, new HttpContextAccessor(), NullLogger<AdminAuditService>.Instance);
        _controller = new AdminTenantsController(_db, null!, usuarioAtual, auditoria, null!, null!,
            new DefinirFeatureDoTenantUseCase(_flags), null!, NullLogger<AdminTenantsController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
    }

    public void Dispose() => _db.Dispose();

    [Fact]
    public async Task CorpoSemAtivoRecebe400ENaoChamaOCasoDeUso()
    {
        // Empresa que não existe: o 400 sai antes da consulta ao banco, senão viria 404.
        var resultado = await _controller.PatchFeature(Guid.NewGuid(), "modulo.crm", new PatchTenantFeatureRequest(null), CancellationToken.None);

        var erro = resultado.Should().BeOfType<BadRequestObjectResult>().Subject.Value.Should().BeOfType<ApiErrorResponse>().Subject.Error;
        erro.Message.Should().Be("Informe \"ativo\": true ou false.");
        await _flags.DidNotReceiveWithAnyArgs().DefinirAsync(default, default!, default, default!, default);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AtivoInformadoRecebe200(bool ativo)
    {
        var resultado = await _controller.PatchFeature(_empresaId, "modulo.crm", new PatchTenantFeatureRequest(ativo), CancellationToken.None);

        resultado.Should().BeOfType<OkObjectResult>();
        await _flags.Received(1).DefinirAsync(_empresaId, "modulo.crm", ativo, Arg.Any<string>(), Arg.Any<CancellationToken>());
    }
}
