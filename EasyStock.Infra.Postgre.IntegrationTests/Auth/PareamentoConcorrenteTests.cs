using System.Data.Common;
using EasyStock.Api.Mobile.Controllers;
using EasyStock.Application.Ports.Output;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Mobile;
using EasyStock.Infra.Postgre.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace EasyStock.Infra.Postgre.IntegrationTests.Auth;

/// <summary>
/// #3762 (seguranca-sessao-11): duas chamadas simultâneas a <c>POST pair</c> com o mesmo código liam o aparelho antes
/// de qualquer gravação, e as duas pareavam (chave morta para a primeira) ou a segunda estourava a PK (500).
/// O provedor em memória não reproduz a corrida: aqui as duas leem antes de qualquer uma gravar (barreira no SELECT).
/// </summary>
[Collection("PostgreSqlTestCollection")]
public sealed class PareamentoConcorrenteTests(PostgreSqlDatabaseFixture fixture)
{
    private const string Codigo = "731904";

    [SkippableFact]
    public async Task AparelhoPending_DuasChamadasComOMesmoCodigo_UmaPareiaEOutraRecebeARecusa()
    {
        await Semear("pending-3762");
        var respostas = await ParearEmParalelo("disp-3762-novo");

        Assert.Equal(1, respostas.Count(r => r is OkObjectResult));
        Assert.Equal(1, respostas.Count(r => r is UnauthorizedObjectResult));
        await using var verificar = fixture.CreateDbContext();
        var ids = await verificar.Set<MobileDevice>().IgnoreQueryFilters().Select(d => d.Id).ToListAsync();
        Assert.Equal(["disp-3762-novo"], ids);
    }

    [SkippableFact]
    public async Task AparelhoJaExistente_DuasChamadasComOMesmoCodigo_SoAChaveVencedoraValeNoBanco()
    {
        await Semear("disp-3762-fixo");
        var respostas = await ParearEmParalelo("disp-3762-fixo");

        var ok = Assert.Single(respostas.OfType<OkObjectResult>());
        Assert.Equal(1, respostas.Count(r => r is UnauthorizedObjectResult));
        var chave = ((PairResponse)ok.Value!).ApiKey;
        await using var verificar = fixture.CreateDbContext();
        var aparelho = await verificar.Set<MobileDevice>().IgnoreQueryFilters().SingleAsync();
        Assert.Equal(EasyStock.Application.UseCases.Common.TokenHashHelper.ComputeSha256Hash(chave), aparelho.ApiKeyHash);
        Assert.Null(aparelho.PairingCode);
    }

    private async Task Semear(string idDoRegistro)
    {
        Skip.IfNot(fixture.IsAvailable, fixture.UnavailableReason);
        await fixture.ResetDatabaseAsync();
        await using var db = fixture.CreateDbContext();
        var empresa = Empresa.Criar("Laboratório 3762", null);
        var loja = Loja.Criar(empresa.Id, "Loja única");
        db.AddRange(empresa, loja);
        db.Add(new MobileDevice
        {
            Id = idDoRegistro, EmpresaId = empresa.Id, LojaId = loja.Id, ApiKeyHash = new string('0', 64),
            PairingCode = Codigo, PairingExpiresAt = DateTime.UtcNow.AddMinutes(5), CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
    }

    private async Task<IActionResult[]> ParearEmParalelo(string deviceId)
    {
        using var ambasLeram = new CountdownEvent(2);
        async Task<IActionResult> Tentar()
        {
            await using var db = new EasyStockDbContext(new DbContextOptionsBuilder<EasyStockDbContext>()
                .UseNpgsql(fixture.ConnectionString).AddInterceptors(new BarreiraNaLeituraDoCodigo(ambasLeram)).Options);
            var controller = new DevicePairingController(db, Substitute.For<ICurrentUserAccessor>(), new ConfigurationBuilder().Build(),
                NullLogger<DevicePairingController>.Instance)
            { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() } };
            return (await controller.Pair(new(Codigo, deviceId, null), CancellationToken.None)).Result!;
        }
        return await Task.WhenAll(Tentar(), Tentar());
    }

    /// <summary>Segura a leitura do aparelho pelo código até as duas chamadas terem lido, para forçar a corrida.</summary>
    private sealed class BarreiraNaLeituraDoCodigo(CountdownEvent ambas) : DbCommandInterceptor
    {
        public override async ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData,
            DbDataReader result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("\"PairingCode\" = @") && !ambas.IsSet)
            {
                ambas.Signal();
                await Task.Run(() => ambas.Wait(TimeSpan.FromSeconds(10)), cancellationToken);
            }
            return result;
        }
    }
}
