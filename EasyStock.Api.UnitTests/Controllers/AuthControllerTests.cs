using EasyStock.Api.Controllers;
using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Services.Auth;
using EasyStock.Application.UseCases.AlterarSenha;
using EasyStock.Application.UseCases.AutenticarUsuario;
using EasyStock.Application.UseCases.Common;
using EasyStock.Application.UseCases.AtualizarUsuarioAtual;
using EasyStock.Application.UseCases.ConfirmEmail;
using EasyStock.Application.UseCases.EsqueciSenha;
using EasyStock.Application.UseCases.Logout;
using EasyStock.Application.UseCases.ObterUsuarioAtual;
using EasyStock.Application.UseCases.RefreshToken;
using EasyStock.Application.UseCases.ResetarSenha;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Enums;
using EasyStock.Domain.Exceptions;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace EasyStock.Api.UnitTests.Controllers;

public class AuthControllerTests
{
    private readonly IUsuarioRepository _usuarioRepository = Substitute.For<IUsuarioRepository>();
    private readonly IUnitOfWork _unitOfWork = Substitute.For<IUnitOfWork>();
    private readonly IRefreshTokenRepository _refreshTokenRepository = Substitute.For<IRefreshTokenRepository>();
    private readonly IAuditLogRepository _auditLogRepository = Substitute.For<IAuditLogRepository>();
    private readonly ILogger<AutenticarUsuarioUseCase> _autenticarLogger = Substitute.For<ILogger<AutenticarUsuarioUseCase>>();
    private readonly EasyStock.Api.Services.IJwtTokenService _mockJwtService = Substitute.For<EasyStock.Api.Services.IJwtTokenService>();
    private readonly IPasswordHasher _passwordHasher = Substitute.For<IPasswordHasher>();
    private readonly AutenticarUsuarioUseCase _autenticarUseCase;
    private readonly AuthController _controller;

    // N8: o esqueci a senha e o reset usam estes para o teste ver o que o controller monta e o que vai ao motor.
    private readonly IUsuarioRepository _acessoUsuarios = Substitute.For<IUsuarioRepository>();
    private readonly IResetTokenRepository _acessoTokens = Substitute.For<IResetTokenRepository>();
    private readonly EasyStock.Application.Ports.Output.Notifications.INotificadorService _notificador =
        Substitute.For<EasyStock.Application.Ports.Output.Notifications.INotificadorService>();
    private readonly ICacheService _cacheDoLimite = Substitute.For<ICacheService>();
    private readonly List<string> _payloadsEnfileirados = [];

