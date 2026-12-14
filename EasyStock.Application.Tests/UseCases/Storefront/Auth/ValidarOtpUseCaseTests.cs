using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Application.UseCases.Storefront.Auth;
using EasyStock.Application.UseCases.Atendimento;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Domain.Entities.Storefront;
using EasyStock.Domain.Exceptions.Storefront;
using EasyStock.TestHelpers;
using Microsoft.Extensions.Logging;
using StorefrontEntity = EasyStock.Domain.Entities.Storefront.Storefront;

namespace EasyStock.Application.Tests.UseCases.Storefront.Auth;

/// <summary>
/// Testes do <see cref="ValidarOtpUseCase"/> (EZ-AUTH-002).
///
/// <para>Cobertura:</para>
/// <list type="bullet">
///   <item>Happy path — OTP válido → cria ClienteSession + retorna result com SessionId.</item>
///   <item>Cliente novo — criado na primeira validação.</item>
///   <item>Cliente existente — atualiza UltimoAcesso, não duplica.</item>
///   <item>OTP não encontrado → OtpInvalidoException.</item>
///   <item>OTP expirado → OtpExpiradoException.</item>
///   <item>Código errado (1 tentativa) → OtpInvalidoException + tentativas incrementadas.</item>
///   <item>Código errado (5ª tentativa) → OtpTentativasExcedidasException.</item>
///   <item>Storefront não encontrado → StorefrontNaoEncontradoException.</item>
/// </list>
/// </summary>
public class ValidarOtpUseCaseTests
{
    private static readonly DateTimeOffset Inicio =
        new(2026, 5, 24, 10, 0, 0, TimeSpan.Zero);

    private const string SlugValido = "casa-da-baba";
    private const string TelefoneE164 = "+5511997573992";
    private const string TelefoneBruto = "(11) 99757-3992";
    private const string CodigoValido = "123456";
    private const string IpOrigem = "203.0.113.42";
    private const string UserAgentTeste = "Mozilla/5.0 (TestAgent)";
    private const string AcceptLanguageTeste = "pt-BR,pt;q=0.9";

    // ── Fixture builders ─────────────────────────────────────────────────────

    private sealed record Fakes(
        IStorefrontRepository StorefrontRepository,
        IClienteOtpRepository ClienteOtpRepository,
        IClienteStorefrontRepository ClienteRepository,
        IClienteRepository CadastroRepository,
        IClienteSessionRepository ClienteSessionRepository,
        IPasswordHasher PasswordHasher,
        FakeUnitOfWork UnitOfWork,
        FakeTimeProvider Time,
        ILogger<ValidarOtpUseCase> Logger,
        Guid EmpresaId,
        StorefrontEntity Storefront);

