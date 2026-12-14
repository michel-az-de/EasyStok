using EasyStock.Api.Configuration;
using EasyStock.Application.Ports.Output.Auth;
using EasyStock.Application.Ports.Output.Security;
using EasyStock.Application.UseCases.AlterarSenha;
using Microsoft.AspNetCore.RateLimiting;
using EasyStock.Application.UseCases.AnonimizarMeusDados;
using EasyStock.Application.UseCases.AutenticarUsuario;
using EasyStock.Application.UseCases.AtualizarUsuarioAtual;
using EasyStock.Application.UseCases.Common;
using EasyStock.Application.UseCases.ConfirmEmail;
using EasyStock.Application.UseCases.EsqueciSenha;
using EasyStock.Application.UseCases.ExportarMeusDados;
using EasyStock.Application.UseCases.Logout;
using EasyStock.Application.UseCases.ObterUsuarioAtual;
using EasyStock.Application.UseCases.RefreshToken;
using EasyStock.Application.Services.Auth;
using EasyStock.Application.UseCases.ResetarSenha;
using AuditLogEntity = EasyStock.Domain.Entities.AuditLog;
using RefreshTokenEntity = EasyStock.Domain.Entities.RefreshToken;
using Swashbuckle.AspNetCore.Annotations;
using IJwtTokenService = EasyStock.Api.Services.IJwtTokenService;

namespace EasyStock.Api.Controllers;

public sealed record LoginGoogleRequest(string? IdToken, Guid? EmpresaId, string? DispositivoId = null);

public sealed record LoginRequest(
    [Required, EmailAddress] string Email,
    [Required] string Senha,
    Guid? EmpresaId);

/// <summary>Request para step-1 do login 2-etapas (ADR-0031).</summary>
public sealed record ListarEmpresasParaLoginRequest(
    [Required, EmailAddress] string Email,
    [Required] string Senha);
/// <summary>Pedido de redefinição (N8). Só o e-mail: a base do link vem da configuração, nunca do corpo (#765); um <c>baseUrl</c> enviado é ignorado.</summary>
public sealed record EsqueciSenhaRequest([Required] string Email);

/// <summary>Reset pelo link do e-mail (N8). IP e agente saem da conexão, não do corpo.</summary>
public sealed record ResetarSenhaRequest([Required] string Token, [Required] string NovaSenha);

/// <summary>Aceite do convite de primeiro acesso (N9). IP e agente saem da conexão, não do corpo.</summary>
public sealed record AceitarConviteRequest([Required] string Token, [Required] string NovaSenha);

/// <summary>Reset pelo código de 6 dígitos do WhatsApp (N8).</summary>
public sealed record ResetarSenhaPorCodigoRequest([Required] string Email, [Required] string Codigo, [Required] string NovaSenha);

/// <summary>Chave de acesso de uso único (#2201). IP e agente saem da conexão.</summary>
public sealed record LoginChaveAcessoRequest(string? Chave);

public sealed record LoginUsuarioInfo(Guid id, string nome, string email, string nivel);
public sealed record LoginResponse(string token, string refreshToken, int expiresIn, LoginUsuarioInfo usuario);

