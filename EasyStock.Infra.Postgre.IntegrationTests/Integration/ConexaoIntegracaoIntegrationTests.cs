using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Integration.Conexao;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.UseCases.Common;
using EasyStock.Application.UseCases.Integracoes;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Integration;
using EasyStock.Domain.Sales;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Infra.Postgre.Data.Configurations;
using EasyStock.Infra.Postgre.Repositories;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using NSubstitute;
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

    private static async Task GravarAsync(EasyStockDbContext db, Guid empresa, string merchant, bool verificada = true)
    {
        var conexao = ConexaoIntegracao.Criar(empresa, "ifood", merchant, Agora);
        if (verificada) conexao.RegistrarTeste(true, Agora);
        await new ConexaoIntegracaoRepository(db).AdicionarAsync(conexao);
        await db.SaveChangesAsync();
    }

    private static string NovoMerchant() => Guid.NewGuid().ToString("D");

    private static EasyStockDbContext ContextoSemBanco() =>
        new(new DbContextOptionsBuilder<EasyStockDbContext>().UseNpgsql("Host=localhost;Database=nunca_conecta").Options);

    [Fact]
    public void Classificador_so_aceita_conflito_de_concorrencia_mesmo_aninhado()
    {
        using var db = ContextoSemBanco();

        db.EhConflitoDeConcorrencia(new DbUpdateConcurrencyException("xmin")).Should().BeTrue();
        db.EhConflitoDeConcorrencia(new InvalidOperationException("envolve", new DbUpdateConcurrencyException("xmin"))).Should().BeTrue();
        db.EhConflitoDeConcorrencia(new DbUpdateException("fk ou not null")).Should().BeFalse();
        db.EhConflitoDeConcorrencia(new InvalidOperationException("outro", new DbUpdateException("fk"))).Should().BeFalse();
    }

    [SkippableFact]
    public async Task Merchant_de_outra_empresa_viola_o_indice_unico_global_com_o_nome_da_constraint()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var merchant = NovoMerchant();
        await using (var db = await ContextoAsync(fixture, a)) await GravarAsync(db, a, merchant);

        await using var dbB = await ContextoAsync(fixture, b);
        var act = () => GravarAsync(dbB, b, merchant);

        var erro = (await act.Should().ThrowAsync<DbUpdateException>()).Which;
        var pg = erro.InnerException.Should().BeOfType<PostgresException>().Which;
        pg.SqlState.Should().Be(PostgresErrorCodes.UniqueViolation);
        pg.ConstraintName.Should().Be("ix_conexao_integracao_provedor_identificador_ativa");
        dbB.EhViolacaoDeUnicidade(erro).Should().BeTrue();
        // B-4: so a constraint do merchant conta; qualquer outra violacao de unicidade sobe.
        dbB.EhViolacaoDeUnicidade(erro, ConexaoIntegracaoConfiguration.IndiceIdentificadorAtivo).Should().BeTrue();
        dbB.EhViolacaoDeUnicidade(erro, "ix_outro_indice").Should().BeFalse();
    }

    [SkippableFact]
    public async Task Duas_abas_no_primeiro_conectar_da_empresa_violam_o_indice_da_empresa_e_nao_o_do_merchant()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var empresa = Guid.NewGuid();
        await using var abaA = await ContextoAsync(fixture, empresa);
        await using var abaB = await ContextoAsync(fixture, empresa);
        await GravarAsync(abaA, empresa, NovoMerchant());

        var act = () => GravarAsync(abaB, empresa, NovoMerchant());

        var erro = (await act.Should().ThrowAsync<DbUpdateException>()).Which;
        abaB.EhViolacaoDeUnicidade(erro, ConexaoIntegracao.IndiceEmpresaProvedor).Should().BeTrue();
        abaB.EhViolacaoDeUnicidade(erro, ConexaoIntegracao.IndiceIdentificadorAtivo).Should().BeFalse();
    }

    [SkippableFact]
    public async Task Merchant_so_conectado_sem_verificacao_nao_prende_o_identificador()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var merchant = NovoMerchant();
        await using (var db = await ContextoAsync(fixture, a)) await GravarAsync(db, a, merchant, verificada: false);

        await using var dbB = await ContextoAsync(fixture, b);
        await GravarAsync(dbB, b, merchant);

        (await dbB.ConexoesIntegracao.CountAsync(c => c.EmpresaId == b)).Should().Be(1);
    }

    [SkippableFact]
    public async Task Dono_verificado_com_saude_falhando_continua_preso_no_indice()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var merchant = NovoMerchant();
        await using (var db = await ContextoAsync(fixture, a))
        {
            await GravarAsync(db, a, merchant);
            var conexao = await new ConexaoIntegracaoRepository(db).ObterAsync(a, "ifood");
            conexao!.RegistrarTeste(false, Agora);
            await db.SaveChangesAsync();
        }

        await using var dbB = await ContextoAsync(fixture, b);
        var act = () => GravarAsync(dbB, b, merchant);

        var erro = (await act.Should().ThrowAsync<DbUpdateException>()).Which;
        dbB.EhViolacaoDeUnicidade(erro).Should().BeTrue();
    }

    [Fact]
    public void Filtro_do_indice_vem_do_enum_e_nao_de_um_numero_escrito_a_mao()
    {
        using var db = ContextoSemBanco();

        var indice = db.Model.FindEntityType(typeof(ConexaoIntegracao))!.GetIndexes()
            .Single(i => i.GetDatabaseName() == ConexaoIntegracaoConfiguration.IndiceIdentificadorAtivo);

        indice.GetFilter().Should().Be($"modo <> {(int)ModoConexaoIntegracao.Desconectado} AND verificada_em IS NOT NULL");
    }

    [SkippableFact]
    public async Task Modo_ou_saude_fora_da_faixa_e_barrado_pelo_banco()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var empresa = Guid.NewGuid();
        await using var db = await ContextoAsync(fixture, empresa);
        await GravarAsync(db, empresa, NovoMerchant());

        var act = () => db.Database.ExecuteSqlInterpolatedAsync($"UPDATE conexao_integracao SET modo = 9 WHERE empresa_id = {empresa}");

        (await act.Should().ThrowAsync<PostgresException>()).Which.ConstraintName.Should().Be("ck_conexao_integracao_modo");
    }

    [SkippableFact]
    public async Task Excluir_a_empresa_leva_a_conexao_junto()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var empresa = Guid.NewGuid();
        await using (var db = await ContextoAsync(fixture, empresa)) await GravarAsync(db, empresa, NovoMerchant());

        await using var admin = fixture.CreateDbContext();
        await admin.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM empresas WHERE \"Id\" = {empresa}");

        (await admin.ConexoesIntegracao.IgnoreQueryFilters().CountAsync(c => c.EmpresaId == empresa)).Should().Be(0);
    }

    [SkippableFact]
    public async Task Desconectar_libera_o_identificador_para_outra_empresa()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var merchant = NovoMerchant();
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
        // #3860: só conta o pedido que o canal mandou, o que tem id externo em pedido_canal.
        dbA.PedidosCanal.Add(PedidoCanal.Criar(a, pedido.Id, "ifood", "ped-" + Guid.NewGuid().ToString("N"), Agora));
        await dbA.SaveChangesAsync();

        (await new ConexaoIntegracaoRepository(dbA).ExistePedidoAbertoDoCanalAsync(a, "ifood")).Should().BeTrue();
        (await new ConexaoIntegracaoRepository(dbB).ExistePedidoAbertoDoCanalAsync(b, "ifood")).Should().BeFalse();

        pedido.Status = StatusPedidoMapper.Entregue;
        await dbA.SaveChangesAsync();
        (await new ConexaoIntegracaoRepository(dbA).ExistePedidoAbertoDoCanalAsync(a, "ifood")).Should().BeFalse();
    }

    [SkippableFact]
    public async Task Pedido_aberto_do_canal_conta_pelo_pedido_canal_mesmo_com_Pedido_Canal_nulo()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var a = Guid.NewGuid();
        await using var db = await ContextoAsync(fixture, a);
        var pedido = Pedido.Criar(a);
        pedido.Canal = null;
        pedido.Status = StatusPedidoMapper.Preparando;
        db.Pedidos.Add(pedido);
        db.PedidosCanal.Add(PedidoCanal.Criar(a, pedido.Id, "ifood", "ped-" + Guid.NewGuid().ToString("N"), Agora));
        await db.SaveChangesAsync();

        (await new ConexaoIntegracaoRepository(db).ExistePedidoAbertoDoCanalAsync(a, "ifood")).Should().BeTrue();
    }

    [SkippableFact]
    public async Task Desconectar_trava_a_linha_e_a_importacao_concorrente_de_pedido_aparece_na_checagem()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var a = Guid.NewGuid();
        await using (var semente = await ContextoAsync(fixture, a)) await GravarAsync(semente, a, NovoMerchant());
        await using var dbImporta = await ContextoAsync(fixture, a);
        await using var dbDesconecta = await ContextoAsync(fixture, a);
        var repoImporta = new ConexaoIntegracaoRepository(dbImporta);
        var repoDesconecta = new ConexaoIntegracaoRepository(dbDesconecta);
        var travou = new TaskCompletionSource();
        var libera = new TaskCompletionSource();

        // A importacao toma a trava, e so depois grava o pedido do canal e confirma.
        var importacao = dbImporta.ExecuteInTransactionSemRetryAsync(async ct =>
        {
            await repoImporta.TravarAsync((await repoImporta.ObterAsync(a, "ifood", ct))!, ct);
            travou.SetResult();
            await libera.Task;
            var pedido = Pedido.Criar(a);
            pedido.Status = StatusPedidoMapper.Preparando;
            dbImporta.Pedidos.Add(pedido);
            dbImporta.PedidosCanal.Add(PedidoCanal.Criar(a, pedido.Id, "ifood", "ped-" + Guid.NewGuid().ToString("N"), Agora));
            await dbImporta.SaveChangesAsync(ct);
            return 0;
        });
        await travou.Task;

        var desconecta = dbDesconecta.ExecuteInTransactionSemRetryAsync(async ct =>
        {
            await repoDesconecta.TravarAsync((await repoDesconecta.ObterAsync(a, "ifood", ct))!, ct);
            return await repoDesconecta.ExistePedidoAbertoDoCanalAsync(a, "ifood", ct);
        });

        await Task.Delay(500);
        desconecta.IsCompleted.Should().BeFalse("a trava de linha segura o Desconectar enquanto a importacao nao confirma");
        libera.SetResult();
        await importacao;
        (await desconecta).Should().BeTrue("a checagem so roda depois do commit da importacao e enxerga o pedido");
    }

    [SkippableFact]
    public async Task Recusa_de_merchant_alheio_e_logada_em_Information_sem_o_valor_da_chave()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var merchant = NovoMerchant();
        await using (var db = await ContextoAsync(fixture, a)) await GravarAsync(db, a, merchant);
        await using (var preparo = await ContextoAsync(fixture, b)) { }

        var logs = new CapturaDeLog();
        await using var dbB = new EasyStockDbContext(new DbContextOptionsBuilder<EasyStockDbContext>().UseNpgsql(fixture.ConnectionString).Options, logs);
        dbB.SetMobileTenantContext(b);
        var conexao = ConexaoIntegracao.Criar(b, "ifood", merchant, Agora);
        conexao.RegistrarTeste(true, Agora);
        await new ConexaoIntegracaoRepository(dbB).AdicionarAsync(conexao);

        var act = () => dbB.CommitAsync();

        await act.Should().ThrowAsync<DbUpdateException>();
        logs.Linhas.Should().ContainSingle().Which.Nivel.Should().Be(Microsoft.Extensions.Logging.LogLevel.Information);
        logs.Linhas.Should().OnlyContain(l => !l.Texto.Contains(merchant));
    }

    private sealed class CapturaDeLog : Microsoft.Extensions.Logging.ILogger<EasyStockDbContext>
    {
        public List<(Microsoft.Extensions.Logging.LogLevel Nivel, string Texto)> Linhas { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;
        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state,
            Exception? exception, Func<TState, Exception?, string> formatter) =>
            Linhas.Add((logLevel, formatter(state, exception) + exception));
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
            await GravarAsync(db, e, Guid.NewGuid().ToString());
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

    // ---- Corrida de PUT e DELETE na mesma linha (#3876), em Postgres real ----

    private sealed class RelogioFixo : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(Agora);
    }

    /// <summary>Delega ao repositório real; na primeira leitura, depois que ela voltou, roda a operação rival inteira.</summary>
    private sealed class RepositorioComRival(IConexaoIntegracaoRepository real, Func<Task> rival) : IConexaoIntegracaoRepository
    {
        private bool _jaLeu;

        public async Task<ConexaoIntegracao?> ObterAsync(Guid empresaId, string provedor, CancellationToken ct = default)
        {
            var lida = await real.ObterAsync(empresaId, provedor, ct);
            if (!_jaLeu)
            {
                _jaLeu = true;
                await rival();
            }
            return lida;
        }

        public Task TravarAsync(ConexaoIntegracao conexao, CancellationToken ct = default) => real.TravarAsync(conexao, ct);

        public Task AdicionarAsync(ConexaoIntegracao conexao, CancellationToken ct = default) => real.AdicionarAsync(conexao, ct);

        public Task<bool> ExistePedidoAbertoDoCanalAsync(Guid empresaId, string canal, CancellationToken ct = default) =>
            real.ExistePedidoAbertoDoCanalAsync(empresaId, canal, ct);
    }

    /// <summary>Um "pedido HTTP": DbContext próprio, repositórios reais, casos de uso reais. <paramref name="rival"/> só na primeira leitura.</summary>
    private sealed class Requisicao(EasyStockDbContext db, Guid usuarioId, Func<Task>? rival = null) : IAsyncDisposable
    {
        private IConexaoIntegracaoRepository Conexoes => rival is null
            ? new ConexaoIntegracaoRepository(db)
            : new RepositorioComRival(new ConexaoIntegracaoRepository(db), rival);

        private ICurrentUserAccessor Usuario
        {
            get
            {
                var u = Substitute.For<ICurrentUserAccessor>();
                u.UsuarioId.Returns(usuarioId);
                return u;
            }
        }

        // Sem como conferir (cliente desligado): grava sem teste, como em produção sem credencial.
        private static ILojasDoMarketplace LojasDesligadas()
        {
            var lojas = Substitute.For<ILojasDoMarketplace>();
            lojas.ListarAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<LojaDoMarketplace>?>(null));
            return lojas;
        }

        public async Task<ModoConexaoIntegracao> ConectarAsync(Guid empresa, string merchant) =>
            Modo(await new ConectarConexaoIntegracaoUseCase(Conexoes, LojasDesligadas(), new AuditLogRepository(db), Usuario, db, new RelogioFixo())
                .ExecuteAsync(new ConectarConexaoIntegracaoCommand(empresa, "ifood", merchant)));

        public async Task<ModoConexaoIntegracao> DesconectarAsync(Guid empresa) =>
            Modo(await new DesconectarConexaoIntegracaoUseCase(Conexoes, new AuditLogRepository(db), Usuario, db, new RelogioFixo())
                .ExecuteAsync(new DesconectarConexaoIntegracaoCommand(empresa, "ifood")));

        private static ModoConexaoIntegracao Modo(ConexaoIntegracaoDto dto) => Enum.Parse<ModoConexaoIntegracao>(dto.Modo, ignoreCase: true);

        public ValueTask DisposeAsync() => db.DisposeAsync();
    }

    private sealed record Cena(Guid Empresa, Guid Usuario, string X, string Y);

    private async Task<Cena> CenaConectadaAsync()
    {
        var cena = new Cena(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid().ToString("D"), Guid.NewGuid().ToString("D"));
        await using (var db = await ContextoAsync(fixture, cena.Empresa))
        {
            var usuario = Usuario.Criar("Ana", $"ana-{Guid.NewGuid():N}@exemplo.test", "hash");
            usuario.Id = cena.Usuario;
            db.Usuarios.Add(usuario);
            await db.SaveChangesAsync();
        }
        await using var inicial = new Requisicao(await ContextoAsync(fixture, cena.Empresa), cena.Usuario);
        (await inicial.ConectarAsync(cena.Empresa, cena.X)).Should().Be(ModoConexaoIntegracao.Producao);
        return cena;
    }

    /// <summary>Contexto de uma requisição: bypass ou, sob RLS, o login sem bypass com o tenant da sessão.</summary>
    private async Task<EasyStockDbContext> ContextoDaRequisicaoAsync(Guid empresa, bool sobRls)
    {
        if (!sobRls) return await ContextoAsync(fixture, empresa);
        var db = fixture.CreateRlsClientDbContext();
        db.SetMobileTenantContext(empresa);
        await db.Database.OpenConnectionAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT set_config('app.empresa_id', {empresa.ToString()}, false)");
        return db;
    }

    private async Task<(ModoConexaoIntegracao Modo, string Identificador)> EstadoFinalAsync(Guid empresa)
    {
        await using var db = fixture.CreateDbContext();
        var c = await db.ConexoesIntegracao.IgnoreQueryFilters().SingleAsync(x => x.EmpresaId == empresa);
        return (c.Modo, c.IdentificadorExterno);
    }

    private async Task<List<(string Acao, string Detalhes)>> AuditoriasAsync(Guid empresa)
    {
        await using var db = fixture.CreateDbContext();
        var linhas = await db.AuditLogs.IgnoreQueryFilters().Where(a => a.EmpresaId == empresa)
            .OrderBy(a => a.DataHora).Select(a => new { a.Acao, a.Detalhes }).ToListAsync();
        return linhas.Select(l => (l.Acao, l.Detalhes ?? "")).ToList();
    }

    private static (string, string) Conectada(string merchant) => ("integracao.conectada", $"provedor=ifood;identificador={merchant}");

    private static (string, string) ConectadaTrocando(string de, string para) =>
        ("integracao.conectada", $"provedor=ifood;identificador_anterior={de};identificador={para}");

    private static (string, string) Desconectada(string merchant) =>
        ("integracao.desconectada", $"provedor=ifood;identificador={merchant};modo=desconectado");

    private async Task DeleteLeEPutTrocaAntesDeGravarAsync(bool sobRls)
    {
        var c = await CenaConectadaAsync();
        await using var put = new Requisicao(await ContextoDaRequisicaoAsync(c.Empresa, sobRls), c.Usuario);
        await using var del = new Requisicao(await ContextoDaRequisicaoAsync(c.Empresa, sobRls), c.Usuario,
            rival: async () => (await put.ConectarAsync(c.Empresa, c.Y)).Should().Be(ModoConexaoIntegracao.Producao));

        var act = () => del.DesconectarAsync(c.Empresa);

        (await act.Should().ThrowAsync<UseCaseValidationException>()).Which.Code.Should().Be("CONEXAO_ALTERADA");
        (await EstadoFinalAsync(c.Empresa)).Should().Be((ModoConexaoIntegracao.Producao, c.Y));
        (await AuditoriasAsync(c.Empresa)).Should().Equal(Conectada(c.X), ConectadaTrocando(c.X, c.Y));
    }

    [SkippableFact]
    public async Task S1_delete_le_put_troca_e_grava_delete_grava_responde_alterada_e_a_auditoria_confere()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        await DeleteLeEPutTrocaAntesDeGravarAsync(sobRls: false);
    }

    [SkippableFact]
    public async Task S1_sob_login_sem_bypass_o_update_com_xmin_passa_pela_policy()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        await DeleteLeEPutTrocaAntesDeGravarAsync(sobRls: true);
    }

    [SkippableFact]
    public async Task S2_put_le_delete_grava_put_grava_responde_alterada_e_a_auditoria_confere()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var c = await CenaConectadaAsync();
        await using var del = new Requisicao(await ContextoAsync(fixture, c.Empresa), c.Usuario);
        await using var put = new Requisicao(await ContextoAsync(fixture, c.Empresa), c.Usuario,
            rival: async () => (await del.DesconectarAsync(c.Empresa)).Should().Be(ModoConexaoIntegracao.Desconectado));

        var act = () => put.ConectarAsync(c.Empresa, c.Y);

        (await act.Should().ThrowAsync<UseCaseValidationException>()).Which.Code.Should().Be("CONEXAO_ALTERADA");
        (await EstadoFinalAsync(c.Empresa)).Should().Be((ModoConexaoIntegracao.Desconectado, c.X));
        (await AuditoriasAsync(c.Empresa)).Should().Equal(Conectada(c.X), Desconectada(c.X));
    }

    [SkippableFact]
    public async Task S3_delete_duplo_responde_sucesso_nos_dois_e_audita_uma_vez()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var c = await CenaConectadaAsync();
        await using var segundo = new Requisicao(await ContextoAsync(fixture, c.Empresa), c.Usuario);
        ModoConexaoIntegracao? doRival = null;
        await using var primeiro = new Requisicao(await ContextoAsync(fixture, c.Empresa), c.Usuario,
            rival: async () => doRival = await segundo.DesconectarAsync(c.Empresa));

        var doPrimeiro = await primeiro.DesconectarAsync(c.Empresa);

        doRival.Should().Be(ModoConexaoIntegracao.Desconectado);
        doPrimeiro.Should().Be(ModoConexaoIntegracao.Desconectado);
        (await EstadoFinalAsync(c.Empresa)).Should().Be((ModoConexaoIntegracao.Desconectado, c.X));
        (await AuditoriasAsync(c.Empresa)).Should().Equal(Conectada(c.X), Desconectada(c.X));
    }

    [SkippableFact]
    public async Task S4_put_duplo_do_mesmo_merchant_com_a_loja_desconectada_responde_sucesso_e_audita_uma_vez()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var c = await CenaConectadaAsync();
        await using (var desliga = new Requisicao(await ContextoAsync(fixture, c.Empresa), c.Usuario))
            (await desliga.DesconectarAsync(c.Empresa)).Should().Be(ModoConexaoIntegracao.Desconectado);
        await using var segundo = new Requisicao(await ContextoAsync(fixture, c.Empresa), c.Usuario);
        ModoConexaoIntegracao? doRival = null;
        await using var primeiro = new Requisicao(await ContextoAsync(fixture, c.Empresa), c.Usuario,
            rival: async () => doRival = await segundo.ConectarAsync(c.Empresa, c.X));

        var doPrimeiro = await primeiro.ConectarAsync(c.Empresa, c.X);

        doRival.Should().Be(ModoConexaoIntegracao.Producao);
        doPrimeiro.Should().Be(ModoConexaoIntegracao.Producao);
        (await EstadoFinalAsync(c.Empresa)).Should().Be((ModoConexaoIntegracao.Producao, c.X));
        (await AuditoriasAsync(c.Empresa)).Should().Equal(Conectada(c.X), Desconectada(c.X), Conectada(c.X));
    }
}
