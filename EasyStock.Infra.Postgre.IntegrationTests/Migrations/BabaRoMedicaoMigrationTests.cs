using System.Text.RegularExpressions;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Infra.Postgre.Migrations;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Testcontainers.PostgreSql;

namespace EasyStock.Infra.Postgre.IntegrationTests.Migrations;

/// <summary>
/// #3727: GRANT SELECT por coluna ao papel de leitura do MCP (<c>baba_ro</c>). O papel é global do cluster, então
/// cada teste sobe o próprio container Postgres, nunca o cluster compartilhado.
/// </summary>
public class BabaRoMedicaoMigrationTests
{
    private const string Anterior = "20261210225034_AddTelemetriaDoAparelho";
    private const string Atual = "20261211042735_ConcederLeituraBabaRoMedicao";

    private static readonly string[] Segredos =
    [
        "api_key_hash", "pairing_code", "pairing_expires_at", "last_seen_ip", "push_token",
        "sessao_nativa_id", "paired_by_user_id", "revoked_by_user_id", "default_operator_name",
    ];

    private const string CriarPapel = "CREATE ROLE baba_ro LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOINHERIT";

    private static async Task<PostgreSqlContainer> SubirAsync()
    {
        var postgres = new PostgreSqlBuilder("postgres:17-alpine").Build();
        await postgres.StartAsync();
        return postgres;
    }

    private static EasyStockDbContext Contexto(PostgreSqlContainer pg) =>
        new(new DbContextOptionsBuilder<EasyStockDbContext>().UseNpgsql(pg.GetConnectionString()).Options);

    private static async Task<NpgsqlConnection> AbrirAsync(PostgreSqlContainer pg)
    {
        var conn = new NpgsqlConnection(pg.GetConnectionString());
        await conn.OpenAsync();
        return conn;
    }

    private static async Task<object?> EscalarAsync(NpgsqlConnection conn, string sql) =>
        await new NpgsqlCommand(sql, conn).ExecuteScalarAsync();

    private static Task ExecutarAsync(NpgsqlConnection conn, string sql) =>
        new NpgsqlCommand(sql, conn).ExecuteNonQueryAsync();

    private static async Task<bool> ColunaAsync(NpgsqlConnection conn, string tabela, string coluna) =>
        (bool)(await EscalarAsync(conn,
            $"SELECT has_column_privilege('baba_ro', 'public.\"{tabela}\"', '{coluna}', 'SELECT')"))!;

    private static async Task<bool> TabelaAsync(NpgsqlConnection conn, string tabela, string privilegio = "SELECT") =>
        (bool)(await EscalarAsync(conn, $"SELECT has_table_privilege('baba_ro', 'public.\"{tabela}\"', '{privilegio}')"))!;

    private static async Task<bool> ColunaPrivilegioAsync(NpgsqlConnection conn, string tabela, string coluna, string privilegio) =>
        (bool)(await EscalarAsync(conn,
            $"SELECT has_column_privilege('baba_ro', 'public.\"{tabela}\"', '{coluna}', '{privilegio}')"))!;