[SwaggerTag("Authentication / Autenticação")]
[ApiController]
[Route("api/auth")]
public class AuthController(
    AutenticarUsuarioUseCase autenticarUseCase,
    ListarEmpresasParaLoginUseCase listarEmpresasParaLoginUseCase,
    IJwtTokenService jwtService,
    IRefreshTokenRepository refreshTokenRepository,
    IAuditLogRepository auditLogRepository,
    IUnitOfWork unitOfWork,
    RefreshTokenUseCase refreshTokenUseCase,
    LogoutUseCase logoutUseCase,
    EsqueciSenhaUseCase esqueciSenhaUseCase,
    ResetarSenhaUseCase resetarSenhaUseCase,
    ResetarSenhaPorCodigoUseCase resetarSenhaPorCodigoUseCase,
    ConfirmEmailUseCase confirmEmailUseCase,
    ObterUsuarioAtualUseCase obterUsuarioAtualUseCase,
    AtualizarUsuarioAtualUseCase atualizarUsuarioAtualUseCase,
    AlterarSenhaUseCase alterarSenhaUseCase,
    ExportarMeusDadosUseCase exportarMeusDadosUseCase,
    AnonimizarMeusDadosUseCase anonimizarMeusDadosUseCase,
    IRowLevelSecurityBypass? rlsBypass = null) : EasyStockControllerBase
{
    [SwaggerOperation(Summary = "Authenticate and obtain JWT token", Description = "Validates email+password and returns JWT access token and refresh token. Rate limited by IP.")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [EnableRateLimiting("auth")]
    [HttpPost("login")]
    public async Task<IActionResult> Login([FromBody] LoginRequest request)
    {
        var resultado = await autenticarUseCase.ExecuteAsync(
            new AutenticarUsuarioCommand(request.Email, request.Senha, request.EmpresaId));

        return await EmitirSessaoAsync(resultado, "login");
    }

    [SwaggerOperation(Summary = "Google sign-in settings", Description = "ClientId público do Google. Com o login Google desligado responde 200 com habilitado=false e clientId nulo (#1324, #1874).")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [HttpGet("google/config")]
    [AllowAnonymous]
    public IActionResult ConfigGoogle([FromServices] IGoogleIdTokenValidator google, [FromServices] IConfiguration configuration) =>
        DataOk(new { habilitado = google.ClientId is not null, clientId = google.ClientId, sessaoNativaHabilitada = SessaoNativaHabilitada(configuration) });

    /// <summary>
    /// #2184: o APK só abre o seletor de contas do aparelho se a API anunciar a sessão nativa. Chave ausente ou inválida
    /// anuncia desligada, para um ambiente sem a configuração não prometer o que não liga.
    /// </summary>
    private static bool SessaoNativaHabilitada(IConfiguration configuration) =>
        bool.TryParse(configuration[ConfigurationKeys.AuthSessaoNativaHabilitada], out var habilitada) && habilitada;

    [SwaggerOperation(Summary = "Sign in with a Google ID token",
        Description = "Só usuário que já existe (e-mail do Google, ou alias do Gmail com uma conta só). Sem empresaId, entra na empresa ativa do usuário (#1324). " +
                      "#2070: convidado só entra com convite aberto (vencido ou revogado: 401 \"Seu convite venceu: peça um novo\"); o bloqueio por senha errada não barra o Google.")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [EnableRateLimiting("auth")]
    [HttpPost("google/login")]
    [AllowAnonymous]
    public async Task<IActionResult> LoginGoogle(
        [FromBody] LoginGoogleRequest request,
        [FromServices] IGoogleIdTokenValidator google,
        [FromServices] IdentificarUsuarioGoogleUseCase identificar,
        [FromServices] IEmpresaPadraoResolver empresaPadraoResolver,
        CancellationToken ct)
    {
        if (google.ClientId is null) return DataNotFound("Login com Google desligado.");
        if (request.DispositivoId is not null && (string.IsNullOrWhiteSpace(request.DispositivoId)
            || request.DispositivoId.Length > 64 || request.DispositivoId.Any(char.IsControl)))
            return BadRequest(new { error = new { code = "DISPOSITIVO_INVALIDO", message = "dispositivoId inválido." } });
        try
        {
            // O corte de Usuario.RevogarSessoes tem resolução de segundos; frações não podem ultrapassá-lo.
            var agora = DateTime.UtcNow;
            var inicioAutenticacao = new DateTime(agora.Ticks - agora.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc);
            var usuario = await identificar.ExecuteAsync(request.IdToken ?? string.Empty, ct);
            var empresaPadrao = await empresaPadraoResolver.ResolverAsync(ct);
            if (request.DispositivoId is { } dispositivo)
            {
                // Pré-auth: ainda não existe tenant JWT. Inclui o INSERT diferido da família até Commit.
                await using var rls = rlsBypass is null ? null : await rlsBypass.BeginAsync(ct);
                return await unitOfWork.ExecuteInTransactionSemRetryAsync(async _ =>
                {
                    await refreshTokenRepository.TravarDispositivoAsync(dispositivo);
                    var atual = await autenticarUseCase.RevalidarLoginGoogleNativoAsync(
                        usuario, request.EmpresaId, empresaPadrao, inicioAutenticacao);
                    return await GravarSessaoAsync(atual, "login_google", dispositivo, inicioAutenticacao);
                });
            }
            var resultado = await autenticarUseCase.ConcluirLoginGoogleAsync(usuario, request.EmpresaId, empresaPadrao);
            return await EmitirSessaoAsync(resultado, "login_google");
        }
        catch (CredenciaisInvalidasException ex)
        {
            return Unauthorized(new { error = new { code = "INVALID_CREDENTIALS", message = ex.Message } });
        }
    }

    [SwaggerOperation(Summary = "Sign in with a single-use access key",
        Description = "Anônimo (#2201). A chave vem da dona pelo Console, vale 30 dias e morre no primeiro uso. Toda recusa responde " +
                      "igual (401). Limite por IP da N8 (429). Devolve a mesma sessão do login.")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    [EnableRateLimiting("auth")]
    [HttpPost("chave-acesso")]
    [AllowAnonymous]
    public async Task<IActionResult> LoginChaveAcesso(
        [FromBody] LoginChaveAcessoRequest request,
        [FromServices] EasyStock.Application.UseCases.ChaveDeAcesso.AtivarComChaveUseCase ativar)
    {
        try
        {
            var identificado = await ativar.ExecuteAsync(new EasyStock.Application.UseCases.ChaveDeAcesso.AtivarComChaveCommand(
                request.Chave ?? string.Empty, ClientIp(), ClientUserAgent()));
            var resultado = await autenticarUseCase.ConcluirLoginPorChaveAsync(identificado.Usuario, identificado.EmpresaId);
            return await EmitirSessaoAsync(resultado, ChavesDeAcesso.AcaoUsada);
        }
        catch (LimitePedidosAcessoExcedidoException ex)
        {
            return TooManyRequests(ex);
        }
        catch (Exception ex) when (ex is Domain.Exceptions.RegraDeDominioVioladaException or CredenciaisInvalidasException)
        {
            return Unauthorized(new { error = new { code = "INVALID_ACCESS_KEY",
                message = EasyStock.Application.UseCases.ChaveDeAcesso.AtivarComChaveUseCase.MensagemDeRecusa } });
        }
    }

    private Task<IActionResult> EmitirSessaoAsync(AutenticarUsuarioResult resultado, string acao) =>
        GravarSessaoAsync(resultado, acao, null, default);

    /// <summary>Emite JWT + refresh token e audita. Login nativo fica isolado dos refresh web.</summary>
    private async Task<IActionResult> GravarSessaoAsync(AutenticarUsuarioResult resultado, string acao, string? dispositivoId, DateTime inicioAutenticacao)
    {
        var ip = HttpContext.Connection.RemoteIpAddress?.ToString();
        var userAgent = HttpContext.Request.Headers.UserAgent.ToString();

        SessaoNativa? sessaoNativa = null;
        if (dispositivoId is not null)
        {
            if (resultado.EmpresaId is not { } empresa || empresa == Guid.Empty)
                return BadRequest(new { error = new { code = "EMPRESA_REQUIRED", message = "Escolha a empresa para este aparelho." } });
            if (await refreshTokenRepository.DispositivoRevogadoAsync(dispositivoId))
                return StatusCode(403, new { error = new { code = "DISPOSITIVO_REVOGADO", message = "Aparelho revogado pelo administrador." } });
            sessaoNativa = new SessaoNativa { UsuarioId = resultado.UsuarioId, EmpresaId = empresa,
                // Um corte concorrente nunca pode ser ultrapassado por um INSERT atrasado.
                DispositivoId = dispositivoId, CriadaEm = inicioAutenticacao };
            await refreshTokenRepository.AdicionarSessaoNativaAsync(sessaoNativa);
            resultado = resultado with { SessaoId = sessaoNativa.Id, DispositivoId = dispositivoId, SessaoPersistente = true };
        }

        // Login nativo não derruba o PC; login web mantém sua regra anterior somente para outras sessões web.
        var sessoesRevogadas = sessaoNativa is null
            ? await refreshTokenRepository.RevogarSessoesWebAsync(resultado.UsuarioId, DateTime.UtcNow) : 0;

        var token = jwtService.GerarToken(resultado);
        var refreshTokenValue = jwtService.GerarRefreshToken();
        var refreshTokenHash = TokenHashHelper.ComputeSha256Hash(refreshTokenValue);
        var expiraEm = sessaoNativa is null ? DateTime.UtcNow.AddDays(30) : DateTime.SpecifyKind(DateTime.MaxValue, DateTimeKind.Utc);

        // #2070 (M3): a empresa da sessão vai com o refresh token, e o refresh renova nela.
        var refreshToken = RefreshTokenEntity.Criar(
            resultado.UsuarioId,
            refreshTokenHash,
            expiraEm,
            ip,
            userAgent,
            resultado.EmpresaId);
        refreshToken.SessaoNativaId = sessaoNativa?.Id;

        await refreshTokenRepository.AddAsync(refreshToken);

        var auditLog = AuditLogEntity.Criar(
            resultado.UsuarioId,
            acao,
            true,
            "Login realizado com sucesso",
            ip,
            userAgent);
        await auditLogRepository.AddAsync(auditLog);

        if (sessoesRevogadas > 0)
        {
            var auditNovoDispositivo = AuditLogEntity.Criar(
                resultado.UsuarioId,
                "login_novo_dispositivo",
                true,
                $"Login detectado em novo dispositivo. {sessoesRevogadas} sessão(ões) anterior(es) encerrada(s).",
                ip,
                userAgent);
            await auditLogRepository.AddAsync(auditNovoDispositivo);
        }

        await unitOfWork.CommitAsync();

        return DataOk(new LoginResponse(
            token,
            refreshTokenValue,
            jwtService.ExpiresInSeconds,
            new LoginUsuarioInfo(resultado.UsuarioId, resultado.Nome, resultado.Email, resultado.Nivel.ToString())));
    }

    /// <summary>
    /// Step 1 do login 2-etapas (ADR-0031): valida credenciais sem emitir token.
    /// Retorna lista de Empresas acessíveis ao usuário para exibir seletor de empresa.
    /// Se IsSuperAdmin=true, o client prossegue direto para POST /login sem empresa.
    /// Rate-limited igual ao login.
    /// </summary>
    [SwaggerOperation(Summary = "Step-1 login: validate credentials and return empresa list")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [EnableRateLimiting("auth")]
    [HttpPost("lista-empresas")]
    [AllowAnonymous]
    public async Task<IActionResult> ListarEmpresasParaLogin([FromBody] ListarEmpresasParaLoginRequest request)
    {
        try
        {
            var resultado = await listarEmpresasParaLoginUseCase.ExecuteAsync(
                new ListarEmpresasParaLoginCommand(request.Email, request.Senha));
            return DataOk(resultado);
        }
        catch (CredenciaisInvalidasException)
        {
            return Unauthorized(new { error = new { code = "INVALID_CREDENTIALS", message = "E-mail ou senha incorretos." } });
        }
    }

    [SwaggerOperation(Summary = "Refresh JWT token",
        Description = "Exchange a valid refresh token for a new JWT access token. #2070: renova na empresa da sessão, pela mesma regra do " +
                      "login: o suporte volta SuperAdmin na mesma empresa; os demais precisam de vínculo ativo com ela (401 sem ele). " +
                      "Token antigo, sem a empresa gravada, segue a única empresa ativa.")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [EnableRateLimiting("auth-refresh")]
    [HttpPost("refresh")]
    public async Task<IActionResult> Refresh([FromBody] RefreshTokenCommand command)
        => DataOk(await refreshTokenUseCase.ExecuteAsync(command));

    [SwaggerOperation(Summary = "Invalidate refresh token")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [HttpPost("logout")]
    public async Task<IActionResult> Logout([FromBody] LogoutCommand command)
        => DataOk(await logoutUseCase.ExecuteAsync(command));

    [SwaggerOperation(
        Summary = "Request password reset (link by e-mail, code by WhatsApp when eligible)",
        Description = "Sempre 202 com o mesmo corpo, exista a conta ou nao (N8). Nao faz rede: enfileira um evento ResetSenha no motor. " +
                      "Limites: 5 pedidos por IP em 15 min (429) e, por conta, 3 por hora, 6 por dia e 60 s entre pedidos (202 sem envio).")]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    [EnableRateLimiting("auth")]
    [HttpPost("forgot-password")]
    public async Task<IActionResult> ForgotPassword([FromBody] EsqueciSenhaRequest request)
    {
        try
        {
            var resultado = await esqueciSenhaUseCase.ExecuteAsync(
                new EsqueciSenhaCommand(request.Email, ClientIp(), ClientUserAgent()));
            return StatusCode(StatusCodes.Status202Accepted, new ApiResponse<EsqueciSenhaResult>(resultado, new { }));
        }
        catch (LimitePedidosAcessoExcedidoException ex)
        {
            return TooManyRequests(ex);
        }
    }

    [SwaggerOperation(Summary = "Reset password using token from email")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    [EnableRateLimiting("auth")]
    [HttpPost("reset-password")]
    public async Task<IActionResult> ResetPassword([FromBody] ResetarSenhaRequest request)
    {
        try
        {
            return DataOk(await resetarSenhaUseCase.ExecuteAsync(
                new ResetarSenhaCommand(request.Token, request.NovaSenha, ClientIp(), ClientUserAgent())));
        }
        catch (LimitePedidosAcessoExcedidoException ex)
        {
            return TooManyRequests(ex);
        }
    }

    [SwaggerOperation(
        Summary = "Reset password using the 6-digit code sent by WhatsApp",
        Description = "Codigo de 10 min, 5 tentativas, uso unico. Superadmin nunca redefine por codigo (mesma recusa generica).")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    [EnableRateLimiting("auth")]
    [HttpPost("reset-password-code")]
    public async Task<IActionResult> ResetPasswordCode([FromBody] ResetarSenhaPorCodigoRequest request)
    {
        try
        {
            return DataOk(await resetarSenhaPorCodigoUseCase.ExecuteAsync(
                new ResetarSenhaPorCodigoCommand(request.Email, request.Codigo, request.NovaSenha, ClientIp(), ClientUserAgent())));
        }
        catch (LimitePedidosAcessoExcedidoException ex)
        {
            return TooManyRequests(ex);
        }
    }

    [SwaggerOperation(
        Summary = "Accept an access invite (set the password and verify the channel)",
        Description = "Anonimo (N9). Quem consome e este POST: abrir o link nunca consome. Define a senha pela politica existente, " +
                      "verifica o canal do token (e-mail ou WhatsApp) e revoga os outros convites. Revogado, usado, vencido ou de " +
                      "superadmin: sempre a mesma mensagem. Nao emite sessao: a pessoa volta ao login. Limite por IP da N8 (429).")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    [EnableRateLimiting("auth")]
    [HttpPost("aceitar-convite")]
    public async Task<IActionResult> AceitarConvite(
        [FromBody] AceitarConviteRequest request, [FromServices] EasyStock.Application.UseCases.AceitarConvite.AceitarConviteUseCase aceitarConvite)
    {
        try
        {
            return DataOk(await aceitarConvite.ExecuteAsync(
                new EasyStock.Application.UseCases.AceitarConvite.AceitarConviteCommand(
                    request.Token, request.NovaSenha, ClientIp(), ClientUserAgent())));
        }
        catch (LimitePedidosAcessoExcedidoException ex)
        {
            return TooManyRequests(ex);
        }
    }

    // IP e agente vem da conexao, nunca do corpo. Fora de uma requisicao HTTP (testes) sao nulos.
    private string? ClientIp() => HttpContext?.Connection.RemoteIpAddress?.ToString();

    private string? ClientUserAgent()
    {
        var agente = HttpContext?.Request.Headers.UserAgent.ToString();
        return string.IsNullOrWhiteSpace(agente) ? null : agente;
    }

    private IActionResult TooManyRequests(LimitePedidosAcessoExcedidoException ex)
    {
        Response.Headers.Append("Retry-After", ex.RetryAfterSeconds.ToString());
        return StatusCode(StatusCodes.Status429TooManyRequests, new ApiErrorResponse(new ApiError(
            "TOO_MANY_REQUESTS", ex.Message, null, null)));
    }

    [Authorize]
    [SwaggerOperation(Summary = "Get current authenticated user profile")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [HttpGet("me")]
    public async Task<IActionResult> GetMe()
        => DataOk(await obterUsuarioAtualUseCase.ExecuteAsync(new ObterUsuarioAtualCommand()));

    [Authorize]
    [HttpGet("me/modulos")]
    public IActionResult GetModulos([FromServices] ICurrentUserAccessor usuario)
    {
        var modulos = Enum.GetValues<Modulo>().Select(m => new
        {
            id = Domain.Services.AcessoModulos.IdDe(m),
            liberado = usuario.EmpresaId != Guid.Empty && usuario.TemPermissao(Domain.Services.AcessoModulos.PermissaoDe(m))
        }).ToArray();
        var inicial = User.FindFirst("moduloInicial")?.Value;
        var gerente = usuario.Nivel is NivelAcesso.SuperAdmin or NivelAcesso.Admin or NivelAcesso.Gerente;
        var financeiroLiberado = modulos.Any(m => m.id == "financeiro" && m.liberado);
        return DataOk(new
        {
            modulos,
            portaDeEntrada = modulos.Any(m => m.id == inicial && m.liberado) ? inicial : null,
            acoes = new
            {
                verCadastrosFinanceiros = Application.UseCases.Financeiro.Cadastros.CadastrosFinanceirosUseCase.PodeVer(usuario),
                gerenciarCadastrosFinanceiros = Application.UseCases.Financeiro.Cadastros.CadastrosFinanceirosUseCase.PodeGerenciar(usuario),
                verCadastrosProdutos = modulos.Any(m => m.id == "cardapio" && m.liberado),
                verCadastrosEtiquetas = modulos.Any(m => m.id == "producao" && m.liberado),
                editarCadastrosProdutos = (gerente || usuario.Nivel == NivelAcesso.Operador) && modulos.Any(m => m.id == "cardapio" && m.liberado),
                verCadastrosFornecedores = usuario.EmpresaId != Guid.Empty && (gerente || usuario.Nivel == NivelAcesso.Operador),
                editarCadastrosFornecedores = usuario.EmpresaId != Guid.Empty && gerente,
                verModelosNotificacao = usuario.Nivel is NivelAcesso.SuperAdmin or NivelAcesso.Admin && modulos.Any(m => m.id == "configuracoes" && m.liberado),
                corrigirVinculoClienteConversa = Application.UseCases.Atendimento.ClienteDaConversa.VinculoClienteConversaUseCase.PodeCorrigir(usuario),
                editarCardapio = gerente && modulos.Any(m => m.id == "cardapio" && m.liberado),
                editarProducao = gerente && modulos.Any(m => m.id == "producao" && m.liberado),
                gerenciarCaixa = gerente && modulos.Any(m => m.id == "financeiro" && m.liberado),
                visualizarContasPagar = financeiroLiberado && usuario.TemPermissao(Permissao.VisualizarContasAPagar),
                visualizarContasReceber = financeiroLiberado && usuario.TemPermissao(Permissao.VisualizarContasAReceber),
                gerenciarContasPagar = financeiroLiberado && usuario.TemPermissao(Permissao.GerenciarContasAPagar),
                gerenciarContasReceber = financeiroLiberado && usuario.TemPermissao(Permissao.GerenciarContasAReceber),
                gerenciarCategoriasFinanceiras = financeiroLiberado && usuario.TemPermissao(Permissao.GerenciarCategoriasFinanceiras),
                gerenciarCentrosCusto = financeiroLiberado && usuario.TemPermissao(Permissao.GerenciarCentrosCusto),
                editarAtendimento = usuario.Nivel is NivelAcesso.SuperAdmin or NivelAcesso.Admin
                    && modulos.Any(m => m.id == "atendimento" && m.liberado),
                controlarLoja = gerente && modulos.Any(m => m.id == "atendimento" && m.liberado),
                // #2813: GET api/mobile/legacy-import/fechamentos é da policy Gerente, exige empresa e não depende de módulo.
                verFechamentosLegados = usuario.EmpresaId != Guid.Empty && gerente,
                cancelarPedidoPago = gerente && modulos.Any(m => m.id == "atendimento" && m.liberado),
                devolverPagamentoManual = gerente && modulos.Any(m => m.id == "atendimento" && m.liberado),
                // #2478: a tela Pedidos de Cadastros lê `GET api/pedidos` (policy Operador, módulo Atendimento, empresa).
                verPedidos = usuario.EmpresaId != Guid.Empty && (gerente || usuario.Nivel == NivelAcesso.Operador)
                    && modulos.Any(m => m.id == "atendimento" && m.liberado),
                estornarPagamentoOnline = gerente && modulos.Any(m => m.id == "atendimento" && m.liberado),
                gerenciarOcorrencias = gerente && modulos.Any(m => m.id == "atendimento" && m.liberado),
                reabrirConversa = usuario.TemPermissao(Permissao.AtenderConversas)
                    && modulos.Any(m => m.id == "atendimento" && m.liberado),
                // #2871: o "Novo pedido" abre conversa pela rota `do-cliente`, mesma regra (policy Atendendo).
                atenderConversas = usuario.TemPermissao(Permissao.AtenderConversas)
                    && modulos.Any(m => m.id == "atendimento" && m.liberado),
                // #1992: respostas prontas e mensagens programadas, mesma regra das rotas (policy Gerente e AtenderConversas).
                editarRespostas = gerente && usuario.TemPermissao(Permissao.AtenderConversas)
                    && modulos.Any(m => m.id == "atendimento" && m.liberado),
                // #1921 / #1940: leituras que o console só faz para quem a rota aceita (antes, 403 a cada
                // carga). Mesma regra das rotas, sem mudar policy nem permissão: desacertos exigem a
                // permissão de estoque; integrações e cadastro de entrega da vitrine, a policy Admin.
                // #1974: e os módulos da rota (ModulosConvention), como o filtro que responde 403.
                verDesacertosEstoque = usuario.TemPermissao(Permissao.GerenciarEstoque)
                    && (Authorization.ModulosConvention.ModulosDe(typeof(EstoqueDesacertosController),
                            nameof(EstoqueDesacertosController.Listar)) is not { } modulosDaRota
                        || modulosDaRota.Any(m => usuario.TemPermissao(Domain.Services.AcessoModulos.PermissaoDe(m)))),
                verIntegracoes = usuario.Nivel is NivelAcesso.SuperAdmin or NivelAcesso.Admin,
                ajustarEntrega = usuario.Nivel is NivelAcesso.SuperAdmin or NivelAcesso.Admin,
                // #2070: primeiros passos da loja (api/configuracao-inicial: policy Admin e módulo Configurações).
                configurarLoja = usuario.Nivel is NivelAcesso.SuperAdmin or NivelAcesso.Admin
                    && modulos.Any(m => m.id == "configuracoes" && m.liberado)
            }
        });
    }

    [Authorize]
    [EnableRateLimiting("auth")]
    [SwaggerOperation(
        Summary = "Update current user profile",
        Description = "Trocar o e-mail exige senhaAtual (ausente ou errada: 403, e a errada conta como falha de login) e so grava o endereco como pendente: o e-mail da conta troca no clique do link enviado ao endereco novo.")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [HttpPatch("me")]
    public async Task<IActionResult> UpdateMe([FromBody] AtualizarUsuarioAtualCommand command)
        => DataOk(await atualizarUsuarioAtualUseCase.ExecuteAsync(command));

    [Authorize]
    [SwaggerOperation(Summary = "Change current user password")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [HttpPatch("me/password")]
    public async Task<IActionResult> ChangePassword([FromBody] AlterarSenhaCommand command)
        => DataOk(await alterarSenhaUseCase.ExecuteAsync(command));

    [Authorize]
    [SwaggerOperation(
        Summary = "LGPD Art.18 — exportar dados pessoais do usuario",
        Description = "Devolve um snapshot estruturado dos dados pessoais do usuario autenticado: perfil, empresas vinculadas e refresh tokens ativos.")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [HttpGet("me/export")]
    public async Task<IActionResult> ExportMyData()
        => DataOk(await exportarMeusDadosUseCase.ExecuteAsync());

    [Authorize]
    [SwaggerOperation(
        Summary = "LGPD Art.18 — anonimizar (direito ao esquecimento)",
        Description = "Pseudonimiza campos PII do usuario autenticado, zera senha, desativa conta e remove credenciais (refresh/reset/confirm-email tokens). AuditLogs e movimentacoes historicas sao preservadas com UsuarioId. Operacao irreversivel — exige body { confirmacaoTexto: 'ANONIMIZAR' }.")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [HttpPost("me/anonimizar")]
    public async Task<IActionResult> AnonimizarMeusDados([FromBody] AnonimizarMeusDadosCommand command)
        => DataOk(await anonimizarMeusDadosUseCase.ExecuteAsync(command));

    [SwaggerOperation(Summary = "Confirm email address", Description = "Validates and marks an email address as confirmed using a token. Allows login access.")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    [HttpPost("confirmar-email")]
    public async Task<IActionResult> ConfirmarEmail([FromQuery] string? token = null, [FromBody] ConfirmEmailCommand? corpo = null)
    {
        try
        {
            // #3761: o token vai no corpo (a query string cai em log de acesso e de proxy); a query segue aceita
            // porque os links de 24 h ja enviados ao usuario precisam continuar valendo.
            var command = new ConfirmEmailCommand(!string.IsNullOrWhiteSpace(corpo?.Token) ? corpo.Token : token ?? string.Empty);
            var result = await confirmEmailUseCase.ExecuteAsync(command);
            return Ok(result);
        }
        catch (Domain.Exceptions.RegraDeDominioVioladaException ex)
        {
            return BadRequest(new { erro = ex.Message });
        }
    }
}
