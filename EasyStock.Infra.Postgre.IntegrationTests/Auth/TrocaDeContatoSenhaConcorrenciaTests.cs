using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Notifications;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Services.Auth;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Exceptions;
using EasyStock.Infra.Async;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Infra.Postgre.Repositories;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace EasyStock.Infra.Postgre.IntegrationTests.Auth;

/// <summary>
/// #3837: a senha atual da troca de e-mail e telefone conta e bloqueia como o login (#1781), em Postgres real. Rajada
/// paralela de senhas erradas não pode passar do limite, e a senha certa seguida de gravação que não acontece não pode
/// acumular tentativas.
/// </summary>
[Collection("PostgreSqlTestCollection")]
public sealed class TrocaDeContatoSenhaConcorrenciaTests(PostgreSqlDatabaseFixture fixture)
{
    private const int Rajada = 12;
    private static readonly BCryptPasswordHasher Bcrypt = new();

    [SkippableFact]
    public async Task RajadaDeSenhasErradasNaTrocaDeContatoContaTodasEBloqueia()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var usuario = await SemearAsync("rui");
        var hasher = new HasherQueConta(usuario.SenhaHash);

        var resultados = await Task.WhenAll(Enumerable.Range(0, Rajada).Select(_ => Task.Run(async () =>
        {
            await using var db = fixture.CreateDbContext();
            var lido = (await new UsuarioRepository(db).GetByIdAsync(usuario.Id))!;
            try
            {
                await Servico(db, hasher).ExigirSenhaAtualAsync(lido, "senhaErrada");
                return null;
            }
            catch (Exception ex)
            {
                return ex;
            }
        })));

        resultados.Should().AllBeOfType<UsuarioNaoAutorizadoException>();
        hasher.ConferenciasDaSenhaReal.Should().BeLessThanOrEqualTo(Usuario.FalhasParaBloquear,
            "cada conferência da senha real exige uma tentativa reservada no banco");
        await using var leitura = fixture.CreateDbContext();
        var gravado = await leitura.Usuarios.AsNoTracking().SingleAsync(u => u.Id == usuario.Id);
        gravado.FailedLoginAttempts.Should().Be(Usuario.FalhasParaBloquear, "nenhuma falha paralela se perde");
        gravado.EstaBloqueado().Should().BeTrue();
    }

    [SkippableFact]
    public async Task SenhaCertaSemGravarDepoisNaoAcumulaTentativasNemBloqueia()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var usuario = await SemearAsync("bia");

        // Telefone igual: o use case confere a senha e retorna sem commit.
        for (var i = 0; i < Usuario.FalhasParaBloquear + 1; i++)
        {
            await using var db = fixture.CreateDbContext();
            var lido = (await new UsuarioRepository(db).GetByIdAsync(usuario.Id))!;
            await Servico(db, Bcrypt).ExigirSenhaAtualAsync(lido, "senhaCorreta");
        }

        await using var leitura = fixture.CreateDbContext();
        var gravado = await leitura.Usuarios.AsNoTracking().SingleAsync(u => u.Id == usuario.Id);
        gravado.FailedLoginAttempts.Should().Be(0);
        gravado.EstaBloqueado().Should().BeFalse();
    }

    private static TrocaDeContatoService Servico(EasyStockDbContext db, IPasswordHasher hasher) => new(
        new UsuarioRepository(db), Substitute.For<IEmailConfirmationTokenRepository>(), Substitute.For<INotificadorService>(),
        Substitute.For<IEmpresaPadraoResolver>(), Substitute.For<ITenantContextAccessor>(), Substitute.For<ICurrentUserAccessor>(),
        hasher, new ConfigurationBuilder().Build(), TimeProvider.System, NullLogger<TrocaDeContatoService>.Instance);

    private async Task<Usuario> SemearAsync(string nome)
    {
        var usuario = Usuario.Criar(nome, $"{nome}-{Guid.NewGuid():N}@casadababa.com", Bcrypt.Hash("senhaCorreta"));
        await using var db = fixture.CreateDbContext();
        db.Usuarios.Add(usuario);
        await db.SaveChangesAsync();
        return usuario;
    }

    /// <summary>BCrypt de verdade (o tempo dele abre a janela da corrida) contando as conferências do hash real.</summary>
    private sealed class HasherQueConta(string hashReal) : IPasswordHasher
    {
        private int _conferencias;
        public int ConferenciasDaSenhaReal => Volatile.Read(ref _conferencias);

        public string Hash(string password) => Bcrypt.Hash(password);

        public bool Verify(string password, string hash)
        {
            if (hash == hashReal) Interlocked.Increment(ref _conferencias);
            return Bcrypt.Verify(password, hash);
        }
    }
}