    private static string RaizDoRepo()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "scripts", "mcp", "baba_ro.sql")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new DirectoryNotFoundException("scripts/mcp/baba_ro.sql não achado acima de " + AppContext.BaseDirectory);
    }

    private static readonly Regex Concessao = new(
        """GRANT SELECT \((?<cols>[^)]*)\) ON public\."(?<tab>[^"]+)" TO baba_ro;""", RegexOptions.Compiled);

    private static Dictionary<string, string[]> Concedidas(string sql) =>
        Concessao.Matches(sql).ToDictionary(
            m => m.Groups["tab"].Value,
            m => m.Groups["cols"].Value.Split(',').Select(c => c.Trim().Trim('"')).ToArray());

    [Fact]
    public async Task ComPapelAsColunasLiberadasLeemEOsSegredosEOResto_NaoEscrevemNemLeemTabela()
    {
        await using var pg = await SubirAsync();
        await using (var conn = await AbrirAsync(pg)) await ExecutarAsync(conn, CriarPapel);
        await using (var db = Contexto(pg)) await db.Database.MigrateAsync();

        await using var c = await AbrirAsync(pg);
        ConcederLeituraBabaRoMedicao.Colunas.Keys.Should().BeEquivalentTo("mobile_devices", "vaga_ocupada", "__EFMigrationsHistory");
        foreach (var (tabela, colunas) in ConcederLeituraBabaRoMedicao.Colunas)
        {
            colunas.Should().NotBeEmpty();
            foreach (var coluna in colunas)
                (await ColunaAsync(c, tabela, coluna)).Should().BeTrue($"{tabela}.{coluna} é liberada");
            foreach (var privilegio in new[] { "INSERT", "UPDATE", "DELETE", "TRUNCATE", "REFERENCES" })
            {
                (await TabelaAsync(c, tabela, privilegio)).Should().BeFalse($"{tabela} não concede {privilegio}");
                if (privilegio is "DELETE" or "TRUNCATE") continue; // privilégio só de tabela: has_column_privilege não o aceita
                foreach (var coluna in colunas)
                    (await ColunaPrivilegioAsync(c, tabela, coluna, privilegio)).Should().BeFalse($"{tabela}.{coluna} sem {privilegio}");
            }
        }
        ConcederLeituraBabaRoMedicao.Colunas["mobile_devices"].Should().HaveCount(23).And.NotContain(Segredos);
        foreach (var segredo in Segredos)
            (await ColunaAsync(c, "mobile_devices", segredo)).Should().BeFalse($"{segredo} segue negada");
        (await TabelaAsync(c, "mobile_devices")).Should().BeFalse("o GRANT é por coluna, não por tabela");
        ConcederLeituraBabaRoMedicao.Colunas["vaga_ocupada"].Should().NotContain("MotivoLiberacao");
        (await ColunaAsync(c, "vaga_ocupada", "MotivoLiberacao")).Should().BeFalse("texto livre pode ter nome e telefone de cliente");

        await ExecutarAsync(c, "SET ROLE baba_ro");
        var colunasLiberadas = string.Join(", ", ConcederLeituraBabaRoMedicao.Colunas["mobile_devices"].Select(x => $"\"{x}\""));
        await ExecutarAsync(c, $"SELECT {colunasLiberadas} FROM public.mobile_devices");
        await ExecutarAsync(c, "SELECT \"Id\", \"DataEntrega\", \"LiberadoEm\" FROM public.vaga_ocupada");
        await ExecutarAsync(c, "SELECT \"MigrationId\", \"ProductVersion\" FROM public.\"__EFMigrationsHistory\"");
        foreach (var proibida in new[] { "SELECT api_key_hash FROM public.mobile_devices", "SELECT * FROM public.mobile_devices", "SELECT \"MotivoLiberacao\" FROM public.vaga_ocupada" })
        {
            var ler = () => ExecutarAsync(c, proibida);
            (await ler.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be("42501", proibida);
        }
    }

    [Fact]
    public async Task SemPapelAMigracaoCompletaAplicaSemErro()
    {
        await using var pg = await SubirAsync();
        await using var db = Contexto(pg);

        var migrar = () => db.Database.MigrateAsync();

        await migrar.Should().NotThrowAsync();
        (await db.Database.GetAppliedMigrationsAsync()).Should().Contain(Atual);
        await using var c = await AbrirAsync(pg);
        (await EscalarAsync(c, "SELECT count(*) FROM pg_roles WHERE rolname = 'baba_ro'")).Should().Be(0L, "a migração não cria o papel");
    }

    [Fact]
    public async Task DownComPapelRevogaTudoEDownSemPapelNaoFalha()
    {
        await using var pg = await SubirAsync();
        await using (var conn = await AbrirAsync(pg)) await ExecutarAsync(conn, CriarPapel);
        await using var db = Contexto(pg);
        await db.Database.MigrateAsync();
        await using var c = await AbrirAsync(pg);
        (await ColunaAsync(c, "mobile_devices", "label")).Should().BeTrue("pré-condição: o Up concedeu");

        await db.GetService<IMigrator>().MigrateAsync(Anterior);

        foreach (var (tabela, colunas) in ConcederLeituraBabaRoMedicao.Colunas)
            foreach (var coluna in colunas)
                (await ColunaAsync(c, tabela, coluna)).Should().BeFalse($"{tabela}.{coluna} revogada pelo Down");

        await ExecutarAsync(c, "DROP OWNED BY baba_ro; DROP ROLE baba_ro");
        var semPapel = () => ExecutarAsync(c, ConcederLeituraBabaRoMedicao.DownSql);
        await semPapel.Should().NotThrowAsync();
    }

    [Fact]
    public async Task UpDuasVezesNaoFalhaEMantemOsGrants()
    {
        await using var pg = await SubirAsync();
        await using var c = await AbrirAsync(pg);
        await ExecutarAsync(c, CriarPapel);
        await using (var db = Contexto(pg)) await db.Database.MigrateAsync();

        var denovo = () => ExecutarAsync(c, ConcederLeituraBabaRoMedicao.UpSql);

        await denovo.Should().NotThrowAsync();
        (await ColunaAsync(c, "vaga_ocupada", "PedidoId")).Should().BeTrue();
        (await ColunaAsync(c, "mobile_devices", "api_key_hash")).Should().BeFalse();
    }

    [Fact]
    public async Task SemSerDonoDasTabelasSoAvisaENaoDerrubaAMigracao()
    {
        await using var pg = await SubirAsync();
        await using (var db = Contexto(pg)) await db.Database.MigrateAsync();
        await using var c = await AbrirAsync(pg);
        await ExecutarAsync(c, CriarPapel);
        await ExecutarAsync(c, "CREATE ROLE migrador_sem_dono NOSUPERUSER NOBYPASSRLS; GRANT USAGE ON SCHEMA public TO migrador_sem_dono");
        var avisos = new List<string>();
        c.Notice += (_, e) => avisos.Add(e.Notice.MessageText);
        await ExecutarAsync(c, "SET ROLE migrador_sem_dono");

        var aplicar = () => ExecutarAsync(c, ConcederLeituraBabaRoMedicao.UpSql);

        await aplicar.Should().NotThrowAsync();
        avisos.Should().Contain(a => a.Contains("baba_ro"), "o bloco vira WARNING em vez de erro");
        await ExecutarAsync(c, "RESET ROLE");
        (await ColunaAsync(c, "mobile_devices", "label")).Should().BeFalse("nada foi concedido sem privilégio de dono");
    }

    [Fact]
    public void ScriptDoPapelTemExatamenteAsMesmasConcessoesDaMigracao()
    {
        var script = File.ReadAllText(Path.Combine(RaizDoRepo(), "scripts", "mcp", "baba_ro.sql"));

        var noScript = Concedidas(script);
        var naMigracao = Concedidas(ConcederLeituraBabaRoMedicao.UpSql);

        naMigracao.Should().NotBeEmpty();
        noScript.Keys.Should().BeEquivalentTo(naMigracao.Keys);
        foreach (var (tabela, colunas) in naMigracao)
            noScript[tabela].Should().BeEquivalentTo(colunas, $"as colunas de {tabela} são as mesmas nos dois lugares");
        naMigracao.Should().BeEquivalentTo(ConcederLeituraBabaRoMedicao.Colunas);
        Concedidas(ConcederLeituraBabaRoMedicao.DownSql.Replace("REVOKE SELECT", "GRANT SELECT").Replace(" FROM baba_ro;", " TO baba_ro;"))
            .Should().BeEquivalentTo(naMigracao, "o Down revoga o mesmo conjunto");

        script.LastIndexOf("REVOKE ALL ON ALL TABLES", StringComparison.Ordinal).Should().BeGreaterThan(-1)
            .And.BeLessThan(script.IndexOf("GRANT SELECT (", StringComparison.Ordinal), "o GRANT por coluna vem depois do REVOKE ALL");
        var porTabela = new Regex("""GRANT SELECT ON\b[^;]*\b(mobile_devices|vaga_ocupada|__EFMigrationsHistory)\b""", RegexOptions.IgnoreCase);
        porTabela.IsMatch(script).Should().BeFalse("script sem GRANT por tabela nessas três");
        porTabela.IsMatch(ConcederLeituraBabaRoMedicao.UpSql).Should().BeFalse("migração sem GRANT por tabela nessas três");
        script.Should().NotMatchRegex("""'(mobile_devices|vaga_ocupada|__EFMigrationsHistory)'\s*[,\]]""", "nenhuma das três está na allowlist por tabela");
    }
}
