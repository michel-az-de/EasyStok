using System.Security.Cryptography;
using System.Text;
using EasyStock.Api.Middleware;
using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Domain.Entities;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using EasyStock.TestHelpers;
using NSubstitute;

namespace EasyStock.Api.UnitTests.Middleware;

/// <summary>
/// issue 917 Fase B: cobre o modelo INSERT-first do <see cref="IdempotencyMiddleware"/> —
/// reserva/replay/409/422/CAS-takeover/reabertura — sem Postgres real (o SqlState 23505 do
/// unique_violation em si é coberto por integração, fora do CI; ver plano da issue).
/// </summary>
public class IdempotencyMiddlewareTests
{
    private const string Header = "Idempotency-Key";
    private const string DefaultPath = "/api/pedidos/abc/pagamentos";
    private const string DefaultKey = "key-1";
    private const string DefaultBody = "{\"valor\":10}";

    private static string Sha256Hex(string s) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(s)));

    private static (IdempotencyMiddleware mw, HttpContext ctx, IIdempotencyKeyRepository repo, int[] called) Setup(
        Guid? empresaId = null,
        Guid? usuarioId = null,
        string? idempotencyKey = DefaultKey,
        string path = DefaultPath,
        string body = DefaultBody,
        Func<HttpContext, Task>? nextBody = null,
        IdempotencyOptions? options = null)
    {
        var calledBox = new int[1];
        RequestDelegate next = async c =>
        {
            calledBox[0]++;
            if (nextBody is not null) await nextBody(c);
            else c.Response.StatusCode = StatusCodes.Status200OK;
        };

        var repo = Substitute.For<IIdempotencyKeyRepository>();
        var opts = options ?? new IdempotencyOptions().Add("/api/pedidos");
        var mw = new IdempotencyMiddleware(next, opts, NullLogger<IdempotencyMiddleware>.Instance);

        var services = new ServiceCollection();
        var user = Substitute.For<ICurrentUserAccessor>();
        user.EmpresaId.Returns(empresaId ?? Guid.NewGuid());
        if (usuarioId is not null) user.UsuarioId.Returns(usuarioId.Value);
        services.AddSingleton(user);
        services.AddSingleton(repo);
        var ctx = new DefaultHttpContext { RequestServices = services.BuildServiceProvider() };
        ctx.Request.Method = HttpMethods.Post;
        ctx.Request.Path = path;
        if (idempotencyKey is not null)
            ctx.Request.Headers[Header] = idempotencyKey;
        var bytes = Encoding.UTF8.GetBytes(body);
        ctx.Request.Body = new MemoryStream(bytes);
        ctx.Request.ContentLength = bytes.Length;
        ctx.Response.Body = new MemoryStream();

        return (mw, ctx, repo, calledBox);
    }

    [Fact]
    public async Task Metodo_nao_POST_passa_direto_sem_tocar_repo()
    {
        var (mw, ctx, repo, called) = Setup();
        ctx.Request.Method = HttpMethods.Get;

        await mw.InvokeAsync(ctx);

        called[0].Should().Be(1);
        await repo.DidNotReceiveWithAnyArgs().TryBeginAsync(
            Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<TimeSpan>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Rota_fora_da_whitelist_passa_reto_mesmo_com_header()
    {
        var (mw, ctx, repo, called) = Setup(path: "/api/produtos");

        await mw.InvokeAsync(ctx);

        called[0].Should().Be(1);
        await repo.DidNotReceiveWithAnyArgs().TryBeginAsync(
            Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<TimeSpan>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Sem_header_passa_direto_degrau_1_apenas_observa()
    {
        var (mw, ctx, repo, called) = Setup(idempotencyKey: null);

        await mw.InvokeAsync(ctx);

        called[0].Should().Be(1);
        await repo.DidNotReceiveWithAnyArgs().TryBeginAsync(
            Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<TimeSpan>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Header_vazio_retorna_400_sem_tocar_repo()
    {
        var (mw, ctx, repo, called) = Setup(idempotencyKey: "   ");

        await mw.InvokeAsync(ctx);

        ctx.Response.StatusCode.Should().Be(StatusCodes.Status400BadRequest);
        called[0].Should().Be(0);
        await repo.DidNotReceiveWithAnyArgs().TryBeginAsync(
            Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<TimeSpan>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Header_maior_que_120_chars_retorna_400()
    {
        var (mw, ctx, repo, called) = Setup(idempotencyKey: new string('a', 121));

        await mw.InvokeAsync(ctx);

        ctx.Response.StatusCode.Should().Be(StatusCodes.Status400BadRequest);
        called[0].Should().Be(0);
    }

    [Fact]
    public async Task EmpresaId_vazio_passa_direto_sem_tocar_repo()
    {
        var (mw, ctx, repo, called) = Setup(empresaId: Guid.Empty);

        await mw.InvokeAsync(ctx);

        called[0].Should().Be(1);
        await repo.DidNotReceiveWithAnyArgs().TryBeginAsync(
            Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<TimeSpan>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Reserva_bem_sucedida_roda_next_uma_vez_e_marca_concluido_com_resposta_cacheada()
    {
        var empresaId = Guid.NewGuid();
        var (mw, ctx, repo, called) = Setup(empresaId: empresaId, nextBody: async c =>
        {
            c.Response.StatusCode = StatusCodes.Status201Created;
            await c.Response.WriteAsync("{\"ok\":true}");
        });
        var entry = IdempotencyKey.CriarPendente(DefaultKey, empresaId, $"POST {DefaultPath}", null, TimeSpan.FromHours(24), DateTime.UtcNow);
        repo.TryBeginAsync(DefaultKey, empresaId, $"POST {DefaultPath}", Arg.Any<string?>(), Arg.Any<TimeSpan>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns((entry, true));

        await mw.InvokeAsync(ctx);

        called[0].Should().Be(1);
        ctx.Response.StatusCode.Should().Be(StatusCodes.Status201Created);
        await repo.Received(1).MarcarConcluidoAsync(entry.Id, StatusCodes.Status201Created, "{\"ok\":true}", Arg.Any<CancellationToken>());
        await repo.DidNotReceiveWithAnyArgs().MarcarFalhouAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    /// <summary>
    /// #2481: o cliente cai depois do commit (timeout do console). Gravar o desfecho com o token da requisição
    /// cancelada deixava a chave Pendente; passado o lease, o reenvio tomava a chave e criava o cadastro outra vez.
    /// </summary>
    [Fact]
    public async Task Cliente_desconecta_apos_o_commit_marca_concluido_mesmo_assim()
    {
        var empresaId = Guid.NewGuid();
        using var conexao = new CancellationTokenSource();
        var (mw, ctx, repo, _) = Setup(empresaId: empresaId, nextBody: async c =>
        {
            c.Response.StatusCode = StatusCodes.Status201Created;
            await c.Response.WriteAsync("{\"id\":1}");
            await conexao.CancelAsync();
        });
        ctx.RequestAborted = conexao.Token;
        var entry = IdempotencyKey.CriarPendente(DefaultKey, empresaId, $"POST {DefaultPath}", null, TimeSpan.FromHours(24), DateTime.UtcNow);
        repo.TryBeginAsync(DefaultKey, empresaId, $"POST {DefaultPath}", Arg.Any<string?>(), Arg.Any<TimeSpan>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns((entry, true));

        await mw.InvokeAsync(ctx);

        await repo.Received(1).MarcarConcluidoAsync(entry.Id, StatusCodes.Status201Created, "{\"id\":1}",
            Arg.Is<CancellationToken>(t => !t.IsCancellationRequested));
    }

    [Fact]
    public async Task Reserva_com_handler_4xx_marca_falhou_em_vez_de_concluido()
    {
        var empresaId = Guid.NewGuid();
        var (mw, ctx, repo, called) = Setup(empresaId: empresaId,
            nextBody: c => { c.Response.StatusCode = StatusCodes.Status400BadRequest; return Task.CompletedTask; });
        var entry = IdempotencyKey.CriarPendente(DefaultKey, empresaId, $"POST {DefaultPath}", null, TimeSpan.FromHours(24), DateTime.UtcNow);
        repo.TryBeginAsync(DefaultKey, empresaId, $"POST {DefaultPath}", Arg.Any<string?>(), Arg.Any<TimeSpan>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns((entry, true));

        await mw.InvokeAsync(ctx);

        called[0].Should().Be(1);
        await repo.Received(1).MarcarFalhouAsync(entry.Id, Arg.Any<CancellationToken>());
        await repo.DidNotReceiveWithAnyArgs().MarcarConcluidoAsync(Arg.Any<Guid>(), Arg.Any<int>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handler_lanca_excecao_marca_falhou_e_relanca()
    {
        var empresaId = Guid.NewGuid();
        var (mw, ctx, repo, called) = Setup(empresaId: empresaId,
            nextBody: _ => throw new InvalidOperationException("boom"));
        var entry = IdempotencyKey.CriarPendente(DefaultKey, empresaId, $"POST {DefaultPath}", null, TimeSpan.FromHours(24), DateTime.UtcNow);
        repo.TryBeginAsync(DefaultKey, empresaId, $"POST {DefaultPath}", Arg.Any<string?>(), Arg.Any<TimeSpan>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns((entry, true));

        var act = () => mw.InvokeAsync(ctx);

        await act.Should().ThrowAsync<InvalidOperationException>();
        called[0].Should().Be(1);
        await repo.Received(1).MarcarFalhouAsync(entry.Id, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Colisao_concluido_com_payload_igual_faz_replay_sem_chamar_next()
    {
        var empresaId = Guid.NewGuid();
        var (mw, ctx, repo, called) = Setup(empresaId: empresaId, body: DefaultBody);
        var hash = Sha256Hex(DefaultBody);
        var entry = IdempotencyKey.CriarPendente(DefaultKey, empresaId, $"POST {DefaultPath}", hash, TimeSpan.FromHours(24), DateTime.UtcNow);
        entry.MarcarConcluido(201, "{\"cached\":true}", DateTime.UtcNow);
        repo.TryBeginAsync(DefaultKey, empresaId, $"POST {DefaultPath}", Arg.Any<string?>(), Arg.Any<TimeSpan>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns((entry, false));

        await mw.InvokeAsync(ctx);

        called[0].Should().Be(0);
        ctx.Response.StatusCode.Should().Be(201);
        ctx.Response.Headers["X-Idempotent-Replay"].ToString().Should().Be("true");
        ctx.Response.Body.Position = 0;
        var written = await new StreamReader(ctx.Response.Body).ReadToEndAsync();
        written.Should().Be("{\"cached\":true}");
    }

    [Fact]
    public async Task Colisao_concluido_com_payload_diferente_retorna_422_sem_chamar_next()
    {
        var empresaId = Guid.NewGuid();
        var (mw, ctx, repo, called) = Setup(empresaId: empresaId, body: DefaultBody);
        var entry = IdempotencyKey.CriarPendente(DefaultKey, empresaId, $"POST {DefaultPath}", "hash-de-outra-requisicao", TimeSpan.FromHours(24), DateTime.UtcNow);
        entry.MarcarConcluido(201, "{\"cached\":true}", DateTime.UtcNow);
        repo.TryBeginAsync(DefaultKey, empresaId, $"POST {DefaultPath}", Arg.Any<string?>(), Arg.Any<TimeSpan>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns((entry, false));

        await mw.InvokeAsync(ctx);

        called[0].Should().Be(0);
        ctx.Response.StatusCode.Should().Be(StatusCodes.Status422UnprocessableEntity);
    }

    [Fact]
    public async Task Usuarios_diferentes_da_mesma_empresa_com_a_mesma_chave_nao_dividem_o_escopo()
    {
        // #3094: a chave e escopada por empresa+recurso; sem o usuario, B receberia o replay da resposta de A.
        var empresaId = Guid.NewGuid();
        var usuarioA = Guid.NewGuid();
        var usuarioB = Guid.NewGuid();
        var (mwA, ctxA, repoA, _) = Setup(empresaId: empresaId, usuarioId: usuarioA);
        var (mwB, ctxB, repoB, _) = Setup(empresaId: empresaId, usuarioId: usuarioB);
        string? escopoA = null, escopoB = null;
        repoA.TryBeginAsync(DefaultKey, empresaId, Arg.Do<string>(m => escopoA = m), Arg.Any<string?>(), Arg.Any<TimeSpan>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(c => (IdempotencyKey.CriarPendente(DefaultKey, empresaId, c.ArgAt<string>(2), null, TimeSpan.FromHours(24), DateTime.UtcNow), true));
        repoB.TryBeginAsync(DefaultKey, empresaId, Arg.Do<string>(m => escopoB = m), Arg.Any<string?>(), Arg.Any<TimeSpan>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(c => (IdempotencyKey.CriarPendente(DefaultKey, empresaId, c.ArgAt<string>(2), null, TimeSpan.FromHours(24), DateTime.UtcNow), true));

        await mwA.InvokeAsync(ctxA);
        await mwB.InvokeAsync(ctxB);

        escopoA.Should().Be($"POST {DefaultPath} u:{usuarioA:N}");
        escopoB.Should().Be($"POST {DefaultPath} u:{usuarioB:N}");
    }

    [Fact]
    public async Task Anonimo_mantem_o_escopo_sem_usuario()
    {
        var empresaId = Guid.NewGuid();
        var (mw, ctx, repo, _) = Setup(empresaId: empresaId, usuarioId: Guid.Empty);
        string? escopo = null;
        repo.TryBeginAsync(DefaultKey, empresaId, Arg.Do<string>(m => escopo = m), Arg.Any<string?>(), Arg.Any<TimeSpan>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(c => (IdempotencyKey.CriarPendente(DefaultKey, empresaId, c.ArgAt<string>(2), null, TimeSpan.FromHours(24), DateTime.UtcNow), true));

        await mw.InvokeAsync(ctx);

        escopo.Should().Be($"POST {DefaultPath}");
    }

    [Fact]
    public async Task Concluido_com_hash_nulo_do_corpo_grande_retorna_422_em_vez_de_replay()
    {
        // #3094: corpo acima de 256 KB nao tem hash; sem como provar que e o mesmo corpo, nao ha replay.
        var empresaId = Guid.NewGuid();
        var (mw, ctx, repo, called) = Setup(empresaId: empresaId);
        ctx.Request.ContentLength = 300 * 1024;
        var entry = IdempotencyKey.CriarPendente(DefaultKey, empresaId, $"POST {DefaultPath}", null, TimeSpan.FromHours(24), DateTime.UtcNow);
        entry.MarcarConcluido(201, "{\"cached\":true}", DateTime.UtcNow);
        repo.TryBeginAsync(DefaultKey, empresaId, $"POST {DefaultPath}", null, Arg.Any<TimeSpan>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns((entry, false));

        await mw.InvokeAsync(ctx);

        called[0].Should().Be(0);
        ctx.Response.StatusCode.Should().Be(StatusCodes.Status422UnprocessableEntity);
        ctx.Response.Headers.ContainsKey("X-Idempotent-Replay").Should().BeFalse();
    }

    [Fact]
    public async Task Colisao_pendente_com_lease_ativo_retorna_409_sem_chamar_next()
    {
        var empresaId = Guid.NewGuid();
        var (mw, ctx, repo, called) = Setup(empresaId: empresaId);
        var entry = IdempotencyKey.CriarPendente(DefaultKey, empresaId, $"POST {DefaultPath}", null, TimeSpan.FromHours(24), DateTime.UtcNow);
        // LockedAtUtc = agora (recem criado) -> lease de 60s ainda vale.
        repo.TryBeginAsync(DefaultKey, empresaId, $"POST {DefaultPath}", Arg.Any<string?>(), Arg.Any<TimeSpan>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns((entry, false));

        await mw.InvokeAsync(ctx);

        called[0].Should().Be(0);
        ctx.Response.StatusCode.Should().Be(StatusCodes.Status409Conflict);
        await repo.DidNotReceiveWithAnyArgs().TryTakeoverAsync(Arg.Any<Guid>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Colisao_pendente_com_lease_expirado_faz_takeover_e_roda_next()
    {
        var empresaId = Guid.NewGuid();
        var (mw, ctx, repo, called) = Setup(empresaId: empresaId);
        var entry = IdempotencyKey.CriarPendente(DefaultKey, empresaId, $"POST {DefaultPath}", null, TimeSpan.FromHours(24), DateTime.UtcNow);
        entry.LockedAtUtc = DateTime.UtcNow.AddSeconds(-120); // lease de 60s expirado
        repo.TryBeginAsync(DefaultKey, empresaId, $"POST {DefaultPath}", Arg.Any<string?>(), Arg.Any<TimeSpan>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns((entry, false));
        repo.TryTakeoverAsync(entry.Id, entry.LockedAtUtc, Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(true);

        await mw.InvokeAsync(ctx);

        called[0].Should().Be(1);
        await repo.Received(1).TryTakeoverAsync(entry.Id, entry.LockedAtUtc, Arg.Any<DateTime>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Colisao_pendente_com_lease_expirado_mas_takeover_perdido_retorna_409()
    {
        var empresaId = Guid.NewGuid();
        var (mw, ctx, repo, called) = Setup(empresaId: empresaId);
        var entry = IdempotencyKey.CriarPendente(DefaultKey, empresaId, $"POST {DefaultPath}", null, TimeSpan.FromHours(24), DateTime.UtcNow);
        entry.LockedAtUtc = DateTime.UtcNow.AddSeconds(-120);
        repo.TryBeginAsync(DefaultKey, empresaId, $"POST {DefaultPath}", Arg.Any<string?>(), Arg.Any<TimeSpan>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns((entry, false));
        // Outro concorrente ja tomou o lease entre o SELECT e este CAS.
        repo.TryTakeoverAsync(entry.Id, entry.LockedAtUtc, Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(false);

        await mw.InvokeAsync(ctx);

        called[0].Should().Be(0);
        ctx.Response.StatusCode.Should().Be(StatusCodes.Status409Conflict);
    }

    [Fact]
    public async Task Colisao_falhou_reabre_via_CAS_e_roda_next()
    {
        var empresaId = Guid.NewGuid();
        var (mw, ctx, repo, called) = Setup(empresaId: empresaId);
        var entry = IdempotencyKey.CriarPendente(DefaultKey, empresaId, $"POST {DefaultPath}", "hash-antigo", TimeSpan.FromHours(24), DateTime.UtcNow);
        entry.MarcarFalhou(DateTime.UtcNow);
        repo.TryBeginAsync(DefaultKey, empresaId, $"POST {DefaultPath}", Arg.Any<string?>(), Arg.Any<TimeSpan>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns((entry, false));
        repo.TryReabrirAsync(entry.Id, Arg.Any<string?>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(true);

        await mw.InvokeAsync(ctx);

        called[0].Should().Be(1);
        await repo.Received(1).TryReabrirAsync(entry.Id, Arg.Any<string?>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Colisao_falhou_mas_reabertura_perdida_retorna_409()
    {
        var empresaId = Guid.NewGuid();
        var (mw, ctx, repo, called) = Setup(empresaId: empresaId);
        var entry = IdempotencyKey.CriarPendente(DefaultKey, empresaId, $"POST {DefaultPath}", "hash-antigo", TimeSpan.FromHours(24), DateTime.UtcNow);
        entry.MarcarFalhou(DateTime.UtcNow);
        repo.TryBeginAsync(DefaultKey, empresaId, $"POST {DefaultPath}", Arg.Any<string?>(), Arg.Any<TimeSpan>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns((entry, false));
        repo.TryReabrirAsync(entry.Id, Arg.Any<string?>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(false);

        await mw.InvokeAsync(ctx);

        called[0].Should().Be(0);
        ctx.Response.StatusCode.Should().Be(StatusCodes.Status409Conflict);
    }
    // #1578: a tabela nunca era limpa. A requisição idempotente apaga as chaves expiradas da própria
    // empresa, no máximo uma vez por hora, com o tenant que ela já tem.
    private static (IdempotencyMiddleware mw, IIdempotencyKeyRepository repo, Func<Guid, string, Task<HttpContext>> pedir) SetupLimpeza(
        TimeProvider relogio, RequestDelegate? proximo = null)
    {
        var repo = Substitute.For<IIdempotencyKeyRepository>();
        repo.TryBeginAsync(Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<TimeSpan>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(c => (IdempotencyKey.CriarPendente(c.ArgAt<string>(0), c.ArgAt<Guid>(1), c.ArgAt<string>(2), c.ArgAt<string?>(3), c.ArgAt<TimeSpan>(4), c.ArgAt<DateTime>(5)), true));
        RequestDelegate next = proximo ?? (c => { c.Response.StatusCode = StatusCodes.Status200OK; return Task.CompletedTask; });
        var mw = new IdempotencyMiddleware(
            next, new IdempotencyOptions().Add("/api/pedidos"), NullLogger<IdempotencyMiddleware>.Instance, relogio);

        async Task<HttpContext> Pedir(Guid empresaId, string chave)
        {
            var services = new ServiceCollection();
            var user = Substitute.For<ICurrentUserAccessor>();
            user.EmpresaId.Returns(empresaId);
            services.AddSingleton(user);
            services.AddSingleton(repo);
            var ctx = new DefaultHttpContext { RequestServices = services.BuildServiceProvider() };
            ctx.Request.Method = HttpMethods.Post;
            ctx.Request.Path = DefaultPath;
            ctx.Request.Headers[Header] = chave;
            var bytes = Encoding.UTF8.GetBytes(DefaultBody);
            ctx.Request.Body = new MemoryStream(bytes);
            ctx.Request.ContentLength = bytes.Length;
            ctx.Response.Body = new MemoryStream();
            await mw.InvokeAsync(ctx);
            return ctx;
        }

        return (mw, repo, Pedir);
    }

    // #4141: quem reserva e quem confere o prazo da reserva leem o mesmo relógio.
    [Fact]
    public async Task Segunda_requisicao_durante_a_primeira_recebe_409_com_o_relogio_adiantado()
    {
        var relogio = new FakeTimeProvider(DateTimeOffset.UtcNow.AddMinutes(5));
        var empresaId = Guid.NewGuid();
        Func<Guid, string, Task<HttpContext>> pedir = null!;
        HttpContext? segunda = null;
        var rodadas = 0;
        var (_, repo, pedirNoMiddleware) = SetupLimpeza(relogio, async c =>
        {
            if (++rodadas == 1) segunda = await pedir(empresaId, "k-1");
            c.Response.StatusCode = StatusCodes.Status200OK;
        });
        pedir = pedirNoMiddleware;
        IdempotencyKey? reserva = null;
        repo.TryBeginAsync(Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<TimeSpan>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(c => reserva is null
                ? (reserva = IdempotencyKey.CriarPendente(c.ArgAt<string>(0), c.ArgAt<Guid>(1), c.ArgAt<string>(2), c.ArgAt<string?>(3), c.ArgAt<TimeSpan>(4), c.ArgAt<DateTime>(5)), true)
                : (reserva, false));

        await pedir(empresaId, "k-1");

        segunda!.Response.StatusCode.Should().Be(StatusCodes.Status409Conflict);
        await repo.DidNotReceiveWithAnyArgs().TryTakeoverAsync(default, default, default, default);
    }

    [Fact]
    public async Task Requisicao_idempotente_limpa_as_chaves_expiradas_uma_vez_por_hora_por_empresa()
    {
        var relogio = new FakeTimeProvider(new DateTimeOffset(2026, 10, 11, 12, 0, 0, TimeSpan.Zero));
        var (_, repo, pedir) = SetupLimpeza(relogio);
        var empresa = Guid.NewGuid();

        await pedir(empresa, "k-1");
        await repo.Received(1).CleanupExpiredAsync(relogio.GetUtcNow().UtcDateTime, Arg.Any<CancellationToken>());

        relogio.Advance(TimeSpan.FromMinutes(59));
        await pedir(empresa, "k-2");
        await repo.Received(1).CleanupExpiredAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>());

        relogio.Advance(TimeSpan.FromMinutes(1));
        await pedir(empresa, "k-3");
        await repo.Received(2).CleanupExpiredAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Limpeza_de_uma_empresa_nao_adia_a_de_outra()
    {
        var (_, repo, pedir) = SetupLimpeza(new FakeTimeProvider(DateTimeOffset.UtcNow));

        await pedir(Guid.NewGuid(), "k-1");
        await pedir(Guid.NewGuid(), "k-2");

        await repo.Received(2).CleanupExpiredAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Falha_na_limpeza_nao_derruba_a_requisicao_nem_o_registro_da_chave()
    {
        var (_, repo, pedir) = SetupLimpeza(new FakeTimeProvider(DateTimeOffset.UtcNow));
        repo.CleanupExpiredAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns<Task<int>>(_ => throw new InvalidOperationException("banco fora"));

        var ctx = await pedir(Guid.NewGuid(), "k-1");

        ctx.Response.StatusCode.Should().Be(StatusCodes.Status200OK);
        await repo.Received(1).MarcarConcluidoAsync(Arg.Any<Guid>(), StatusCodes.Status200OK, Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Rota_fora_da_whitelist_nao_dispara_limpeza()
    {
        var (mw, ctx, repo, _) = Setup(path: "/api/produtos");

        await mw.InvokeAsync(ctx);

        await repo.DidNotReceiveWithAnyArgs().CleanupExpiredAsync(default, default);
    }
}
