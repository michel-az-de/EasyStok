using EasyStock.Domain.Entities;
using EasyStock.Domain.Integration;
using EasyStock.Domain.Sales;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Infra.Postgre.Repositories;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace EasyStock.Infra.Postgre.IntegrationTests.Integration;

/// <summary>
/// F1.1 (#3857) em Postgres real: o índice único global barra o merchant que já é de outra empresa (o RLS esconde
/// a linha alheia, então só o índice enxerga), desligar libera o identificador, e a policy esconde a conexão alheia.
/// </summary>
public class ConexaoIntegracaoIntegrationTests(PostgreSqlDatabaseFixture fixture)
    : IClassFixture<PostgreSqlDatabaseFixture>
{
    private static readonly DateTime Agora = new(2026, 12, 16, 12, 0, 0, DateTimeKind.Utc);

    private static async Task<EasyStockDbContext> ContextoAsync(PostgreSqlDatabaseFixture f, Guid empresa)
    {
        var db = f.CreateDbContext();
        db.SetMobileTenantContext(empresa);
        if (!await db.Empresas.IgnoreQueryFilters().AnyAsync(e => e.Id == empresa))
        {
            var e = Empresa.Criar($"Empresa {empresa:N}", null);
            e.Id = empresa;
            db.Empresas.Add(e);
            await db.SaveChangesAsync();
        }
        return db;
    }

    private static async Task GravarAsync(EasyStockDbContext db, Guid empresa, string merchant)
    {
        await new ConexaoIntegracaoRepository(db).AdicionarAsync(ConexaoIntegracao.Criar(empresa, "ifood", merchant, Agora));
        await db.SaveChangesAsync();
    }

    [SkippableFact]
    public async Task Merchant_de_outra_empresa_viola_o_indice_unico_global_com_o_nome_da_constraint()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var merchant = "m-" + Guid.NewGuid().ToString("N");
        await using (var db = await ContextoAsync(fixture, a)) await GravarAsync(db, a, merchant);

        await using var dbB = await ContextoAsync(fixture, b);
        var act = () => GravarAsync(dbB, b, merchant);

        var erro = (await act.Should().ThrowAsync<DbUpdateException>()).Which;
        var pg = erro.InnerException.Should().BeOfType<PostgresException>().Which;
        pg.SqlState.Should().Be(PostgresErrorCodes.UniqueViolation);
        pg.ConstraintName.Should().Be("ix_conexao_integracao_provedor_identificador_ativa");
        dbB.EhViolacaoDeUnicidade(erro).Should().BeTrue();
    }

    [SkippableFact]
    public async Task Desconectar_libera_o_identificador_para_outra_empresa()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var merchant = "m-" + Guid.NewGuid().ToString("N");
        await using (var db = await ContextoAsync(fixture, a))
        {
            await GravarAsync(db, a, merchant);
            var conexao = await new ConexaoIntegracaoRepository(db).ObterAsync(a, "ifood");
            conexao!.Desconectar(false, Agora);
            await db.SaveChangesAsync();
        }

        await using var dbB = await ContextoAsync(fixture, b);
        await GravarAsync(dbB, b, merchant);

        (await dbB.ConexoesIntegracao.CountAsync(c => c.EmpresaId == b)).Should().Be(1);
    }

    [SkippableFact]
    public async Task Desconectar_com_pedido_aberto_do_canal_so_enxerga_os_da_propria_empresa()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        await using var dbA = await ContextoAsync(fixture, a);
        await using var dbB = await ContextoAsync(fixture, b);
        var pedido = Pedido.Criar(a);
        pedido.Canal = "ifood";
        pedido.Status = StatusPedidoMapper.Preparando;
        dbA.Pedidos.Add(pedido);
        await dbA.SaveChangesAsync();

        (await new ConexaoIntegracaoRepository(dbA).ExistePedidoAbertoDoCanalAsync(a, "ifood")).Should().BeTrue();
        (await new ConexaoIntegracaoRepository(dbB).ExistePedidoAbertoDoCanalAsync(b, "ifood")).Should().BeFalse();

        pedido.Status = StatusPedidoMapper.Entregue;
        await dbA.SaveChangesAsync();
        (await new ConexaoIntegracaoRepository(dbA).ExistePedidoAbertoDoCanalAsync(a, "ifood")).Should().BeFalse();
    }

    [SkippableFact]
    public async Task Policy_esconde_a_conexao_de_outra_empresa_sob_login_sem_bypass()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        foreach (var e in new[] { a, b })
        {
            await using var db = await ContextoAsync(fixture, e);
            await GravarAsync(db, e, "m-" + Guid.NewGuid().ToString("N"));
        }

        await using var cliente = fixture.CreateRlsClientDbContext();
        await cliente.Database.OpenConnectionAsync();
        await cliente.Database.ExecuteSqlInterpolatedAsync($"SELECT set_config('app.empresa_id', {a.ToString()}, false)");

        var deB = await cliente.Database
            .SqlQuery<int>($"SELECT COUNT(*)::int AS \"Value\" FROM conexao_integracao WHERE empresa_id = {b}").SingleAsync();
        var deA = await cliente.Database
            .SqlQuery<int>($"SELECT COUNT(*)::int AS \"Value\" FROM conexao_integracao WHERE empresa_id = {a}").SingleAsync();

        deB.Should().Be(0);
        deA.Should().Be(1);
    }
}
