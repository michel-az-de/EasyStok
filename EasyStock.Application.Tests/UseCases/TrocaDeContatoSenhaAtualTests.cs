namespace EasyStock.Application.Tests.UseCases;

/// <summary>
/// #3837: a senha atual da troca de contato reserva a tentativa de forma atômica (como #3761/#1781). A reserva já grava a
/// falha, então o serviço não grava de novo; com a senha certa devolve a tentativa, porque o chamador pode não commitar.
/// </summary>
public class TrocaDeContatoSenhaAtualTests
{
    private readonly TrocaDeContatoFixture _f = new();
    private readonly Usuario _ana;

    public TrocaDeContatoSenhaAtualTests()
    {
        _ana = _f.NovoUsuario();
        _f.Usuarios.ReservarTentativaDeSenhaAsync(_ana.Id, Arg.Any<DateTime>()).Returns(true);
    }

    [Fact]
    public async Task SenhaErradaUsaAReservaENaoGravaDeNovo()
    {
        var acao = () => _f.Servico.ExigirSenhaAtualAsync(_ana, "SenhaErrada@999");

        await acao.Should().ThrowAsync<UsuarioNaoAutorizadoException>().WithMessage("Senha atual incorreta.");
        await _f.Usuarios.Received(1).ReservarTentativaDeSenhaAsync(_ana.Id, Arg.Any<DateTime>());
        await _f.Usuarios.DidNotReceiveWithAnyArgs().UpdateAsync(default!);
        await _f.Usuarios.DidNotReceive().DevolverTentativaDeSenhaAsync(Arg.Any<Guid>());
        _f.UnitOfWork.CommitCount.Should().Be(0);
        _ana.FailedLoginAttempts.Should().Be(0, "quem contou a falha foi a reserva, no banco");
    }

    [Fact]
    public async Task SenhaCertaDevolveATentativaEZeraOContadorEmMemoria()
    {
        _ana.FailedLoginAttempts = 2;

        await _f.Servico.ExigirSenhaAtualAsync(_ana, TrocaDeContatoFixture.SenhaCerta);

        await _f.Usuarios.Received(1).DevolverTentativaDeSenhaAsync(_ana.Id);
        _ana.FailedLoginAttempts.Should().Be(0);
        _f.UnitOfWork.CommitCount.Should().Be(0);
    }

    [Fact]
    public async Task ReservaNegadaRecusaAteComASenhaCerta()
    {
        _f.Usuarios.ReservarTentativaDeSenhaAsync(_ana.Id, Arg.Any<DateTime>()).Returns(false);

        var acao = () => _f.Servico.ExigirSenhaAtualAsync(_ana, TrocaDeContatoFixture.SenhaCerta);

        await acao.Should().ThrowAsync<UsuarioNaoAutorizadoException>().WithMessage("*bloqueada*");
        await _f.Usuarios.DidNotReceive().DevolverTentativaDeSenhaAsync(Arg.Any<Guid>());
    }

    [Fact]
    public async Task ContaJaBloqueadaNemChegaAReserva()
    {
        _ana.FailedLoginAttempts = Usuario.FalhasParaBloquear;
        _ana.LockoutEnd = DateTime.UtcNow.AddMinutes(10);

        var acao = () => _f.Servico.ExigirSenhaAtualAsync(_ana, TrocaDeContatoFixture.SenhaCerta);

        await acao.Should().ThrowAsync<UsuarioNaoAutorizadoException>().WithMessage("*bloqueada*");
        await _f.Usuarios.DidNotReceiveWithAnyArgs().ReservarTentativaDeSenhaAsync(default, default);
    }

    [Fact]
    public async Task SenhaVaziaRecusaSemReservar()
    {
        var acao = () => _f.Servico.ExigirSenhaAtualAsync(_ana, "  ");

        await acao.Should().ThrowAsync<UsuarioNaoAutorizadoException>().WithMessage("Informe a senha atual*");
        await _f.Usuarios.DidNotReceiveWithAnyArgs().ReservarTentativaDeSenhaAsync(default, default);
    }
}
