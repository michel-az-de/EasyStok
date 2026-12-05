using EasyStock.Application.Services.Storefront;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Sales;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Infra.Postgre.Repositories.Storefront;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace EasyStock.Infra.Postgre.IntegrationTests.Storefront;

/// <summary>
/// #3545: o índice único parcial <c>ux_pedidos_empresa_desconto_primeiro_pedido</c> garante o desconto de primeiro pedido
/// uma vez por número e por empresa, no PostgreSQL real e com a RLS ligada (login sem BYPASSRLS, tenant por <c>SET</c>).
/// </summary>
[Collection("PostgreSqlTestCollection")]
public sealed class DescontoPrimeiroPedidoIntegrationTests(PostgreSqlDatabaseFixture fixture)
{
    private const string Chave = "hash-do-telefone";

    [SkippableFact]
    public async Task DoisPedidosDaMesmaEmpresaComAMesmaChave_OSegundoViolaOIndiceUnico()
    {
        var empresaId = await SemearEmpresaAsync();
        await GravarAsync(empresaId, Chave);

        await using var db = await AbrirComoAsync(empresaId);
        var agir = () => GravarAsync(db, empresaId, Chave);

        var erro = (await agir.Should().ThrowAsync<DbUpdateException>()).Which;
        db.EhViolacaoDeUnicidade(erro).Should().BeTrue();
        DescontoPrimeiroPedido.EhViolacaoDoIndice(erro).Should().BeTrue("o nome do índice vem na cadeia de mensagens");
    }

    [SkippableFact]
    public async Task PedidoCancelado_DevolveOBeneficio_EOSegundoPedidoGrava()
    {
        var empresaId = await SemearEmpresaAsync();
        var primeiroId = await GravarAsync(empresaId, Chave);

        (await ExisteAsync(empresaId, empresaId, Chave)).Should().BeTrue("o primeiro pedido vivo já usou o benefício");

        await using (var db = await AbrirComoAsync(empresaId))
        {
            var primeiro = await db.Pedidos.IgnoreQueryFilters().SingleAsync(p => p.Id == primeiroId);
            primeiro.Status = StatusPedidoMapper.Cancelado;
            await db.SaveChangesAsync();
        }

        (await ExisteAsync(empresaId, empresaId, Chave)).Should().BeFalse("o cancelamento devolve o benefício");
        var segundoId = await GravarAsync(empresaId, Chave);
        (await ExisteAsync(empresaId, empresaId, Chave)).Should().BeTrue();
        segundoId.Should().NotBe(primeiroId);
    }

    [SkippableFact]
    public async Task MesmaChaveEmOutraEmpresa_NaoColide_ERespeitaARls()
    {
        var empresaA = await SemearEmpresaAsync();
        var empresaB = await SemearEmpresaAsync();
        await GravarAsync(empresaA, Chave);

        var agir = () => GravarAsync(empresaB, Chave);

        await agir.Should().NotThrowAsync("o índice é por empresa");
        (await ExisteAsync(empresaA, empresaA, Chave)).Should().BeTrue();
        (await ExisteAsync(empresaB, empresaB, Chave)).Should().BeTrue();
        (await ExisteAsync(empresaA, empresaA, "outro-hash")).Should().BeFalse();

        // Com o tenant A ligado, a linha da empresa B não aparece: a RLS esconde.
        const string chaveSoDeB = "so-da-empresa-b";
        await GravarAsync(empresaB, chaveSoDeB);
        (await ExisteAsync(empresaB, empresaB, chaveSoDeB)).Should().BeTrue();
        (await ExisteAsync(empresaA, empresaB, chaveSoDeB)).Should().BeFalse("a RLS esconde a linha de outra empresa");
    }

    [SkippableFact]
    public async Task DoisInsertsParalelosComAMesmaChave_ExatamenteUmGrava()
    {
        var empresaId = await SemearEmpresaAsync();

        var resultados = await Task.WhenAll(Enumerable.Range(0, 2).Select(async _ =>
        {
            try
            {
                await GravarAsync(empresaId, Chave);
                return (Sucesso: true, Erro: (Exception?)null);
            }
            catch (Exception ex)
            {
                return (Sucesso: false, Erro: ex);
            }
        }));

        resultados.Count(r => r.Sucesso).Should().Be(1);
        DescontoPrimeiroPedido.EhViolacaoDoIndice(resultados.Single(r => !r.Sucesso).Erro).Should().BeTrue();
        (await ContarComAChaveAsync(empresaId)).Should().Be(1);
    }

    private async Task<Guid> SemearEmpresaAsync()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        await using var setup = fixture.CreateDbContext();
        await setup.Database.MigrateAsync();
        var empresa = Empresa.Criar($"Empresa {Guid.NewGuid():N}", null);
        setup.Empresas.Add(empresa);
        await setup.SaveChangesAsync();
        return empresa.Id;
    }

    /// <summary>Contexto do login sujeito à RLS, com a conexão aberta e o tenant ligado.</summary>
    private async Task<EasyStockDbContext> AbrirComoAsync(Guid empresaId)
    {
        var db = fixture.CreateRlsClientDbContext();
        await db.Database.OpenConnectionAsync();
#pragma warning disable EF1002 // SET não aceita bind param; o valor é um Guid gerado pelo teste.
        await db.Database.ExecuteSqlRawAsync($"SET app.empresa_id = '{empresaId}'; SET app.bypass_rls = 'false';");
#pragma warning restore EF1002
        return db;
    }

    private async Task<Guid> GravarAsync(Guid empresaId, string chave)
    {
        await using var db = await AbrirComoAsync(empresaId);
        return await GravarAsync(db, empresaId, chave);
    }

    private static async Task<Guid> GravarAsync(EasyStockDbContext db, Guid empresaId, string chave)
    {
        var pedido = Pedido.Criar(empresaId, origem: "storefront");
        pedido.Status = StatusPedidoMapper.Rascunho;
        pedido.AplicarDescontoPrimeiroPedido(100m, 10m, chave);
        db.Pedidos.Add(pedido);
        try
        {
            await db.SaveChangesAsync();
        }
        catch
        {
            db.ChangeTracker.Clear();
            throw;
        }
        return pedido.Id;
    }

    private async Task<bool> ExisteAsync(Guid tenantLigado, Guid empresaConsultada, string chave)
    {
        await using var db = await AbrirComoAsync(tenantLigado);
        return await new PedidoStorefrontRepository(db).ExisteDescontoPrimeiroPedidoAsync(empresaConsultada, chave);
    }

    private async Task<int> ContarComAChaveAsync(Guid empresaId)
    {
        await using var db = await AbrirComoAsync(empresaId);
        return await db.Pedidos.IgnoreQueryFilters().CountAsync(p => p.DescontoPrimeiroPedidoChave == Chave);
    }
}