    public AuthControllerTests()
    {
        var passwordHasher = _passwordHasher;
        // #1781: o banco aceita a reserva da tentativa de senha (a conta não está bloqueada).
        _usuarioRepository.ReservarTentativaDeSenhaAsync(Arg.Any<Guid>(), Arg.Any<DateTime>()).Returns(true);
        _autenticarUseCase = new AutenticarUsuarioUseCase(_usuarioRepository, _unitOfWork, passwordHasher, _autenticarLogger);

        _mockJwtService.GerarToken(Arg.Any<AutenticarUsuarioResult>()).Returns("mocked-jwt-token");
        _mockJwtService.GerarRefreshToken().Returns("mocked-refresh-token");
        _mockJwtService.ExpiresInSeconds.Returns(3600);

        _unitOfWork.CommitAsync().Returns(1);
        _unitOfWork.ExecuteInTransactionSemRetryAsync(Arg.Any<Func<CancellationToken, Task<Microsoft.AspNetCore.Mvc.IActionResult>>>(), Arg.Any<CancellationToken>())
            .Returns(c => c.Arg<Func<CancellationToken, Task<Microsoft.AspNetCore.Mvc.IActionResult>>>()(c.Arg<CancellationToken>()));

        var usuarioRepo2 = Substitute.For<IUsuarioRepository>();
        var unitOfWork2 = Substitute.For<IUnitOfWork>();
        var refreshTokenRepo2 = Substitute.For<IRefreshTokenRepository>();
        var auditLogRepo2 = Substitute.For<IAuditLogRepository>();
        var resetTokenRepo = Substitute.For<IResetTokenRepository>();
        var currentUser = Substitute.For<ICurrentUserAccessor>();

        var refreshTokenLogger = Substitute.For<ILogger<RefreshTokenUseCase>>();
        var logoutLogger = Substitute.For<ILogger<LogoutUseCase>>();
        var esqueciSenhaLogger = Substitute.For<ILogger<EsqueciSenhaUseCase>>();
        var resetarSenhaLogger = Substitute.For<ILogger<ResetarSenhaUseCase>>();
        var obterUsuarioAtualLogger = Substitute.For<ILogger<ObterUsuarioAtualUseCase>>();
        var atualizarUsuarioAtualLogger = Substitute.For<ILogger<AtualizarUsuarioAtualUseCase>>();
        var alterarSenhaLogger = Substitute.For<ILogger<AlterarSenhaUseCase>>();
        var jwtServiceApp = Substitute.For<EasyStock.Application.Ports.Output.IJwtTokenService>();

        var emailTokenRepo = _tokensDeEmail;
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Auth:LinkRedefinirSenha"] = "https://app.easystok.com.br/auth/redefinir-senha?token={0}",
            })
            .Build();
        var refreshTokenUseCase = new RefreshTokenUseCase(refreshTokenRepo2, usuarioRepo2, auditLogRepo2, jwtServiceApp, unitOfWork2, refreshTokenLogger);
        var revogadorSessoes = new RevogadorSessoes(
            usuarioRepo2, refreshTokenRepo2, Substitute.For<ICacheService>(), TimeProvider.System, Substitute.For<ILogger<RevogadorSessoes>>());
        var logoutUseCase = new LogoutUseCase(refreshTokenRepo2, usuarioRepo2, revogadorSessoes, auditLogRepo2, unitOfWork2, logoutLogger);

        // N8: pedido e reset de acesso sobre os substitutos de campo (o teste le o que foi gravado e enfileirado).
        var empresaDoEvento = new EmpresaDoEventoAnonimo(
            Substitute.For<IEmpresaPadraoResolver>(), Substitute.For<ITenantContextAccessor>(),
            Substitute.For<ILogger<EmpresaDoEventoAnonimo>>());
        _acessoTokens.ContarPedidosAsync(Arg.Any<Guid>(), Arg.Any<DateTime>()).Returns(new ContagemPedidosReset(0, 0, null));
        _notificador.EnfileirarEventoAsync(
                Arg.Any<EasyStock.Domain.Enums.Notifications.TipoEventoNotificacao>(), Arg.Any<Guid>(), Arg.Any<string>(),
                Arg.Any<Guid?>(), Arg.Any<CancellationToken>(), Arg.Any<string?>())
            .Returns(call => { _payloadsEnfileirados.Add(call.ArgAt<string>(2)); return Task.FromResult(Guid.NewGuid()); });
        var limite = new LimitePedidosAcesso(_cacheDoLimite);
        var esqueciSenhaUseCase = new EsqueciSenhaUseCase(
            _acessoUsuarios, _acessoTokens, auditLogRepo2,
            Substitute.For<EasyStock.Application.Ports.Output.Notifications.IConsentimentoRepository>(),
            _notificador, empresaDoEvento, limite,
            new ConvitesDeAcesso(
                _acessoTokens, _notificador,
                Substitute.For<EasyStock.Application.Ports.Output.Notifications.IConsentimentoRepository>(),
                Substitute.For<IEmpresaRepository>(), config, TimeProvider.System, Substitute.For<ILogger<ConvitesDeAcesso>>()),
            unitOfWork2, config, TimeProvider.System, esqueciSenhaLogger);
        var concluidor = new ConcluidorDeReset(
            usuarioRepo2, _acessoTokens, auditLogRepo2, revogadorSessoes, _notificador, empresaDoEvento, passwordHasher,
            TimeProvider.System, Substitute.For<ILogger<ConcluidorDeReset>>());
        var resetarSenhaUseCase = new ResetarSenhaUseCase(
            _acessoTokens, usuarioRepo2, concluidor, limite, unitOfWork2, TimeProvider.System, resetarSenhaLogger);
        var resetarSenhaPorCodigoUseCase = new ResetarSenhaPorCodigoUseCase(
            _acessoTokens, usuarioRepo2, concluidor, limite, unitOfWork2, TimeProvider.System,
            Substitute.For<ILogger<ResetarSenhaPorCodigoUseCase>>());
        var obterUsuarioAtualUseCase = new ObterUsuarioAtualUseCase(usuarioRepo2, currentUser, obterUsuarioAtualLogger);
        var trocaDeContato = new TrocaDeContatoService(
            usuarioRepo2, emailTokenRepo, Substitute.For<EasyStock.Application.Ports.Output.Notifications.INotificadorService>(),
            Substitute.For<IEmpresaPadraoResolver>(), Substitute.For<ITenantContextAccessor>(), currentUser, passwordHasher,
            unitOfWork2, config, TimeProvider.System, Substitute.For<ILogger<TrocaDeContatoService>>());
        var atualizarUsuarioAtualUseCase = new AtualizarUsuarioAtualUseCase(usuarioRepo2, currentUser, unitOfWork2, trocaDeContato, atualizarUsuarioAtualLogger);
        var alterarSenhaUseCase = new AlterarSenhaUseCase(usuarioRepo2, currentUser, revogadorSessoes, Substitute.For<IResetTokenRepository>(), unitOfWork2, passwordHasher, alterarSenhaLogger);
        var confirmEmailLogger = Substitute.For<ILogger<ConfirmEmailUseCase>>();
        var confirmEmailUseCase = new ConfirmEmailUseCase(emailTokenRepo, usuarioRepo2, auditLogRepo2, revogadorSessoes, unitOfWork2, confirmEmailLogger);

        var exportarLogger = Substitute.For<ILogger<EasyStock.Application.UseCases.ExportarMeusDados.ExportarMeusDadosUseCase>>();
        var anonimizarLogger = Substitute.For<ILogger<EasyStock.Application.UseCases.AnonimizarMeusDados.AnonimizarMeusDadosUseCase>>();
        var usuarioEmpresaRepo = Substitute.For<IUsuarioEmpresaRepository>();
        var exportarUseCase = new EasyStock.Application.UseCases.ExportarMeusDados.ExportarMeusDadosUseCase(usuarioRepo2, usuarioEmpresaRepo, refreshTokenRepo2, Substitute.For<EasyStock.Application.Ports.Output.Notifications.IConsentimentoRepository>(), Substitute.For<EasyStock.Application.Ports.Output.Notifications.IPreferenciaNotificacaoRepository>(), currentUser, exportarLogger);
        var anonimizarUseCase = new EasyStock.Application.UseCases.AnonimizarMeusDados.AnonimizarMeusDadosUseCase(usuarioRepo2, refreshTokenRepo2, resetTokenRepo, emailTokenRepo, Substitute.For<EasyStock.Application.Ports.Output.Notifications.IConsentimentoRepository>(), Substitute.For<EasyStock.Application.Ports.Output.Notifications.IPreferenciaNotificacaoRepository>(), new HierarquiaDeUsuarios(usuarioRepo2, usuarioEmpresaRepo, currentUser, auditLogRepo2, unitOfWork2, Substitute.For<ILogger<HierarquiaDeUsuarios>>()), currentUser, unitOfWork2, anonimizarLogger);

        var listarEmpresasLogger = Substitute.For<ILogger<ListarEmpresasParaLoginUseCase>>();
        var listarEmpresasUseCase = new ListarEmpresasParaLoginUseCase(
            Substitute.For<IUsuarioRepository>(),
            Substitute.For<IPasswordHasher>(),
            listarEmpresasLogger);

        _controller = new AuthController(
            _autenticarUseCase,
            listarEmpresasUseCase,
            _mockJwtService,
            _refreshTokenRepository,
            _auditLogRepository,
            _unitOfWork,
            refreshTokenUseCase,
            logoutUseCase,
            esqueciSenhaUseCase,
            resetarSenhaUseCase,
            resetarSenhaPorCodigoUseCase,
            confirmEmailUseCase,
            obterUsuarioAtualUseCase,
            atualizarUsuarioAtualUseCase,
            alterarSenhaUseCase,
            exportarUseCase,
            anonimizarUseCase);
    }

    [Fact]
    public async Task Login_DevePropagar_CredenciaisInvalidasException_QuandoLoginFalha()
    {
        // Arrange
        _usuarioRepository.GetByEmailAsync(Arg.Any<string>()).Returns((Usuario?)null);

        var request = new LoginRequest("invalido@teste.com", "senhaErrada", null);

        // Act
        Func<Task> act = async () => await _controller.Login(request);

        // Assert
        await act.Should().ThrowAsync<CredenciaisInvalidasException>();
    }

    [Fact]
    public async Task GoogleNativo_NaoRevogaRefreshDoPc_EVinculaAparelhoAEmpresaEscolhida()
    {
        var empresa = Guid.NewGuid();
        var usuario = Usuario.Criar("Ana", "ana@casadababa.com", "hash");
        usuario.Empresas.Add(new UsuarioEmpresa { UsuarioId = usuario.Id, EmpresaId = Guid.NewGuid(), Ativo = true });
        usuario.Empresas.Add(new UsuarioEmpresa { UsuarioId = usuario.Id, EmpresaId = empresa, Ativo = true });
        _usuarioRepository.GetByEmailAsync(usuario.Email).Returns(usuario);
        var google = Substitute.For<EasyStock.Application.Ports.Output.Auth.IGoogleIdTokenValidator>();
        google.ClientId.Returns("client-id-da-prova");
        google.ValidarAsync("id-token-da-prova", Arg.Any<CancellationToken>())
            .Returns(new EasyStock.Application.Ports.Output.Auth.IdentidadeGoogle(usuario.Email, true));
        var identificar = new IdentificarUsuarioGoogleUseCase(google, _usuarioRepository, null!, _unitOfWork, TimeProvider.System);
        var resolver = Substitute.For<IEmpresaPadraoResolver>();
        _controller.ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext { HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext() };
        var request = System.Text.Json.JsonSerializer.Deserialize<LoginGoogleRequest>(
            System.Text.Json.JsonSerializer.Serialize(new { idToken = "id-token-da-prova", empresaId = empresa, dispositivoId = "android-prova-2184" }),
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;

        await _controller.LoginGoogle(request, google, identificar, resolver, CancellationToken.None);

        await _refreshTokenRepository.DidNotReceive().RevogarSessoesAtivasAsync(usuario.Id, Arg.Any<DateTime>());
        await _refreshTokenRepository.Received(1).TravarDispositivoAsync("android-prova-2184");
        var resultado = _mockJwtService.ReceivedCalls().Single(c => c.GetMethodInfo().Name == "GerarToken").GetArguments()[0]!;
        var claims = System.Text.Json.JsonSerializer.SerializeToElement(resultado);
        claims.GetProperty("EmpresaId").GetGuid().Should().Be(empresa);
        claims.GetProperty("DispositivoId").GetString().Should().Be("android-prova-2184");
        claims.GetProperty("SessaoId").GetGuid().Should().NotBeEmpty();
        await _controller.LoginGoogle(request, google, identificar, resolver, CancellationToken.None);
        var familias = _mockJwtService.ReceivedCalls().Where(c => c.GetMethodInfo().Name == "GerarToken")
            .Select(c => ((AutenticarUsuarioResult)c.GetArguments()[0]!).SessaoId).ToArray();
        familias.Should().OnlyHaveUniqueItems("cada login explícito cria sua família para não ser encerrado por um logout offline anterior");
        await _refreshTokenRepository.DidNotReceive().RevogarSessoesWebAsync(usuario.Id, Arg.Any<DateTime>());
    }

    [Fact]
    public async Task LoginWeb_RevogaSomenteOutrosRefreshWeb_SemDerrubarSessaoNativa()
    {
        // #1352: logar em outro aparelho revoga só o refresh dos outros; o JWT deles segue valendo, então o
        // carimbo de sessão não pode mudar no login (logar o tablet derrubaria o balcão).
        var usuario = Usuario.Criar("Ana", "ana@casadababa.com", "hash");
        // Sem vínculo ativo o login é recusado (#1541).
        usuario.Empresas.Add(new UsuarioEmpresa { UsuarioId = usuario.Id, EmpresaId = Guid.NewGuid(), Ativo = true });
        _usuarioRepository.GetByEmailAsync(usuario.Email).Returns(usuario);
        _passwordHasher.Verify("Senha@12345", "hash").Returns(true);
        _controller.ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext { HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext() };

        await _controller.Login(new LoginRequest(usuario.Email, "Senha@12345", null));

        await _refreshTokenRepository.Received(1).RevogarSessoesWebAsync(usuario.Id, Arg.Any<DateTime>());
        await _refreshTokenRepository.DidNotReceive().RevogarSessoesAtivasAsync(usuario.Id, Arg.Any<DateTime>());
        await _usuarioRepository.DidNotReceiveWithAnyArgs().AtualizarSessoesValidasDesdeAsync(default, default);
        usuario.SessoesValidasDesde.Should().BeNull();
    }

    [Theory]
    [InlineData(NivelAcesso.Admin, Modulo.Producao, true, true, false, false)]
    [InlineData(NivelAcesso.Gerente, Modulo.Producao, true, true, false, false)]
    [InlineData(NivelAcesso.SuperAdmin, Modulo.Producao, true, true, false, false)]
    [InlineData(NivelAcesso.Operador, Modulo.Producao, true, false, false, false)]
    [InlineData(NivelAcesso.Visualizador, Modulo.Producao, true, false, false, false)]
    [InlineData(NivelAcesso.Admin, Modulo.Producao, false, false, false, false)]
    [InlineData(NivelAcesso.Gerente, Modulo.Caixa, true, false, true, false)]
    [InlineData(NivelAcesso.Operador, Modulo.Caixa, true, false, false, false)]
    [InlineData(NivelAcesso.Gerente, Modulo.Cardapio, true, false, false, true)]
    [InlineData(NivelAcesso.Operador, Modulo.Cardapio, true, false, false, false)]
    [InlineData(NivelAcesso.Admin, Modulo.Atendimento, true, false, false, false)]
    [InlineData(NivelAcesso.SuperAdmin, Modulo.Atendimento, true, false, false, false)]
    [InlineData(NivelAcesso.Gerente, Modulo.Atendimento, true, false, false, false)]
    [InlineData(NivelAcesso.Operador, Modulo.Atendimento, true, false, false, false)]
    [InlineData(NivelAcesso.Admin, Modulo.Atendimento, false, false, false, false)]
    [InlineData(NivelAcesso.Visualizador, Modulo.Atendimento, true, false, false, false)]
    [InlineData(NivelAcesso.Operador, Modulo.Cadastros, true, false, false, false)]
    public void CapacidadesDeEdicaoExigemNivelEmpresaEModulo(
        NivelAcesso nivel, Modulo modulo, bool comEmpresa, bool producao, bool caixa, bool cardapio)
    {
        UsarContextoHttp();
        _controller.HttpContext.User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
        [
            new("nivel", nivel.ToString()),
            new("empresaId", (comEmpresa ? Guid.NewGuid() : Guid.Empty).ToString()),
            new("permissao", EasyStock.Domain.Services.AcessoModulos.PermissaoDe(modulo).ToString()),
            new("permissoesExplicitas", "true")
        ], "test"));
        var usuario = new EasyStock.Api.Services.CurrentUserAccessor(
            new Microsoft.AspNetCore.Http.HttpContextAccessor { HttpContext = _controller.HttpContext });

        var resposta = (Microsoft.AspNetCore.Mvc.OkObjectResult)_controller.GetModulos(usuario);
        var acoes = System.Text.Json.JsonSerializer.SerializeToElement(resposta.Value,
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)).GetProperty("data").GetProperty("acoes");

        acoes.GetProperty("editarProducao").GetBoolean().Should().Be(producao);
        acoes.GetProperty("gerenciarCaixa").GetBoolean().Should().Be(caixa);
        acoes.GetProperty("editarCardapio").GetBoolean().Should().Be(cardapio);
        acoes.GetProperty("editarAtendimento").GetBoolean().Should().Be(
            comEmpresa && modulo == Modulo.Atendimento && nivel is NivelAcesso.Admin or NivelAcesso.SuperAdmin);
        acoes.GetProperty("controlarLoja").GetBoolean().Should().Be(
            comEmpresa && modulo == Modulo.Atendimento && nivel is NivelAcesso.Admin or NivelAcesso.SuperAdmin or NivelAcesso.Gerente);
        acoes.GetProperty("cancelarPedidoPago").GetBoolean().Should().Be(
            comEmpresa && modulo == Modulo.Atendimento && nivel is NivelAcesso.Admin or NivelAcesso.SuperAdmin or NivelAcesso.Gerente);
        acoes.GetProperty("devolverPagamentoManual").GetBoolean().Should().Be(
            comEmpresa && modulo == Modulo.Atendimento && nivel is NivelAcesso.Admin or NivelAcesso.SuperAdmin or NivelAcesso.Gerente);
        // #2478: a tela Pedidos de Cadastros lê `GET api/pedidos`, que pede policy Operador, módulo Atendimento e empresa.
        // Cadastros entra pela mesma permissão de Atendimento (AcessoModulos), então quem abre Cadastros lê pedidos.
        acoes.GetProperty("verPedidos").GetBoolean().Should().Be(
            comEmpresa && modulo is Modulo.Atendimento or Modulo.Cadastros && nivel is not NivelAcesso.Visualizador);
    }

    // #2813: `GET api/mobile/legacy-import/fechamentos` é da policy Gerente, exige empresa e não tem módulo. A tela do Console
    // deve aparecer para quem a rota aceita, mesmo com permissões explícitas que deixam o Atendimento de fora.
    [Theory]
    [InlineData(NivelAcesso.SuperAdmin, true, true)]
    [InlineData(NivelAcesso.Admin, true, true)]
    [InlineData(NivelAcesso.Gerente, true, true)]
    [InlineData(NivelAcesso.Operador, true, false)]
    [InlineData(NivelAcesso.Visualizador, true, false)]
    [InlineData(NivelAcesso.Gerente, false, false)]
    public void VerFechamentosLegadosSegueARotaGerenteComEmpresaSemDependerDeModulo(NivelAcesso nivel, bool comEmpresa, bool esperado)
    {
        UsarContextoHttp();
        _controller.HttpContext.User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
        [
            new("nivel", nivel.ToString()),
            new("empresaId", (comEmpresa ? Guid.NewGuid() : Guid.Empty).ToString()),
            new("permissao", EasyStock.Domain.Services.AcessoModulos.PermissaoDe(Modulo.Caixa).ToString()),
            new("permissoesExplicitas", "true")
        ], "test"));
        var usuario = new EasyStock.Api.Services.CurrentUserAccessor(
            new Microsoft.AspNetCore.Http.HttpContextAccessor { HttpContext = _controller.HttpContext });

        var resposta = (Microsoft.AspNetCore.Mvc.OkObjectResult)_controller.GetModulos(usuario);
        var acoes = System.Text.Json.JsonSerializer.SerializeToElement(resposta.Value,
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)).GetProperty("data").GetProperty("acoes");

        acoes.GetProperty("verFechamentosLegados").GetBoolean().Should().Be(esperado);
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    public void ReabrirExigeModuloEPermissaoDeAtender(bool modulo, bool atender, bool esperado)
    {
        UsarContextoHttp();
        var usuario = NSubstitute.Substitute.For<EasyStock.Application.Ports.Output.ICurrentUserAccessor>();
        usuario.EmpresaId.Returns(Guid.NewGuid());
        usuario.TemPermissao(EasyStock.Domain.Services.AcessoModulos.PermissaoDe(Modulo.Atendimento)).Returns(modulo);
        usuario.TemPermissao(Permissao.AtenderConversas).Returns(atender);
        var resposta = (Microsoft.AspNetCore.Mvc.OkObjectResult)_controller.GetModulos(usuario);
        var acoes = System.Text.Json.JsonSerializer.SerializeToElement(resposta.Value,
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)).GetProperty("data").GetProperty("acoes");
        acoes.GetProperty("reabrirConversa").GetBoolean().Should().Be(esperado);
        // Revisão da #2874: o "Novo pedido" só aparece para quem a rota `do-cliente` (policy Atendendo) aceita.
        acoes.GetProperty("atenderConversas").GetBoolean().Should().Be(esperado);
    }

    // #1921 / #1940 (frente C da #1889): o console da atendente pedia desacertos, integrações e o
    // cadastro de entrega e recebia 403. A matriz diz quem pode, com a mesma regra das rotas.
    // #1974: a rota de desacertos também exige o módulo dela (ModulosConvention); o Operador tem a
    // permissão de estoque pelo nível, mas não o módulo Produção, e recebia 403 com a chave em true.
    [Theory]
    [InlineData(NivelAcesso.SuperAdmin, true, true, true)]
    [InlineData(NivelAcesso.Admin, false, true, true)]
    [InlineData(NivelAcesso.Gerente, true, true, false)]
    [InlineData(NivelAcesso.Operador, false, true, false)]
    [InlineData(NivelAcesso.Operador, true, true, false)]
    [InlineData(NivelAcesso.Operador, true, false, false)]
    public void LeiturasDeEstoqueIntegracoesEEntregaSeguemAsRegrasDasRotas(NivelAcesso nivel, bool estoque, bool moduloDaRota, bool administrador)
    {
        UsarContextoHttp();
        var usuario = NSubstitute.Substitute.For<EasyStock.Application.Ports.Output.ICurrentUserAccessor>();
        usuario.EmpresaId.Returns(Guid.NewGuid());
        usuario.Nivel.Returns(nivel);
        usuario.TemPermissao(Permissao.GerenciarEstoque).Returns(estoque);
        usuario.TemPermissao(EasyStock.Domain.Services.AcessoModulos.PermissaoDe(Modulo.Producao)).Returns(moduloDaRota);
        var resposta = (Microsoft.AspNetCore.Mvc.OkObjectResult)_controller.GetModulos(usuario);
        var acoes = System.Text.Json.JsonSerializer.SerializeToElement(resposta.Value,
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)).GetProperty("data").GetProperty("acoes");
        acoes.GetProperty("verDesacertosEstoque").GetBoolean().Should().Be(estoque && moduloDaRota);
        acoes.GetProperty("verIntegracoes").GetBoolean().Should().Be(administrador);
        acoes.GetProperty("ajustarEntrega").GetBoolean().Should().Be(administrador);
    }

    // #1992 (#1265-11): respostas prontas e mensagens programadas só Gerente e dona editam. A matriz diz o
    // mesmo que as rotas (policy Gerente e AtenderConversas) para o console esconder a edição da atendente.
    [Theory]
    [InlineData(NivelAcesso.SuperAdmin, true, true, true)]
    [InlineData(NivelAcesso.Admin, true, true, true)]
    [InlineData(NivelAcesso.Gerente, true, true, true)]
    [InlineData(NivelAcesso.Operador, true, true, false)]
    [InlineData(NivelAcesso.Gerente, false, true, false)]
    [InlineData(NivelAcesso.Gerente, true, false, false)]
    public void EditarRespostasExigeGerenteModuloEPermissaoDeAtender(NivelAcesso nivel, bool modulo, bool atender, bool esperado)
    {
        UsarContextoHttp();
        var usuario = NSubstitute.Substitute.For<EasyStock.Application.Ports.Output.ICurrentUserAccessor>();
        usuario.EmpresaId.Returns(Guid.NewGuid());
        usuario.Nivel.Returns(nivel);
        usuario.TemPermissao(EasyStock.Domain.Services.AcessoModulos.PermissaoDe(Modulo.Atendimento)).Returns(modulo);
        usuario.TemPermissao(Permissao.AtenderConversas).Returns(atender);
        var resposta = (Microsoft.AspNetCore.Mvc.OkObjectResult)_controller.GetModulos(usuario);
        var acoes = System.Text.Json.JsonSerializer.SerializeToElement(resposta.Value,
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)).GetProperty("data").GetProperty("acoes");
        acoes.GetProperty("editarRespostas").GetBoolean().Should().Be(esperado);
    }

    // #2070: o assistente de primeiros passos é de quem configura a loja: nível Admin ou suporte, empresa no token e
    // módulo Configurações liberado. Sem ler banco, como as demais ações.
    [Theory]
    [InlineData(NivelAcesso.SuperAdmin, true, true, true)]
    [InlineData(NivelAcesso.Admin, true, true, true)]
    [InlineData(NivelAcesso.Gerente, true, true, false)]
    [InlineData(NivelAcesso.Operador, true, true, false)]
    [InlineData(NivelAcesso.Admin, false, true, false)]
    [InlineData(NivelAcesso.Admin, true, false, false)]
    [InlineData(NivelAcesso.SuperAdmin, false, true, false)]
    public void ConfigurarLojaExigeAdminEmpresaEModuloConfiguracoes(NivelAcesso nivel, bool comEmpresa, bool modulo, bool esperado)
    {
        UsarContextoHttp();
        var usuario = NSubstitute.Substitute.For<EasyStock.Application.Ports.Output.ICurrentUserAccessor>();
        usuario.EmpresaId.Returns(comEmpresa ? Guid.NewGuid() : Guid.Empty);
        usuario.Nivel.Returns(nivel);
        usuario.TemPermissao(EasyStock.Domain.Services.AcessoModulos.PermissaoDe(Modulo.Configuracoes)).Returns(modulo);
        var resposta = (Microsoft.AspNetCore.Mvc.OkObjectResult)_controller.GetModulos(usuario);
        var acoes = System.Text.Json.JsonSerializer.SerializeToElement(resposta.Value,
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)).GetProperty("data").GetProperty("acoes");
        acoes.GetProperty("configurarLoja").GetBoolean().Should().Be(esperado);
    }

    // #2070: o `disponivel` de cada passo da configuração inicial é a mesma regra da ação que a rota do passo exige.
    // Esta guarda pega a regra que mudar só de um lado.
    private static readonly (string Passo, string Acao)[] PassosComAcao =
    [
        ("horarios", "editarAtendimento"), ("atendimento", "editarAtendimento"), ("agente", "editarAtendimento"),
        ("cardapio", "editarCardapio"), ("producao", "editarProducao"), ("respostas", "editarRespostas"),
        ("janelas", "ajustarEntrega"), ("frete", "ajustarEntrega"),
        ("site-e-impressos", "configurarLoja"), ("equipe", "configurarLoja"), ("dados-da-loja", "configurarLoja"),
        ("estoque", "configurarLoja"),
    ];

    public static TheoryData<NivelAcesso, Modulo?, bool, bool> AcessosDosPassos()
    {
        var dados = new TheoryData<NivelAcesso, Modulo?, bool, bool>();
        Modulo?[] negados = [null, Modulo.Atendimento, Modulo.Cardapio, Modulo.Producao, Modulo.Configuracoes, Modulo.Entregas];
        foreach (var nivel in new[] { NivelAcesso.SuperAdmin, NivelAcesso.Admin, NivelAcesso.Gerente, NivelAcesso.Operador })
            foreach (var negado in negados)
                foreach (var atender in new[] { true, false })
                    foreach (var comEmpresa in new[] { true, false })
                        dados.Add(nivel, negado, atender, comEmpresa);
        return dados;
    }

    [Theory]
    [MemberData(nameof(AcessosDosPassos))]
    public void DisponivelDosPassosDaConfiguracaoInicialSegueAsAcoes(NivelAcesso nivel, Modulo? negado, bool atender, bool comEmpresa)
    {
        UsarContextoHttp();
        var usuario = NSubstitute.Substitute.For<EasyStock.Application.Ports.Output.ICurrentUserAccessor>();
        usuario.EmpresaId.Returns(comEmpresa ? Guid.NewGuid() : Guid.Empty);
        usuario.Nivel.Returns(nivel);
        usuario.TemPermissao(Arg.Any<Permissao>()).Returns(c => (Permissao)c[0] switch
        {
            Permissao.AtenderConversas => atender,
            var p when negado is { } m && p == EasyStock.Domain.Services.AcessoModulos.PermissaoDe(m) => false,
            _ => true
        });
        var resposta = (Microsoft.AspNetCore.Mvc.OkObjectResult)_controller.GetModulos(usuario);
        var dados = System.Text.Json.JsonSerializer.SerializeToElement(resposta.Value,
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)).GetProperty("data");
        var acoes = dados.GetProperty("acoes");

        foreach (var (passo, acao) in PassosComAcao)
            EasyStock.Application.UseCases.PrimeirosPassos.DisponibilidadeDosPassos.Avaliar(passo, usuario).Disponivel
                .Should().Be(acoes.GetProperty(acao).GetBoolean(), $"o passo {passo} segue a ação {acao}");
        var entregas = dados.GetProperty("modulos").EnumerateArray().Single(m => m.GetProperty("id").GetString() == "entregas");
        EasyStock.Application.UseCases.PrimeirosPassos.DisponibilidadeDosPassos.Avaliar("entregadores", usuario).Disponivel
            .Should().Be(entregas.GetProperty("liberado").GetBoolean(), "entregadores segue o módulo Entregas da rota");
    }

    // ── N8: esqueci a senha ───────────────────────────────────────────────────────────────────
    [Theory]
    [InlineData(true, true, true)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    public void FinanceiroExigeModuloECapacidadeEspecifica(bool modulo, bool capacidade, bool esperado)
    {
        UsarContextoHttp();
        var usuario = NSubstitute.Substitute.For<EasyStock.Application.Ports.Output.ICurrentUserAccessor>();
        usuario.EmpresaId.Returns(Guid.NewGuid());
        usuario.TemPermissao(EasyStock.Domain.Services.AcessoModulos.PermissaoDe(Modulo.Caixa)).Returns(modulo);
        var capacidades = new Dictionary<string, Permissao>
        {
            ["visualizarContasPagar"] = Permissao.VisualizarContasAPagar,
            ["visualizarContasReceber"] = Permissao.VisualizarContasAReceber,
            ["gerenciarContasPagar"] = Permissao.GerenciarContasAPagar,
            ["gerenciarContasReceber"] = Permissao.GerenciarContasAReceber,
            ["gerenciarCategoriasFinanceiras"] = Permissao.GerenciarCategoriasFinanceiras,
            ["gerenciarCentrosCusto"] = Permissao.GerenciarCentrosCusto
        };
        foreach (var permissao in capacidades.Values) usuario.TemPermissao(permissao).Returns(capacidade);
        var resposta = (Microsoft.AspNetCore.Mvc.OkObjectResult)_controller.GetModulos(usuario);
        var acoes = System.Text.Json.JsonSerializer.SerializeToElement(resposta.Value,
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)).GetProperty("data").GetProperty("acoes");
        foreach (var nome in capacidades.Keys) acoes.GetProperty(nome).GetBoolean().Should().Be(esperado);
    }


    private void UsarContextoHttp(string ip = "203.0.113.7")
    {
        var http = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        http.Connection.RemoteIpAddress = System.Net.IPAddress.Parse(ip);
        http.Request.Headers.UserAgent = "TesteNavegador/1.0";
        _controller.ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext { HttpContext = http };
    }

    private Usuario UsuarioDoAcesso(string email = "ana@casadababa.com")
    {
        var usuario = Usuario.Criar("Ana", email, "hash");
        usuario.Empresas.Add(new UsuarioEmpresa { UsuarioId = usuario.Id, EmpresaId = Guid.NewGuid(), Ativo = true });
        _acessoUsuarios.GetByEmailAsync(usuario.Email).Returns(usuario);
        return usuario;
    }

    [Fact]
    public async Task ForgotPasswordDevolve202ComMesmoCorpo()
    {
        UsarContextoHttp();
        var existente = UsuarioDoAcesso();
        _acessoUsuarios.GetByEmailAsync("ninguem@casadababa.com").Returns((Usuario?)null);

        var comConta = await _controller.ForgotPassword(new EsqueciSenhaRequest(existente.Email)) as Microsoft.AspNetCore.Mvc.ObjectResult;
        var semConta = await _controller.ForgotPassword(new EsqueciSenhaRequest("ninguem@casadababa.com")) as Microsoft.AspNetCore.Mvc.ObjectResult;

        comConta!.StatusCode.Should().Be(202);
        semConta!.StatusCode.Should().Be(202);
        System.Text.Json.JsonSerializer.Serialize(comConta.Value).Should().Be(System.Text.Json.JsonSerializer.Serialize(semConta.Value));
    }

    [Fact]
    public async Task ForgotPasswordIgnoraBaseUrlDoCorpo()
    {
        UsarContextoHttp();
        var usuario = UsuarioDoAcesso();
        var corpo = System.Text.Json.JsonSerializer.Deserialize<EsqueciSenhaRequest>(
            "{\"email\":\"" + usuario.Email + "\",\"baseUrl\":\"https://evil.example\"}",
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;

        await _controller.ForgotPassword(corpo);

        _payloadsEnfileirados.Should().ContainSingle().Which.Should()
            .Contain("https://app.easystok.com.br/auth/redefinir-senha?token=").And.NotContain("evil.example");
    }

    [Fact]
    public async Task ForgotPasswordGravaOIpEOAgenteDaConexao()
    {
        UsarContextoHttp(ip: "198.51.100.77");
        var usuario = UsuarioDoAcesso();

        await _controller.ForgotPassword(new EsqueciSenhaRequest(usuario.Email));

        await _acessoTokens.Received().AddAsync(Arg.Is<ResetToken>(t => t.IpCriacao == "198.51.100.77" && t.UserAgent == "TesteNavegador/1.0"));
    }

    private readonly IEmailConfirmationTokenRepository _tokensDeEmail = Substitute.For<IEmailConfirmationTokenRepository>();

    // #3761 seguranca-4: o token de confirmar e-mail vem no corpo; a query segue valendo para os links ja enviados.
    [Theory]
    [InlineData("do-corpo", null, "do-corpo")]
    [InlineData(null, "da-query", "da-query")]
    [InlineData("do-corpo", "da-query", "do-corpo")]
    [InlineData("", "da-query", "da-query")]
    [InlineData("  ", "da-query", "da-query")]
    public async Task ConfirmarEmailLeOTokenDoCorpoOuDaQueryString(string? corpo, string? query, string esperado)
    {
        var resposta = await _controller.ConfirmarEmail(query, corpo is null ? null : new ConfirmEmailCommand(corpo));

        await _tokensDeEmail.Received(1).GetByTokenAsync(esperado);
        resposta.Should().BeOfType<Microsoft.AspNetCore.Mvc.BadRequestObjectResult>("o repositório não achou o token: o fluxo chegou ao caso de uso");
    }

    [Fact]
    public async Task ConfirmarEmailSemTokenNenhumRespondeOErroQueJaExistia()
    {
        var resposta = await _controller.ConfirmarEmail(null, null);

        await _tokensDeEmail.Received(1).GetByTokenAsync(string.Empty);
        resposta.Should().BeOfType<Microsoft.AspNetCore.Mvc.BadRequestObjectResult>();
    }

    private void EstourarLimiteDeIp() =>
        _cacheDoLimite.GetAsync<LimitePedidosAcesso.ContadorDaJanela>(Arg.Any<string>()).Returns(
            new LimitePedidosAcesso.ContadorDaJanela(LimitePedidosAcesso.PedidosPorJanela, DateTimeOffset.UtcNow.AddMinutes(10)));

    [Fact]
    public async Task ResetPasswordCodeMapeiaLimiteParaQuatrocentosEVinteENove()
    {
        UsarContextoHttp();
        EstourarLimiteDeIp();

        var resposta = await _controller.ResetPasswordCode(new ResetarSenhaPorCodigoRequest("ana@casadababa.com", "123456", "Nova@Senha123"))
            as Microsoft.AspNetCore.Mvc.ObjectResult;

        resposta!.StatusCode.Should().Be(429);
        _controller.Response.Headers["Retry-After"].ToString().Should().Be("900");
    }

    [Fact]
    public async Task ForgotPasswordMapeiaLimiteDeIpParaQuatrocentosEVinteENove()
    {
        UsarContextoHttp();
        EstourarLimiteDeIp();

        var resposta = await _controller.ForgotPassword(new EsqueciSenhaRequest("ana@casadababa.com")) as Microsoft.AspNetCore.Mvc.ObjectResult;

        resposta!.StatusCode.Should().Be(429);
    }

    [Fact]
    public void ConfigGoogleSemClientIdResponde200DesabilitadoEmVezDe404()
    {
        // #1874: o console pergunta a cada carga; com o Google desligado o 404 virava erro no log do navegador.
        var google = Substitute.For<EasyStock.Application.Ports.Output.Auth.IGoogleIdTokenValidator>();
        google.ClientId.Returns((string?)null);

        var resposta = _controller.ConfigGoogle(google, ConfiguracaoComSessaoNativa("true"));

        var ok = resposta.Should().BeOfType<Microsoft.AspNetCore.Mvc.OkObjectResult>().Subject;
        var dados = DadosDaResposta(ok);
        dados.GetProperty("habilitado").GetBoolean().Should().BeFalse();
        dados.GetProperty("sessaoNativaHabilitada").GetBoolean().Should().BeTrue();
        (dados.TryGetProperty("clientId", out var clientId) ? clientId.ValueKind : System.Text.Json.JsonValueKind.Null)
            .Should().Be(System.Text.Json.JsonValueKind.Null);
    }

    [Fact]
    public void ConfigGoogleComClientIdDevolveOClientIdHabilitado()
    {
        var google = Substitute.For<EasyStock.Application.Ports.Output.Auth.IGoogleIdTokenValidator>();
        google.ClientId.Returns("cliente-123.apps.googleusercontent.com");

        var resposta = _controller.ConfigGoogle(google, ConfiguracaoComSessaoNativa("true"));

        var ok = resposta.Should().BeOfType<Microsoft.AspNetCore.Mvc.OkObjectResult>().Subject;
        var dados = DadosDaResposta(ok);
        dados.GetProperty("habilitado").GetBoolean().Should().BeTrue();
        dados.GetProperty("sessaoNativaHabilitada").GetBoolean().Should().BeTrue();
        dados.GetProperty("clientId").GetString().Should().Be("cliente-123.apps.googleusercontent.com");
    }

    [Fact]
    public void ConfigGoogleComChaveSessaoNativaFalsaAnunciaDesligada()
    {
        // #2184: o deploy liga a sessão nativa; Auth__SessaoNativaHabilitada=false desliga sem novo deploy de código.
        var google = Substitute.For<EasyStock.Application.Ports.Output.Auth.IGoogleIdTokenValidator>();
        google.ClientId.Returns("cliente-123.apps.googleusercontent.com");

        var resposta = _controller.ConfigGoogle(google, ConfiguracaoComSessaoNativa("false"));

        var ok = resposta.Should().BeOfType<Microsoft.AspNetCore.Mvc.OkObjectResult>().Subject;
        DadosDaResposta(ok).GetProperty("sessaoNativaHabilitada").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public void ConfigGoogleSemChaveSessaoNativaAnunciaDesligada()
    {
        // Ambiente que não recebeu a configuração (produção antes do deploy) nunca promete o que não liga.
        var google = Substitute.For<EasyStock.Application.Ports.Output.Auth.IGoogleIdTokenValidator>();
        google.ClientId.Returns("cliente-123.apps.googleusercontent.com");

        var resposta = _controller.ConfigGoogle(google, ConfiguracaoComSessaoNativa(null));

        var ok = resposta.Should().BeOfType<Microsoft.AspNetCore.Mvc.OkObjectResult>().Subject;
        DadosDaResposta(ok).GetProperty("sessaoNativaHabilitada").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public void ConfigGoogleComChaveSessaoNativaInvalidaAnunciaDesligada()
    {
        var google = Substitute.For<EasyStock.Application.Ports.Output.Auth.IGoogleIdTokenValidator>();
        google.ClientId.Returns("cliente-123.apps.googleusercontent.com");

        var resposta = _controller.ConfigGoogle(google, ConfiguracaoComSessaoNativa("talvez"));

        var ok = resposta.Should().BeOfType<Microsoft.AspNetCore.Mvc.OkObjectResult>().Subject;
        DadosDaResposta(ok).GetProperty("sessaoNativaHabilitada").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task Login_ComCredencialValida_Devolve200ComTokenERefreshGravadoPeloHash()
    {
        // #827: o caminho feliz do login nunca era asserido no controller, só a falha.
        var usuario = UsuarioComSenhaDaProva();
        _mockJwtService.GerarToken(Arg.Any<AutenticarUsuarioResult>()).Returns("jwt-da-prova");
        _mockJwtService.GerarRefreshToken().Returns("refresh-da-prova");

        var resposta = await _controller.Login(new LoginRequest(usuario.Email, "Senha@12345", null));

        var dados = DadosDaResposta(resposta.Should().BeOfType<Microsoft.AspNetCore.Mvc.OkObjectResult>().Subject);
        dados.GetProperty("token").GetString().Should().Be("jwt-da-prova");
        dados.GetProperty("refreshToken").GetString().Should().Be("refresh-da-prova");
        await _refreshTokenRepository.Received(1).AddAsync(Arg.Is<RefreshToken>(t =>
            t.UsuarioId == usuario.Id && t.TokenHash == TokenHashHelper.ComputeSha256Hash("refresh-da-prova")));
        await _unitOfWork.Received().CommitAsync(); // a sessão nova é gravada, não fica só na resposta
    }

    [Fact]
    public async Task Login_ComEmpresaIdVazio_RecusaSemEmitirSessao()
    {
        // #827: Guid.Empty não é "sem empresa" (null); é uma empresa que não existe, e o login recusa (401 no handler).
        var usuario = UsuarioComSenhaDaProva();

        var tentar = () => _controller.Login(new LoginRequest(usuario.Email, "Senha@12345", Guid.Empty));

        await tentar.Should().ThrowAsync<CredenciaisInvalidasException>();
        await _refreshTokenRepository.DidNotReceiveWithAnyArgs().AddAsync(default!);
        _mockJwtService.DidNotReceiveWithAnyArgs().GerarToken(default!);
    }

    [Fact]
    public void RotasQueConferemCredencialUsamOBaldeAuth_EORefreshTemBaldeProprio()
    {
        // #827 / #747: o refresh no balde do login fazia os BFFs esfomearem o login (429 no login-admin).
        static string? Politica(string acao) => typeof(AuthController).GetMethod(acao)!
            .GetCustomAttributes(typeof(Microsoft.AspNetCore.RateLimiting.EnableRateLimitingAttribute), false)
            .Cast<Microsoft.AspNetCore.RateLimiting.EnableRateLimitingAttribute>().SingleOrDefault()?.PolicyName;

        string[] conferemCredencial =
        [
            nameof(AuthController.Login), nameof(AuthController.LoginGoogle), nameof(AuthController.LoginChaveAcesso),
            nameof(AuthController.ListarEmpresasParaLogin), nameof(AuthController.ForgotPassword),
            nameof(AuthController.ResetPassword), nameof(AuthController.ResetPasswordCode), nameof(AuthController.AceitarConvite), nameof(AuthController.ConfirmarEmail),
        ];
        conferemCredencial.Select(a => (a, Politica(a))).Should().AllSatisfy(p => p.Item2.Should().Be("auth", p.a));
        Politica(nameof(AuthController.Refresh)).Should().Be("auth-refresh");
    }

    private Usuario UsuarioComSenhaDaProva()
    {
        var usuario = Usuario.Criar("Ana", "ana@casadababa.com", "hash");
        usuario.Empresas.Add(new UsuarioEmpresa { UsuarioId = usuario.Id, EmpresaId = Guid.NewGuid(), Ativo = true });
        _usuarioRepository.GetByEmailAsync(usuario.Email).Returns(usuario);
        _passwordHasher.Verify("Senha@12345", "hash").Returns(true);
        _controller.ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext { HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext() };
        return usuario;
    }

    private static IConfiguration ConfiguracaoComSessaoNativa(string? valor) =>
        new ConfigurationBuilder().AddInMemoryCollection(valor is null
            ? new Dictionary<string, string?>()
            : new Dictionary<string, string?> { ["Auth:SessaoNativaHabilitada"] = valor }).Build();

    /// <summary>O <c>data</c> do envelope <c>{ data, meta }</c>, como o console o lê.</summary>
    private static System.Text.Json.JsonElement DadosDaResposta(Microsoft.AspNetCore.Mvc.OkObjectResult ok) =>
        System.Text.Json.JsonSerializer.SerializeToElement(ok.Value, System.Text.Json.JsonSerializerOptions.Web).GetProperty("data");
}
