using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Services.Auth;
using EasyStock.Application.UseCases.AlterarSenha;
using EasyStock.Application.Validators;
using EasyStock.TestHelpers;
using Microsoft.Extensions.Logging;
using AlterarSenhaUsuarioCommand = EasyStock.Application.UseCases.AlterarSenhaUsuario.AlterarSenhaCommand;
using AlterarSenhaUsuarioUseCase = EasyStock.Application.UseCases.AlterarSenhaUsuario.AlterarSenhaUsuarioUseCase;

namespace EasyStock.Application.Tests.UseCases;

/// <summary>
/// #3761 (seguranca-1): a senha atual da troca de senha (própria e por PUT /usuarios/{id}/senha) conta e bloqueia
/// como o login (#1781): quem tem um JWT emprestado não adivinha a senha em laço.
/// </summary>
public class TrocaDeSenhaLimiteDeTentativasTests
{
    private readonly IUsuarioRepository _usuarios = Substitute.For<IUsuarioRepository>();
    private readonly IResetTokenRepository _resetTokens = Substitute.For<IResetTokenRepository>();
    private readonly FakeUnitOfWork _unitOfWork = new();
    private readonly RevogadorSessoes _revogador;
    private readonly Usuario _usuario;

    public TrocaDeSenhaLimiteDeTentativasTests()
    {
        _revogador = new RevogadorSessoes(
            _usuarios, Substitute.For<IRefreshTokenRepository>(), Substitute.For<ICacheService>(),
            new FakeTimeProvider(DateTimeOffset.UtcNow), Substitute.For<ILogger<RevogadorSessoes>>());
        _usuario = Usuario.Criar("Ana", "ana@casadababa.com", FakePasswordHasher.MakeHash("SenhaAntiga@123"));
        _usuarios.GetByIdAsync(_usuario.Id).Returns(_usuario);
        _usuarios.ReservarTentativaDeSenhaAsync(_usuario.Id, Arg.Any<DateTime>()).Returns(true);
    }

    [Theory]
    [InlineData("AlterarSenha")]
    [InlineData("AlterarSenhaUsuario")]
    public async Task SenhaAtualErradaContaUmaTentativa(string fluxo)
    {
        await Assert.ThrowsAnyAsync<Exception>(() => TrocarSenhaAsync(fluxo, "SenhaErrada@999"));

        await _usuarios.Received(1).ReservarTentativaDeSenhaAsync(_usuario.Id, Arg.Any<DateTime>());
    }

    [Theory]
    [InlineData("AlterarSenha")]
    [InlineData("AlterarSenhaUsuario")]
    public async Task ContaBloqueadaRecusaAteComASenhaCerta(string fluxo)
    {
        _usuarios.ReservarTentativaDeSenhaAsync(_usuario.Id, Arg.Any<DateTime>()).Returns(false);

        await Assert.ThrowsAnyAsync<Exception>(() => TrocarSenhaAsync(fluxo, "SenhaAntiga@123"));

        await _usuarios.DidNotReceiveWithAnyArgs().UpdateAsync(default!);
        _unitOfWork.CommitCount.Should().Be(0);
    }

    [Theory]
    [InlineData("AlterarSenha")]
    [InlineData("AlterarSenhaUsuario")]
    public async Task ContaJaBloqueadaNemChegaAReservar(string fluxo)
    {
        _usuario.BloquearPorTentativas();

        await Assert.ThrowsAnyAsync<Exception>(() => TrocarSenhaAsync(fluxo, "SenhaAntiga@123"));

        await _usuarios.DidNotReceiveWithAnyArgs().ReservarTentativaDeSenhaAsync(default, default);
        _unitOfWork.CommitCount.Should().Be(0);
    }

    [Theory]
    [InlineData("AlterarSenha")]
    [InlineData("AlterarSenhaUsuario")]
    public async Task SenhaCertaTrocaEZeraOContador(string fluxo)
    {
        _usuario.IncrementarTentativasFalha();

        await TrocarSenhaAsync(fluxo, "SenhaAntiga@123");

        _usuario.FailedLoginAttempts.Should().Be(0);
        await _usuarios.Received(1).UpdateAsync(_usuario);
        _unitOfWork.CommitCount.Should().Be(1);
    }

    private Task TrocarSenhaAsync(string fluxo, string senhaAtual)
    {
        var hasher = new FakePasswordHasher();
        if (fluxo == "AlterarSenha")
        {
            var logado = Substitute.For<ICurrentUserAccessor>();
            logado.UsuarioId.Returns(_usuario.Id);
            return new AlterarSenhaUseCase(
                    _usuarios, logado, _revogador, _resetTokens, _unitOfWork, hasher, Substitute.For<ILogger<AlterarSenhaUseCase>>())
                .ExecuteAsync(new AlterarSenhaCommand(senhaAtual, "NovaSenha@456"));
        }

        return new AlterarSenhaUsuarioUseCase(
                _usuarios, new AlterarSenhaUsuarioCommandValidator(), _revogador, _resetTokens, _unitOfWork, hasher,
                Substitute.For<ILogger<AlterarSenhaUsuarioUseCase>>())
            .ExecuteAsync(new AlterarSenhaUsuarioCommand(_usuario.Id, senhaAtual, "NovaSenha@456"));
    }
}
