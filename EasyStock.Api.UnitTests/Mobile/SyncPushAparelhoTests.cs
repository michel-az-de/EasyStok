using System.Text.Json;
using EasyStock.Api.Mobile.Controllers;
using EasyStock.Api.Mobile.DTOs;
using EasyStock.Api.Mobile.Security;
using EasyStock.Api.Mobile.Services;
using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Mobile;
using EasyStock.Infra.Postgre.Data;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace EasyStock.Api.UnitTests.Mobile;

// #3762 (pwa-mobile-5 e pwa-mobile-10): push sem aparelho e reenvio de conflito já gravado.
public sealed class SyncPushAparelhoTests : IDisposable
{
    private sealed class DispatcherSemEfeito : SyncMutationDispatcher
    {
        public bool Aplicou { get; private set; }
        public DispatcherSemEfeito() : base(null!, null!, null!, null!, null!, null!, null!, NullLogger<SyncMutationDispatcher>.Instance) { }
        public override Task ApplyMutationAsync(MutationDto m, string deviceId, string? operatorName, Guid? empresaId, Guid? lojaId)
        {
            Aplicou = true;
            return Task.CompletedTask;
        }
    }

    private readonly EasyStockDbContext _db;
    private readonly DispatcherSemEfeito _dispatcher = new();

    public SyncPushAparelhoTests()
    {
        var usuario = Substitute.For<ICurrentUserAccessor>();
        usuario.IsAuthenticated.Returns(true);
        _db = new EasyStockDbContext(
            new DbContextOptionsBuilder<EasyStockDbContext>().UseInMemoryDatabase($"sync-aparelho-{Guid.NewGuid()}").Options, usuario);
    }

    public void Dispose() => _db.Dispose();

    private SyncController Controller(MobileDevice? aparelho)
    {
        var http = new DefaultHttpContext();
        if (aparelho is not null) http.Items[MobileAuth.HttpContextItemDevice] = aparelho;
        return new SyncController(
            _db, _dispatcher, null!, null!, null!,
            Substitute.For<IProdutoRepository>(),
            new ConfigurationBuilder().Build(),
            TimeProvider.System,
            new NumeroCurtoDosLotesMobile(_db, Substitute.For<ILoteNumeroCurtoRepository>(), NullLogger<NumeroCurtoDosLotesMobile>.Instance),
            NullLogger<SyncController>.Instance, null!)
        { ControllerContext = new ControllerContext { HttpContext = http } };
    }

    private static MutationDto Mut(string id)
        => new(id, "dev", "product.upsert", JsonDocument.Parse("{}").RootElement.Clone(), 1);

    [Fact]
    public async Task PushSemAparelho_Devolve401ENaoGrava()
    {
        var resultado = await Controller(null).Push(new SyncPushRequest("dev", [Mut("m1")]));

        resultado.Result.Should().BeOfType<UnauthorizedResult>();
        _dispatcher.Aplicou.Should().BeFalse("sem aparelho não há empresa para gravar");
        _db.MobileProcessedMutations.Should().BeEmpty();
    }

    [Fact]
    public async Task ReenvioDeConflitoJaGravado_VoltaComoConflitoComOMotivoOriginal()
    {
        var empresa = Guid.NewGuid();
        _db.MobileProcessedMutations.Add(new MobileProcessedMutation
        {
            MutationId = "m1", DeviceId = "dev", EmpresaId = empresa, CriadoEm = DateTime.UtcNow,
            Outcome = "rejected:conflict", ResponseMeta = "conflict: produto mudou no servidor",
        });
        await _db.SaveChangesAsync();
        var aparelho = new MobileDevice { Id = "dev", ApiKeyHash = "h", EmpresaId = empresa, LojaId = Guid.NewGuid() };

        var resultado = await Controller(aparelho).Push(new SyncPushRequest("dev", [Mut("m1")]));

        var resposta = resultado.Result.Should().BeOfType<OkObjectResult>().Which.Value.Should().BeOfType<SyncPushResponse>().Subject;
        resposta.Rejected.Should().ContainSingle().Which.Reason.Should().StartWith("conflict:");
        _dispatcher.Aplicou.Should().BeFalse();
    }
}