    private static Fakes BuildFakes(
        bool storefrontAtivo = true,
        Cliente? clienteExistente = null)
    {
        var empresaId = clienteExistente?.EmpresaId ?? Guid.NewGuid();
        var storefront = StorefrontEntity.Criar(
            empresaId: empresaId,
            slug: SlugValido,
            tituloPublico: "Casa da Baba",
            pedidoMinimoEntrega: 0m);
        if (storefrontAtivo)
            storefront.Ativar();

        var storefrontRepo = Substitute.For<IStorefrontRepository>();
        storefrontRepo.GetBySlugAsync(SlugValido, Arg.Any<CancellationToken>())
            .Returns(storefront);

        var time = new FakeTimeProvider(Inicio);
        var hasher = new FakePasswordHasher();
        var telefoneHash = ClienteOtp.CalcularTelefoneHash(TelefoneE164);
        var codigoHash = FakePasswordHasher.MakeHash(CodigoValido);

        // OTP ativo padrão (não expirado, não consumido)
        var otp = ClienteOtp.Criar(
            empresaId: empresaId,
            telefoneHash: telefoneHash,
            codigoHash: codigoHash,
            time: time);

        var clienteOtpRepo = Substitute.For<IClienteOtpRepository>();
        clienteOtpRepo
            .GetAtivoPorTelefoneHashAsync(
                Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(otp);
        // #1781: o banco aceita a reserva da tentativa (ainda abaixo do limite).
        clienteOtpRepo.ReservarTentativaAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(true);
        clienteOtpRepo.ConsumirAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(true);

        var clienteRepo = Substitute.For<IClienteStorefrontRepository>();
        clienteRepo
            .GetByTelefoneHashAsync(Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(clienteExistente);

        var sessionRepo = Substitute.For<IClienteSessionRepository>();
        var uow = new FakeUnitOfWork();
        var logger = Substitute.For<ILogger<ValidarOtpUseCase>>();

        return new Fakes(
            storefrontRepo, clienteOtpRepo, clienteRepo, Substitute.For<IClienteRepository>(), sessionRepo,
            hasher, uow, time, logger, empresaId, storefront);
    }

    private static ValidarOtpUseCase BuildUseCase(Fakes f) => new(
        f.StorefrontRepository,
        f.ClienteOtpRepository,
        f.ClienteRepository,
        f.ClienteSessionRepository,
        new IdentificarClientePorTelefoneUseCase(f.CadastroRepository, f.ClienteRepository,
            Substitute.For<EasyStock.Application.Ports.Output.Persistence.Atendimento.IVinculoClienteConversaRepository>(), Substitute.For<ILogger<IdentificarClientePorTelefoneUseCase>>()),
        f.PasswordHasher,
        f.UnitOfWork,
        f.Time,
        f.Logger);

    private static ValidarOtpInput Input(
        string? telefone = null,
        string? codigo = null) => new(
        Slug: SlugValido,
        Telefone: telefone ?? TelefoneBruto,
        Codigo: codigo ?? CodigoValido,
        IpOrigem: IpOrigem,
        UserAgent: UserAgentTeste,
        AcceptLanguage: AcceptLanguageTeste);

    // ── Happy path — cliente novo ────────────────────────────────────────────

    [Fact]
    public async Task TelefoneCompartilhadoSemIdentidadeOtpNaoCriaSessaoPessoal()
    {
        var f = BuildFakes();
        f.CadastroRepository.TemTelefoneCompartilhadoAsync(f.EmpresaId, Arg.Any<IReadOnlyList<string>>(),
            Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>()).Returns(true);

        await BuildUseCase(f).Invoking(u => u.ExecuteAsync(Input())).Should().ThrowAsync<TelefoneCompartilhadoException>();

        await f.ClienteSessionRepository.DidNotReceiveWithAnyArgs().AddAsync(default!, default);
        await f.CadastroRepository.DidNotReceiveWithAnyArgs().AddAsync(default!);
        f.UnitOfWork.CommitCount.Should().Be(0);
    }

    [Fact]
    public async Task TelefoneCompartilhadoPreservaDonoDaIdentidadeOtpJaExistente()
    {
        var cliente = Cliente.Criar(Guid.NewGuid(), "Ana");
        cliente.TelefoneHash = ClienteOtp.CalcularTelefoneHash(TelefoneE164);
        var f = BuildFakes(clienteExistente: cliente);
        f.CadastroRepository.TemTelefoneCompartilhadoAsync(f.EmpresaId, Arg.Any<IReadOnlyList<string>>(),
            Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>()).Returns(true);

        await BuildUseCase(f).ExecuteAsync(Input());

        await f.ClienteSessionRepository.Received(1).AddAsync(Arg.Is<ClienteSession>(s => s.ClienteId == cliente.Id),
            Arg.Any<CancellationToken>());
        await f.CadastroRepository.DidNotReceiveWithAnyArgs().TemTelefoneCompartilhadoAsync(default, default!, default!, default);
        cliente.TelefoneHash.Should().Be(ClienteOtp.CalcularTelefoneHash(TelefoneE164));
    }

    [Fact]
    public async Task ExecuteAsync_HappyPath_CriaClienteESession()
    {
        var f = BuildFakes();
        var useCase = BuildUseCase(f);

        var result = await useCase.ExecuteAsync(Input());

        result.SessionId.Should().NotBeEmpty();
        result.TelefoneOfuscado.Should().StartWith("+5511").And.Contain("*");
        result.MaxAgeSecs.Should().Be(2592000, "30 dias em segundos");

        await f.CadastroRepository.Received(1).AddAsync(
            Arg.Is<Cliente>(c => c.EmpresaId == f.EmpresaId));
        await f.ClienteSessionRepository.Received(1).AddAsync(
            Arg.Is<ClienteSession>(s => s.EmpresaId == f.EmpresaId),
            Arg.Any<CancellationToken>());
        f.UnitOfWork.CommitCount.Should().Be(1);
    }

    [Fact]
    public async Task ExecuteAsync_HappyPath_OtpConsumidoAposValidacao()
    {
        var f = BuildFakes();
        ClienteOtp? otpLido = null;
        f.ClienteOtpRepository
            .GetAtivoPorTelefoneHashAsync(Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(c => otpLido = ClienteOtp.Criar(f.EmpresaId, ClienteOtp.CalcularTelefoneHash(TelefoneE164),
                FakePasswordHasher.MakeHash(CodigoValido), f.Time));

        var useCase = BuildUseCase(f);
        await useCase.ExecuteAsync(Input());

        // #1781: o consumo é um UPDATE atômico no banco (só um paralelo leva o OTP).
        await f.ClienteOtpRepository.Received(1).ConsumirAsync(otpLido!.Id, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ExecuteAsync_ComSessaoAnterior_RevogaAAnteriorNoMesmoCommitDaNova()
    {
        // seguranca-sessao-13 (#3756): novo login no aparelho não deixa a sessão do cookie antigo valendo no banco.
        var f = BuildFakes();
        var anterior = ClienteSession.Criar(Guid.NewGuid(), f.EmpresaId, f.Time);
        f.ClienteSessionRepository.GetByIdAsync(anterior.Id, Arg.Any<CancellationToken>()).Returns(anterior);

        var result = await BuildUseCase(f).ExecuteAsync(Input() with { SessaoAnteriorId = anterior.Id });

        anterior.Revogada.Should().BeTrue();
        anterior.MotivoRevogacao.Should().Be("novo_login");
        await f.ClienteSessionRepository.Received(1).UpdateAsync(anterior, Arg.Any<CancellationToken>());
        result.SessionId.Should().NotBe(anterior.Id);
        f.UnitOfWork.CommitCount.Should().Be(1);
    }

    [Fact]
    public async Task ExecuteAsync_SessaoAnteriorDeOutraEmpresa_NaoRevogaAAnterior()
    {
        var f = BuildFakes();
        var anterior = ClienteSession.Criar(Guid.NewGuid(), Guid.NewGuid(), f.Time);
        f.ClienteSessionRepository.GetByIdAsync(anterior.Id, Arg.Any<CancellationToken>()).Returns(anterior);

        await BuildUseCase(f).ExecuteAsync(Input() with { SessaoAnteriorId = anterior.Id });

        anterior.Revogada.Should().BeFalse();
        await f.ClienteSessionRepository.DidNotReceive().UpdateAsync(anterior, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ExecuteAsync_CodigoErradoComSessaoAnterior_NaoRevogaAAnterior()
    {
        // Quem erra o código não pode derrubar a sessão de quem já estava logado.
        var f = BuildFakes();
        var anterior = ClienteSession.Criar(Guid.NewGuid(), f.EmpresaId, f.Time);
        f.ClienteSessionRepository.GetByIdAsync(anterior.Id, Arg.Any<CancellationToken>()).Returns(anterior);

        await BuildUseCase(f).Invoking(u => u.ExecuteAsync(Input(codigo: "000000") with { SessaoAnteriorId = anterior.Id }))
            .Should().ThrowAsync<OtpInvalidoException>();

        anterior.Revogada.Should().BeFalse();
        await f.ClienteSessionRepository.DidNotReceiveWithAnyArgs().UpdateAsync(default!, default);
    }

    [Fact]
    public async Task ExecuteAsync_OtpConsumidoPorOutraRequisicao_LancaOtpInvalidoSemSessao()
    {
        // #1781: dois POST com o código certo em paralelo; o banco entrega o OTP a um só.
        var f = BuildFakes();
        f.ClienteOtpRepository.ConsumirAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(false);

        await BuildUseCase(f).Invoking(u => u.ExecuteAsync(Input()))
            .Should().ThrowAsync<OtpInvalidoException>();

        await f.ClienteSessionRepository.DidNotReceive().AddAsync(Arg.Any<ClienteSession>(), Arg.Any<CancellationToken>());
        await f.CadastroRepository.DidNotReceive().AddAsync(Arg.Any<Cliente>());
        f.UnitOfWork.CommitCount.Should().Be(0);
    }

    [Fact]
    public async Task ExecuteAsync_ReservaRecusadaPorqueOutraRequisicaoConsumiu_LancaOtpInvalido()
    {
        // Dois códigos certos em paralelo: a requisição que leu o OTP antes do consumo da outra tem a reserva
        // recusada pelo NOT Consumido. É código usado, não tentativa esgotada (CI da PR #1815, 14/10/2026).
        var f = BuildFakes();
        f.ClienteOtpRepository.ReservarTentativaAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(false);
        f.ClienteOtpRepository.ConsumidoAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(true);

        await BuildUseCase(f).Invoking(u => u.ExecuteAsync(Input()))
            .Should().ThrowAsync<OtpInvalidoException>();

        await f.ClienteSessionRepository.DidNotReceive().AddAsync(Arg.Any<ClienteSession>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ExecuteAsync_ReservaRecusadaSemConsumo_LancaOtpTentativasExcedidas()
    {
        var f = BuildFakes();
        f.ClienteOtpRepository.ReservarTentativaAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(false);
        f.ClienteOtpRepository.ConsumidoAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(false);

        await BuildUseCase(f).Invoking(u => u.ExecuteAsync(Input()))
            .Should().ThrowAsync<OtpTentativasExcedidasException>();
    }

    // ── Cliente existente ────────────────────────────────────────────────────

    [Fact]
    public async Task ExecuteAsync_ClienteExistente_AtualizaUltimoAcessoNaoDuplica()
    {
        var time = new FakeTimeProvider(Inicio);
        var telefoneHash = ClienteOtp.CalcularTelefoneHash(TelefoneE164);
        var clienteExistente = Cliente.CriarParaStorefront(Guid.NewGuid(), telefoneHash, time);

        var f = BuildFakes(clienteExistente: clienteExistente);
        var useCase = BuildUseCase(f);

        await useCase.ExecuteAsync(Input());

        await f.ClienteRepository.DidNotReceive().AddAsync(
            Arg.Any<Cliente>(), Arg.Any<CancellationToken>());
        await f.ClienteRepository.Received(1).UpdateAsync(
            Arg.Any<Cliente>(), Arg.Any<CancellationToken>());
    }

    // ── OTP não encontrado ───────────────────────────────────────────────────

    [Fact]
    public async Task ExecuteAsync_OtpNaoEncontrado_LancaOtpInvalido()
    {
        var f = BuildFakes();
        f.ClienteOtpRepository
            .GetAtivoPorTelefoneHashAsync(
                Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns((ClienteOtp?)null);

        var useCase = BuildUseCase(f);

        await useCase.Invoking(u => u.ExecuteAsync(Input()))
            .Should().ThrowAsync<OtpInvalidoException>();
        await f.ClienteRepository.DidNotReceive().AddAsync(
            Arg.Any<Cliente>(), Arg.Any<CancellationToken>());
    }

    // ── OTP expirado ─────────────────────────────────────────────────────────

    [Fact]
    public async Task ExecuteAsync_OtpExpirado_LancaOtpExpirado()
    {
        var f = BuildFakes();
        f.Time.Advance(TimeSpan.FromMinutes(10)); // > 5min → expirado

        var useCase = BuildUseCase(f);

        await useCase.Invoking(u => u.ExecuteAsync(Input()))
            .Should().ThrowAsync<OtpExpiradoException>();
    }

    // ── Código errado ────────────────────────────────────────────────────────

    [Fact]
    public async Task ExecuteAsync_CodigoErrado_LancaOtpInvalidoEIncrementaTentativas()
    {
        var f = BuildFakes();
        var useCase = BuildUseCase(f);

        await useCase.Invoking(u => u.ExecuteAsync(Input(codigo: "000000")))
            .Should().ThrowAsync<OtpInvalidoException>();

        // #1781: a tentativa é gravada pela reserva atômica no banco; regravar o OTP lido devolveria o contador
        // ao valor velho e perderia as tentativas paralelas.
        await f.ClienteOtpRepository.Received(1).ReservarTentativaAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
        await f.ClienteOtpRepository.DidNotReceive().UpdateAsync(Arg.Any<ClienteOtp>(), Arg.Any<CancellationToken>());
        await f.ClienteRepository.DidNotReceive().AddAsync(
            Arg.Any<Cliente>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ExecuteAsync_5TentativasErradas_LancaOtpTentativasExcedidas()
    {
        var f = BuildFakes();
        var telefoneHash = ClienteOtp.CalcularTelefoneHash(TelefoneE164);
        var time = new FakeTimeProvider(Inicio);
        var otpEsgotado = ClienteOtp.Criar(
            empresaId: f.EmpresaId,
            telefoneHash: telefoneHash,
            codigoHash: FakePasswordHasher.MakeHash(CodigoValido),
            time: time);

        // Simular 4 tentativas já registradas
        for (var i = 0; i < 4; i++)
            otpEsgotado.RegistrarTentativa();

        f.ClienteOtpRepository
            .GetAtivoPorTelefoneHashAsync(
                Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(otpEsgotado);

        var useCase = BuildUseCase(f);

        // 5ª tentativa com código errado → OtpTentativasExcedidasException
        await useCase.Invoking(u => u.ExecuteAsync(Input(codigo: "000000")))
            .Should().ThrowAsync<OtpTentativasExcedidasException>();
    }

    // ── Storefront não encontrado ────────────────────────────────────────────

    [Fact]
    public async Task ExecuteAsync_StorefrontInexistente_LancaStorefrontNaoEncontrado()
    {
        var f = BuildFakes();
        f.StorefrontRepository.GetBySlugAsync(SlugValido, Arg.Any<CancellationToken>())
            .Returns((StorefrontEntity?)null);

        var useCase = BuildUseCase(f);

        await useCase.Invoking(u => u.ExecuteAsync(Input()))
            .Should().ThrowAsync<StorefrontNaoEncontradoException>();
        await f.ClienteOtpRepository.DidNotReceive().GetAtivoPorTelefoneHashAsync(
            Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>());
    }

    // ── Fingerprint na session ───────────────────────────────────────────────

    [Fact]
    public async Task ExecuteAsync_HappyPath_SessionTemFingerprintCalculado()
    {
        var f = BuildFakes();
        ClienteSession? sessionCriada = null;
        f.ClienteSessionRepository
            .When(r => r.AddAsync(Arg.Any<ClienteSession>(), Arg.Any<CancellationToken>()))
            .Do(call => sessionCriada = call.Arg<ClienteSession>());

        var useCase = BuildUseCase(f);
        await useCase.ExecuteAsync(Input());

        sessionCriada.Should().NotBeNull();
        sessionCriada!.Fingerprint.Should().NotBeNullOrEmpty(
            "fingerprint deve ser calculado com UA + Accept-Language");
        sessionCriada.Fingerprint.Should().HaveLength(64);
    }

    [Fact]
    public async Task Otp_valido_reutiliza_cliente_do_ERP_sem_hash()
    {
        var f = BuildFakes();
        var cadastro = Cliente.Criar(f.EmpresaId, "Cliente canônico");
        cadastro.Telefone = TelefoneE164;
        f.CadastroRepository.FindByTelefoneAsync(f.EmpresaId, TelefoneE164).Returns(cadastro);

        await BuildUseCase(f).ExecuteAsync(Input());

        cadastro.TelefoneHash.Should().Be(ClienteOtp.CalcularTelefoneHash(TelefoneE164));
        await f.CadastroRepository.DidNotReceive().AddAsync(Arg.Any<Cliente>());
        await f.ClienteSessionRepository.Received(1).AddAsync(
            Arg.Is<ClienteSession>(s => s.ClienteId == cadastro.Id && s.EmpresaId == f.EmpresaId),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Otp_invalido_nao_procura_cadastro_pelo_telefone_alegado()
    {
        var f = BuildFakes();
        await BuildUseCase(f).Invoking(sut => sut.ExecuteAsync(Input(codigo: "000000")))
            .Should().ThrowAsync<OtpInvalidoException>();
        await f.CadastroRepository.DidNotReceive().FindByTelefoneAsync(Arg.Any<Guid>(), Arg.Any<string>());
        await f.CadastroRepository.DidNotReceive().AddAsync(Arg.Any<Cliente>());
    }

    [Fact]
    public async Task Cadastro_de_outro_tenant_nao_recebe_sessao()
    {
        var f = BuildFakes();
        f.ClienteRepository.GetByTelefoneHashAsync(Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Cliente.Criar(Guid.NewGuid(), "Outro tenant"));
        await BuildUseCase(f).Invoking(sut => sut.ExecuteAsync(Input())).Should().ThrowAsync<OtpInvalidoException>();
        await f.ClienteSessionRepository.DidNotReceive().AddAsync(Arg.Any<ClienteSession>(), Arg.Any<CancellationToken>());
    }

}
