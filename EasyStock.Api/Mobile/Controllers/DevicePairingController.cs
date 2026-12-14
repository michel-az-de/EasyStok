using EasyStock.Infra.Postgre.Security;
using System.Security.Claims;
using System.Security.Cryptography;
using EasyStock.Api.Mobile.Security;
using EasyStock.Application.UseCases.Common;
using EasyStock.Domain.Entities.Mobile;
using EasyStock.Infra.Postgre.Data;

namespace EasyStock.Api.Mobile.Controllers;

/// <summary>
/// Pareamento de dispositivos (Onda 1).
///
/// Fluxo:
///   1. Usuário web autenticado chama <c>POST /api/mobile/devices/pair-codes</c>
///      → recebe um código de 6 dígitos válido por 10 min, mostra na tela.
///   2. Operador no app digita o código, app chama
///      <c>POST /api/mobile/devices/pair</c> com <c>{ pairingCode, deviceId, label? }</c>
///      → servidor valida, persiste, retorna <c>{ apiKey, empresaId, lojaId, ... }</c>.
///   3. App passa a enviar <c>X-Mobile-Api-Key</c> em todo request.
///
/// Listagem e revoke são endpoints autenticados pelo painel web.
/// </summary>
[ApiController]
[Route("api/mobile/devices")]
public class DevicePairingController(
    EasyStockDbContext db,
    ICurrentUserAccessor currentUser,
    IConfiguration appConfig,
    ILogger<DevicePairingController> log) : ControllerBase
{
    private readonly EasyStockDbContext _db = db;
    private readonly ICurrentUserAccessor _currentUser = currentUser;
    private readonly IConfiguration _appConfig = appConfig;
    private readonly ILogger<DevicePairingController> _log = log;
    private const int TamanhoMinimoSegredo = 32;
    private static readonly TimeSpan IntervaloMinimoRotacao = TimeSpan.FromMinutes(10);

    /// <summary>Pareia somente o aparelho da sessão Google nativa atual, com a autorização Gerente existente.</summary>
    [HttpPost("pair-session")]
    [Authorize(Policy = "Gerente")]
    public async Task<IActionResult> PairSession(
        [FromBody] PairSessionRequest req,
        [FromServices] EasyStock.Application.Ports.Output.Persistence.IRefreshTokenRepository tokens,
        [FromServices] EasyStock.Application.Ports.Output.Persistence.IUnitOfWork unitOfWork,
        CancellationToken ct)
    {
        if (req is null || string.IsNullOrWhiteSpace(req.DispositivoId) || req.DispositivoId.Length > 64 || req.Label?.Length > 120)
            return BadRequest(new { error = new { code = "DISPOSITIVO_INVALIDO", message = "Dados do aparelho inválidos." } });
        if (User.FindFirstValue("sessaoNativa") != "true" || !Guid.TryParse(User.FindFirstValue("sid"), out var sid)
            || User.FindFirstValue("dispositivoId") != req.DispositivoId || ResolveUserId() is not { } usuarioId
            || _currentUser.EmpresaId == Guid.Empty) return Forbid();

        return await unitOfWork.ExecuteInTransactionSemRetryAsync<IActionResult>(async token =>
        {
            // Ordem única: aparelho, depois família. A revogação administrativa usa a mesma ordem.
            // O id do aparelho é global: o lock enxerga o vínculo de outra empresa para responder
            // CONTEXTO_DIVERGENTE em vez de tentar um INSERT que a PK recusa (#2180). Bypass só neste lookup.
            MobileDevice? device;
            await using (await _db.UseRowLevelSecurityBypassAsync(token))
            {
                device = await _db.Set<MobileDevice>()
                    .FromSqlInterpolated($"SELECT * FROM mobile_devices WHERE \"Id\" = {req.DispositivoId} FOR UPDATE")
                    .IgnoreQueryFilters().SingleOrDefaultAsync(token);
            }
            var sessao = await tokens.ObterSessaoNativaComLockAsync(sid);
            if (sessao is null || sessao.RevogadaEm is not null || sessao.UsuarioId != usuarioId
                || sessao.EmpresaId != _currentUser.EmpresaId || sessao.DispositivoId != req.DispositivoId)
                return Unauthorized();
            var empresaId = sessao.EmpresaId;
            var lojas = await _db.Set<Loja>().IgnoreQueryFilters().AsNoTracking()
                .Where(l => l.EmpresaId == empresaId && l.Ativa).OrderBy(l => l.Nome)
                .Select(l => new { id = l.Id, nome = l.Nome }).ToListAsync(token);
            if (req.LojaId is null && lojas.Count > 1)
                return Conflict(new { error = new { code = "LOJA_REQUIRED", message = "Escolha a loja deste aparelho.", lojas } });
            var lojaId = req.LojaId ?? lojas.SingleOrDefault()?.id;
            if (lojaId is null || !lojas.Any(l => l.id == lojaId))
                return BadRequest(new { error = new { code = "LOJA_INVALIDA", message = "Loja inativa ou fora desta empresa." } });

            if (device is not null && (device.Revoked || device.EmpresaId != empresaId || device.LojaId != lojaId))
                return Conflict(new { error = new { code = device.Revoked ? "DISPOSITIVO_REVOGADO" : "CONTEXTO_DIVERGENTE",
                    message = "O vínculo existente do aparelho precisa ser conferido." } });
            if (device?.SessaoNativaId is { } anteriorId && anteriorId != sid)
            {
                var anterior = await tokens.ObterSessaoNativaAsync(anteriorId);
                if (anterior is null || anterior.UsuarioId != usuarioId)
                    return Conflict(new { error = new { code = "DISPOSITIVO_OUTRO_USUARIO", message = "Aparelho vinculado a outro usuário." } });
            }
            var reaproveitar = Request.Headers.ContainsKey(MobileAuth.HeaderName);
            var chaveAtual = Request.Headers[MobileAuth.HeaderName].ToString().Trim();
            if (reaproveitar && (device is null || string.IsNullOrWhiteSpace(chaveAtual)
                || !CryptographicOperations.FixedTimeEquals(System.Text.Encoding.UTF8.GetBytes(device.ApiKeyHash),
                    System.Text.Encoding.UTF8.GetBytes(TokenHashHelper.ComputeSha256Hash(chaveAtual)))))
                return Unauthorized(new { error = new { code = "MOBILE_KEY_INVALID", message = "A credencial atual não corresponde ao aparelho." } });
            var agora = DateTime.UtcNow;
            // A posse autoriza a adoção do vínculo, mas não ressuscita a credencial de uma família encerrada.
            var preservarChave = reaproveitar && (device!.SessaoNativaId is null || device.SessaoNativaId == sid);
            var apiKey = preservarChave ? chaveAtual : GenerateApiKey();
            if (device is null)
            {
                device = new MobileDevice { Id = req.DispositivoId, EmpresaId = empresaId, LojaId = lojaId.Value, CreatedAt = agora };
                _db.Set<MobileDevice>().Add(device);
            }
            device.ApiKeyHash = TokenHashHelper.ComputeSha256Hash(apiKey);
            device.SessaoNativaId = sid;
            device.Label = req.Label ?? device.Label;
            device.PairedByUserId = usuarioId;
            device.PairingCode = null;
            device.PairingExpiresAt = null;
            device.PairedAt = agora;
            device.UpdatedAt = agora;
            await _db.SaveChangesAsync(token);
            var (empresaNome, lojaNome) = await NomesEmpresaELojaAsync(empresaId, lojaId.Value, token);
            return Ok(new PairResponse(device.Id, apiKey, empresaId, lojaId.Value, device.Label,
                device.DefaultOperatorName, agora, empresaNome, lojaNome));
        }, ct);
    }

    /// <summary>
    /// Auditoria 2026-04-30 — valida que o EmpresaId requerido pelo endpoint
    /// bate com o do usuário logado (SuperAdmin pode operar em qualquer).
    /// Antes existia TODO confessado, brecha crítica de cross-tenant.
    /// </summary>
    private bool RequestedEmpresaMatchesCurrentUser(Guid requestedEmpresaId)
    {
        if (_currentUser.Nivel == NivelAcesso.SuperAdmin)
        {
            // #2180: a RLS das mobile_* segue o tenant da conexão; sem isto o SuperAdmin em outra
            // empresa lia vazio e o INSERT caía no WITH CHECK (500).
            _db.SetMobileTenantContext(requestedEmpresaId);
            return true;
        }
        return _currentUser.EmpresaId != Guid.Empty
            && _currentUser.EmpresaId == requestedEmpresaId;
    }

    /// <summary>Para endpoints `/{id}` (commands/revoke) — valida que o device pertence ao tenant.</summary>
    private async Task<bool> DeviceBelongsToCurrentTenantAsync(string deviceId, CancellationToken ct)
    {
        if (_currentUser.Nivel == NivelAcesso.SuperAdmin) return true;
        if (_currentUser.EmpresaId == Guid.Empty) return false;

        var deviceEmpresa = await _db.Set<MobileDevice>().AsNoTracking()
            .Where(d => d.Id == deviceId)
            .Select(d => (Guid?)d.EmpresaId)
            .FirstOrDefaultAsync(ct);
        return deviceEmpresa.HasValue && deviceEmpresa.Value == _currentUser.EmpresaId;
    }

    /// <summary>
    /// Web autenticado — gera código de pareamento de 6 dígitos válido por 10min.
    /// Operador mostra esse código na tela do painel pra digitar no celular.
    /// </summary>
    [HttpPost("pair-codes")]
    [Authorize(Policy = "Gerente")]
    public async Task<ActionResult<PairCodeResponse>> CreatePairCode(
        [FromBody] CreatePairCodeRequest req,
        CancellationToken ct)
    {
        if (req == null) return BadRequest(new { error = "payload obrigatório" });
        if (req.EmpresaId == Guid.Empty) return BadRequest(new { error = "empresaId obrigatório" });
        if (req.LojaId == Guid.Empty) return BadRequest(new { error = "lojaId obrigatório" });

        // Auditoria 2026-04-30 (CRITICAL fix): TODO antigo era brecha real.
        // Agora valida que o usuário logado pode parear devices nessa empresa.
        if (!RequestedEmpresaMatchesCurrentUser(req.EmpresaId)) return Forbid();
        // #2033: a loja também precisa ser da empresa. Com a de outra, o aparelho assinava o SSE com ela e recebia
        // os pedidos prontos de lá (o broker entrega por loja).
        // Loja desativada também não, como no pair-auto e no switch-loja.
        if (!await _db.Set<Loja>().IgnoreQueryFilters().AnyAsync(l => l.Id == req.LojaId && l.EmpresaId == req.EmpresaId && l.Ativa, ct))
            return BadRequest(new { error = "loja não pertence à empresa ou está desativada" });
        var userId = ResolveUserId();

        // #3762: o Id é PK global. Id já existente (desta ou de outra empresa) estourava a PK em 500 e, com o de
        // outra empresa, revelava por erro que ele existe lá: mesma recusa nos dois casos.
        if (req.DeviceId is not null)
        {
            bool idEmUso;
            using (_db.UseRowLevelSecurityBypass())
                idEmUso = await _db.Set<MobileDevice>().IgnoreQueryFilters().AnyAsync(d => d.Id == req.DeviceId, ct);
            if (idEmUso) return Conflict(new { error = "deviceId já está em uso" });
        }

        var code = GeneratePairingCode();
        // Placeholder também é hash — entry vira inválida até o pareamento real
        // sobrescrever com o hash da apiKey definitiva. Um valor único garante
        // que a unique index não conflita entre placeholders.
        var placeholderHash = TokenHashHelper.ComputeSha256Hash("placeholder-" + Guid.NewGuid().ToString("N"));
        var device = new MobileDevice
        {
            Id = req.DeviceId ?? "pending-" + Guid.NewGuid().ToString("N"),
            ApiKeyHash = placeholderHash,
            EmpresaId = req.EmpresaId,
            LojaId = req.LojaId,
            PairedByUserId = userId,
            Label = req.Label,
            DefaultOperatorName = req.DefaultOperatorName,
            PairingCode = code,
            PairingExpiresAt = DateTime.UtcNow.AddMinutes(10),
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };

        _db.Set<MobileDevice>().Add(device);
        await _db.SaveChangesAsync(ct);

        // O código vale 10 min e troca pela apiKey: não vai para o log em claro (#2033). O id do registro pode vir do
        // corpo (DeviceId) e também fica de fora (CodeQL cs/log-forging); empresa e loja são Guids já conferidos.
        _log.LogInformation("Pair code criado por user={UserId} empresa={EmpresaId} loja={LojaId}",
            userId, req.EmpresaId, req.LojaId);

        return Ok(new PairCodeResponse(
            PairingCode: code,
            ExpiresAt: device.PairingExpiresAt!.Value,
            DeviceRecordId: device.Id
        ));
    }

    /// <summary>
    /// PWA anônimo — troca pairing code por api key.
    /// Single-use: ao consumir, limpa <c>pairing_code</c> e seta <c>paired_at</c>.
    /// Rate-limited pra mitigar tentativas de adivinhar código (6 dígitos =
    /// 1M combinações; com cap em 30 req/min/IP, brute-force levaria ~23 dias
    /// e cada código vence em 10 min — inviável).
    /// </summary>
    [HttpPost("pair")]
    [AllowAnonymous]
    [Microsoft.AspNetCore.RateLimiting.EnableRateLimiting("mobile-anonymous")]
    public async Task<ActionResult<PairResponse>> Pair(
        [FromBody] PairRequest req,
        CancellationToken ct)
    {
        if (req == null) return BadRequest(new { error = "payload obrigatório" });
        if (string.IsNullOrWhiteSpace(req.PairingCode)) return BadRequest(new { error = "pairingCode obrigatório" });
        if (string.IsNullOrWhiteSpace(req.DeviceId)) return BadRequest(new { error = "deviceId obrigatório" });

        var code = req.PairingCode.Trim();
        var deviceFromApp = req.DeviceId.Trim();

        // Anônimo: a empresa sai do próprio código. O bypass de RLS (#2180) cobre só os lookups;
        // as gravações rodam com o tenant do device.
        MobileDevice? device;
        using (_db.UseRowLevelSecurityBypass())
        {
            device = await _db.Set<MobileDevice>()
                .FirstOrDefaultAsync(d => d.PairingCode == code && !d.Revoked, ct);
        }

        if (device == null)
        {
            _log.LogWarning("Pair tentado com código inválido. ip={IP}",
                HttpContext.Connection.RemoteIpAddress);
            return Unauthorized(new { error = "código inválido ou já usado" });
        }

        if (device.PairingExpiresAt == null || device.PairingExpiresAt < DateTime.UtcNow)
        {
            _log.LogWarning("Pair tentado com código expirado. ip={IP}", HttpContext.Connection.RemoteIpAddress);
            return Unauthorized(new { error = "código expirado, gere um novo no painel" });
        }

        // Primeiro pareamento: troca o Id placeholder pelo deviceId vindo do app.
        // Caso o registro tenha sido criado com deviceId conhecido (pre-cadastrado),
        // só limpa código + gera key.
        var apiKey = GenerateApiKey();
        var apiKeyHash = TokenHashHelper.ComputeSha256Hash(apiKey);
        var now = DateTime.UtcNow;

        // #1474: o aparelho já pareado antes (ou revogado) volta com o mesmo deviceId. Inserir
        // de novo esbarrava na PK (409); reaproveita o registro com a loja e a key novas.
        MobileDevice? jaPareado = null;
        if (device.Id.StartsWith("pending-"))
        {
            using (_db.UseRowLevelSecurityBypass())
                jaPareado = await _db.Set<MobileDevice>().FirstOrDefaultAsync(d => d.Id == deviceFromApp, ct);
        }
        _db.SetMobileTenantContext(device.EmpresaId);
        if (jaPareado is not null && jaPareado.EmpresaId != device.EmpresaId)
            return Conflict(new { error = "dispositivo já pertence a outra empresa" });

        // #3762: uso único sob concorrência. Só quem zera o código no banco segue; a outra chamada leva a mesma recusa do código já usado.
        // Consumo do código e gravação na MESMA transação: se algo falhar depois, o código volta a valer.
        var consumido = await EmTransacaoAsync(async () =>
        {
            if (!await ConsumirCodigoAsync(device, code, ct)) return false;

            if (jaPareado is not null)
            {
                jaPareado.ApiKeyHash = apiKeyHash;
                jaPareado.SessaoNativaId = null; // código manual autoriza uma credencial independente da sessão encerrada
                jaPareado.EmpresaId = device.EmpresaId;
                jaPareado.LojaId = device.LojaId;
                jaPareado.PairedByUserId = device.PairedByUserId;
                if (!string.IsNullOrWhiteSpace(req.Label)) jaPareado.Label = req.Label;
                else if (!string.IsNullOrWhiteSpace(device.Label)) jaPareado.Label = device.Label;
                jaPareado.Revoked = false;
                jaPareado.RevokedAt = null;
                jaPareado.RevokedByUserId = null;
                jaPareado.PairingCode = null;
                jaPareado.PairingExpiresAt = null;
                jaPareado.PairedAt = now;
                jaPareado.LastSeenAt = now;
                jaPareado.LastSeenIp = HttpContext.Connection.RemoteIpAddress?.ToString();
                jaPareado.UpdatedAt = now;
                _db.Set<MobileDevice>().Remove(device);
                await _db.SaveChangesAsync(ct);
                device = jaPareado;
            }
            else if (device.Id.StartsWith("pending-"))
            {
                // Como Id é PK, não podemos UPDATE — vamos inserir novo + remover antigo
                // num único batch transacional. Em compensação, mantém EmpresaId etc.
                var newDevice = new MobileDevice
                {
                    Id = deviceFromApp,
                    ApiKeyHash = apiKeyHash,
                    EmpresaId = device.EmpresaId,
                    LojaId = device.LojaId,
                    PairedByUserId = device.PairedByUserId,
                    Label = !string.IsNullOrWhiteSpace(req.Label) ? req.Label : device.Label,
                    DefaultOperatorName = device.DefaultOperatorName,
                    PairingCode = null,
                    PairingExpiresAt = null,
                    PairedAt = now,
                    LastSeenAt = now,
                    LastSeenIp = HttpContext.Connection.RemoteIpAddress?.ToString(),
                    CreatedAt = device.CreatedAt,
                    UpdatedAt = now
                };
                _db.Set<MobileDevice>().Remove(device);
                _db.Set<MobileDevice>().Add(newDevice);
                await _db.SaveChangesAsync(ct);
                device = newDevice;
            }
            else
            {
                device.ApiKeyHash = apiKeyHash;
                device.SessaoNativaId = null;
                device.PairingCode = null;
                device.PairingExpiresAt = null;
                device.PairedAt = now;
                device.LastSeenAt = now;
                device.LastSeenIp = HttpContext.Connection.RemoteIpAddress?.ToString();
                device.UpdatedAt = now;
                if (!string.IsNullOrWhiteSpace(req.Label)) device.Label = req.Label;
                await _db.SaveChangesAsync(ct);
            }

            return true;
        }, ct);
        if (!consumido)
        {
            _log.LogWarning("Pair perdeu a disputa pelo código. ip={IP}", HttpContext.Connection.RemoteIpAddress);
            return Unauthorized(new { error = "código inválido ou já usado" });
        }

        _log.LogInformation("Device pareado: id={DeviceId} empresa={EmpresaId} loja={LojaId}",
            device.Id, device.EmpresaId, device.LojaId);

        var (empresaNome, lojaNome) = await NomesEmpresaELojaAsync(device.EmpresaId, device.LojaId, ct);
        return Ok(new PairResponse(
            DeviceId: device.Id,
            ApiKey: apiKey,
            EmpresaId: device.EmpresaId,
            LojaId: device.LojaId,
            Label: device.Label,
            DefaultOperatorName: device.DefaultOperatorName,
            PairedAt: device.PairedAt!.Value,
            EmpresaNome: empresaNome,
            LojaNome: lojaNome
        ));
    }

    /// <summary>
    /// Transação única no padrão do repo (<c>CreateExecutionStrategy</c> + <c>BeginTransactionAsync</c>, como o
    /// <c>LegacySnapshotImportService</c>). O provedor em memória não tem transação: roda direto.
    /// </summary>
    private async Task<T> EmTransacaoAsync<T>(Func<Task<T>> acao, CancellationToken ct)
    {
        if (!_db.Database.IsRelational()) return await acao();
        return await _db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var tx = await _db.Database.BeginTransactionAsync(ct);
            var resultado = await acao();
            await tx.CommitAsync(ct);
            return resultado;
        });
    }

    /// <summary>
    /// Consumo atômico do código de pareamento: UPDATE condicional (<c>pairing_code = @code</c>) que devolve se esta
    /// chamada foi quem zerou o código. O provedor em memória (testes de unidade) é de uma chamada por vez: vale a leitura.
    /// </summary>
    private async Task<bool> ConsumirCodigoAsync(MobileDevice device, string code, CancellationToken ct)
    {
        if (!_db.Database.IsRelational()) return true;
        using (_db.UseRowLevelSecurityBypass())
        {
            var id = device.Id;
            return await _db.Set<MobileDevice>()
                .Where(d => d.Id == id && d.PairingCode == code && !d.Revoked)
                .ExecuteUpdateAsync(s => s.SetProperty(d => d.PairingCode, (string?)null), ct) == 1;
        }
    }

    /// <summary>
    /// Auto-provisionamento de device a partir de token compartilhado.
    ///
    /// Casa da Baba (e qualquer cliente cujo APK é gerado pré-configurado)
    /// embute um secret de longa vida no APK + config das envs no server
    /// apontando a empresa/loja default. O app pareia sozinho no primeiro
    /// boot, sem operador digitar codigo de 6 digitos.
    ///
    /// Server precisa de 3 env vars (ou seção `AppProvisioning` em
    /// appsettings):
    ///   <c>AppProvisioning:Secret</c>     — token compartilhado (>= 32 chars; mais curto desliga o endpoint)
    ///   <c>AppProvisioning:EmpresaId</c>  — Guid da empresa default
    ///   <c>AppProvisioning:LojaId</c>     — Guid da loja default
    /// Se qualquer uma faltar, retorna 503. Comparação do secret é
    /// time-constant. Rate limit `mobile-anonymous` cobre brute-force.
    /// Idempotente: mesmo deviceId chamando 2x rotaciona apiKey sem duplicar (o "Desparear" do
    /// Diagnóstico depende disso). #2367: como o secret vem embutido no APK, a rotação de um aparelho
    /// ativo fica limitada a 1 a cada 10 min (429) e avisa a dona no sino.
    /// </summary>
    [HttpPost("pair-auto")]
    [AllowAnonymous]
    [Microsoft.AspNetCore.RateLimiting.EnableRateLimiting("mobile-anonymous")]
    public async Task<ActionResult<PairResponse>> PairAuto(
        [FromBody] PairAutoRequest req,
        CancellationToken ct)
    {
        if (req == null) return BadRequest(new { error = "payload obrigatório" });
        if (string.IsNullOrWhiteSpace(req.ProvisioningSecret))
            return BadRequest(new { error = "provisioningSecret obrigatório" });
        if (string.IsNullOrWhiteSpace(req.DeviceId))
            return BadRequest(new { error = "deviceId obrigatório" });

        var expectedSecret = _appConfig["AppProvisioning:Secret"];
        var empresaIdStr   = _appConfig["AppProvisioning:EmpresaId"];
        var lojaIdStr      = _appConfig["AppProvisioning:LojaId"];

        if (string.IsNullOrWhiteSpace(expectedSecret)
            || string.IsNullOrWhiteSpace(empresaIdStr)
            || string.IsNullOrWhiteSpace(lojaIdStr))
        {
            _log.LogWarning("pair-auto chamado mas AppProvisioning não configurado no server");
            return StatusCode(503, new { error = "auto-provisioning desabilitado neste servidor" });
        }

        if (expectedSecret.Trim().Length < TamanhoMinimoSegredo)
        {
            _log.LogWarning("pair-auto desligado: AppProvisioning:Secret tem menos de {Minimo} caracteres", TamanhoMinimoSegredo);
            return StatusCode(503, new { error = "auto-provisioning desabilitado neste servidor" });
        }

        if (!Guid.TryParse(empresaIdStr, out var empresaId) || !Guid.TryParse(lojaIdStr, out var lojaId))
            return StatusCode(500, new { error = "AppProvisioning EmpresaId/LojaId mal configurados" });

        // Time-constant comparison pra mitigar timing attack na descoberta do secret.
        var providedBytes = System.Text.Encoding.UTF8.GetBytes(req.ProvisioningSecret.Trim());
        var expectedBytes = System.Text.Encoding.UTF8.GetBytes(expectedSecret.Trim());
        if (providedBytes.Length != expectedBytes.Length
            || !CryptographicOperations.FixedTimeEquals(providedBytes, expectedBytes))
        {
            _log.LogWarning("pair-auto recebido com secret inválido ip={IP}", HttpContext.Connection.RemoteIpAddress);
            return Unauthorized(new { error = "provisioning token inválido" });
        }

        // Secret válido: o tenant é o da config do servidor (RLS tenant_isolation, #2180).
        _db.SetMobileTenantContext(empresaId);

        // Valida loja existe e pertence à empresa configurada.
        // IgnoreQueryFilters: endpoint anônimo (sem JWT) então o Global Query Filter
        // tenant veria CurrentTenantId=Guid.Empty e descartaria tudo. A validação
        // cross-tenant aqui é segura porque (a) secret bate, (b) empresaId/lojaId
        // vêm de env vars no server.
        var loja = await _db.Set<Loja>().IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(l => l.Id == lojaId && l.EmpresaId == empresaId, ct);
        if (loja == null)
        {
            _log.LogWarning("pair-auto: loja {LojaId}/empresa {EmpresaId} configurada não existe", lojaId, empresaId);
            return StatusCode(500, new { error = "loja default configurada não existe" });
        }
        if (!loja.Ativa)
            return StatusCode(503, new { error = "loja default desativada" });

        var deviceFromApp = req.DeviceId.Trim();
        var apiKey = GenerateApiKey();
        var apiKeyHash = TokenHashHelper.ComputeSha256Hash(apiKey);
        var now = DateTime.UtcNow;
        var labelFinal = !string.IsNullOrWhiteSpace(req.Label) ? req.Label! : "auto-provisioned";

        // Idempotente: se mesmo deviceId já existe e não foi revogado, rotaciona apiKey
        // (re-install do APK, troca de aparelho com mesmo install token, etc).
        // Bypass de RLS (#2180) só neste lookup: o conflito com outra empresa precisa enxergar o
        // device de qualquer tenant; as gravações seguem com o tenant da config.
        MobileDevice? existing;
        using (_db.UseRowLevelSecurityBypass())
        {
            existing = await _db.Set<MobileDevice>().IgnoreQueryFilters()
                .FirstOrDefaultAsync(d => d.Id == deviceFromApp, ct);
        }

        if (existing != null)
        {
            if (existing.EmpresaId != empresaId)
                return Conflict(new { error = "dispositivo já pertence a outra empresa" });
            if (existing.Revoked)
                return Conflict(new { error = "dispositivo revogado, gere um novo código no painel" });
            if (existing.PairedAt > now - IntervaloMinimoRotacao)
            {
                _log.LogWarning("pair-auto: rotação recusada, aparelho {DeviceId} pareado há menos de {Minutos} min",
                    existing.Id, IntervaloMinimoRotacao.TotalMinutes);
                return StatusCode(StatusCodes.Status429TooManyRequests,
                    new { error = "aparelho pareado há pouco, aguarde alguns minutos e tente de novo" });
            }

            existing.ApiKeyHash = apiKeyHash;
            existing.EmpresaId = empresaId;
            existing.LojaId = lojaId;
            existing.PairingCode = null;
            existing.PairingExpiresAt = null;
            existing.PairedAt = now;
            existing.LastSeenAt = now;
            existing.LastSeenIp = HttpContext.Connection.RemoteIpAddress?.ToString();
            existing.UpdatedAt = now;
            var nomeAntesDaTroca = existing.Label ?? existing.Id;
            if (!string.IsNullOrWhiteSpace(req.Label)) existing.Label = req.Label;
            _db.Set<Notificacao>().Add(Notificacao.Criar(
                empresaId,
                TipoAlertaEstoque.AvisoOperacional,
                "Aparelho reconectado",
                $"A chave do aparelho '{nomeAntesDaTroca}' foi trocada pelo pareamento automático. Se não foi você, revogue o aparelho no painel.",
                SeveridadeNotificacao.Alta));
            // Endpoint anônimo: sem tenant na conexão, a policy RLS da notificação recusaria o INSERT.
            using (_db.UseRowLevelSecurityBypass())
                await _db.SaveChangesAsync(ct);

            _log.LogInformation("Device re-auto-pareado: id={DeviceId} empresa={EmpresaId} loja={LojaId}",
                existing.Id, empresaId, lojaId);

            var (empresaNomeRe, lojaNomeRe) = await NomesEmpresaELojaAsync(empresaId, lojaId, ct);
            return Ok(new PairResponse(
                DeviceId: existing.Id,
                ApiKey: apiKey,
                EmpresaId: existing.EmpresaId,
                LojaId: existing.LojaId,
                Label: existing.Label,
                DefaultOperatorName: existing.DefaultOperatorName,
                PairedAt: existing.PairedAt!.Value,
                EmpresaNome: empresaNomeRe,
                LojaNome: lojaNomeRe
            ));
        }

        var device = new MobileDevice
        {
            Id = deviceFromApp,
            ApiKeyHash = apiKeyHash,
            EmpresaId = empresaId,
            LojaId = lojaId,
            PairedByUserId = null,
            Label = labelFinal,
            PairingCode = null,
            PairingExpiresAt = null,
            PairedAt = now,
            LastSeenAt = now,
            LastSeenIp = HttpContext.Connection.RemoteIpAddress?.ToString(),
            CreatedAt = now,
            UpdatedAt = now
        };
        _db.Set<MobileDevice>().Add(device);
        await _db.SaveChangesAsync(ct);

        _log.LogInformation("Device auto-pareado: id={DeviceId} empresa={EmpresaId} loja={LojaId} label={Label}",
            device.Id, empresaId, lojaId, labelFinal);

        var (empresaNomeNovo, lojaNomeNovo) = await NomesEmpresaELojaAsync(empresaId, lojaId, ct);
        return Ok(new PairResponse(
            DeviceId: device.Id,
            ApiKey: apiKey,
            EmpresaId: empresaId,
            LojaId: lojaId,
            Label: device.Label,
            DefaultOperatorName: null,
            PairedAt: now,
            EmpresaNome: empresaNomeNovo,
            LojaNome: lojaNomeNovo
        ));
    }

    /// <summary>
    /// #1474: nome da empresa (fantasia, senão razão) e da loja para o PWA trocar o
    /// "Minha empresa" do topo logo após parear. Endpoint anônimo: fixa o tenant do
    /// device antes de ler a loja (RLS tenant_isolation). Falha aqui não derruba o
    /// pareamento; o app só segue sem o nome.
    /// </summary>
    private async Task<(string? EmpresaNome, string? LojaNome)> NomesEmpresaELojaAsync(
        Guid empresaId, Guid lojaId, CancellationToken ct)
    {
        try
        {
            _db.SetMobileTenantContext(empresaId);
            var empresa = await _db.Set<Empresa>().IgnoreQueryFilters().AsNoTracking()
                .Where(e => e.Id == empresaId)
                .Select(e => new { e.Nome, e.NomeFantasia })
                .FirstOrDefaultAsync(ct);
            var lojaNome = await _db.Set<Loja>().IgnoreQueryFilters().AsNoTracking()
                .Where(l => l.Id == lojaId && l.EmpresaId == empresaId)
                .Select(l => l.Nome)
                .FirstOrDefaultAsync(ct);
            var empresaNome = empresa is null ? null
                : string.IsNullOrWhiteSpace(empresa.NomeFantasia) ? empresa.Nome : empresa.NomeFantasia;
            return (empresaNome, lojaNome);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Pareamento sem nome de empresa/loja empresa={EmpresaId} loja={LojaId}", empresaId, lojaId);
            return (null, null);
        }
    }

    /// <summary>Web autenticado — lista devices pareados de uma empresa.</summary>
    [HttpGet]
    [Authorize(Policy = "Gerente")]
    public async Task<ActionResult<DeviceSummary[]>> List(
        [FromQuery] Guid empresaId,
        CancellationToken ct)
    {
        if (empresaId == Guid.Empty) return BadRequest(new { error = "empresaId obrigatório" });
        // Auditoria 2026-04-30 (CRITICAL fix): só listo devices da empresa do usuário.
        if (!RequestedEmpresaMatchesCurrentUser(empresaId)) return Forbid();

        var devices = await _db.Set<MobileDevice>()
            .AsNoTracking()
            .Where(d => d.EmpresaId == empresaId)
            .OrderBy(d => d.Revoked).ThenByDescending(d => d.LastSeenAt ?? d.CreatedAt)
            .ToListAsync(ct);

        var summaries = devices.Select(d => new DeviceSummary(
            Id: d.Id,
            Label: d.Label,
            EmpresaId: d.EmpresaId,
            LojaId: d.LojaId,
            DefaultOperatorName: d.DefaultOperatorName,
            PairedAt: d.PairedAt,
            LastSeenAt: d.LastSeenAt,
            LastSeenIp: d.LastSeenIp,
            Revoked: d.Revoked,
            RevokedAt: d.RevokedAt,
            // Pendente = ainda tem código de pareamento ativo; útil pra UI
            // mostrar "aguardando app conectar".
            PendingPair: d.PairingCode != null,
            AppVersion: d.AppVersion,
            BundleVersion: d.BundleVersion,
            CacheVersion: d.CacheVersion,
            QueueSize: d.QueueSize,
            PullCursor: d.PullCursor,
            LastPullAt: d.LastPullAt,
            LastPushAt: d.LastPushAt,
            LastPushTamanho: d.LastPushTamanho,
            LastPushAtrasoMs: d.LastPushAtrasoMs,
            LastPushReenviadas: d.LastPushReenviadas,
            ConferenciaEm: d.ConferenciaEm,
            ConferenciaIgual: Services.ConferenciaDoAparelho.TodosIguais(d.Conferencia)
        )).ToArray();

        return Ok(summaries);
    }

    /// <summary>
    /// Conjunto de comandos remotos que o servidor sabe enfileirar e o PWA sabe executar.
    /// Manter sincronizado com o switch em <c>sync.js > executeRemoteCommand</c>.
    ///
    /// <list type="bullet">
    ///   <item><c>flush_now</c> — drena fila de mutations imediatamente.</item>
    ///   <item><c>pull_now</c> — busca atualizações do servidor agora.</item>
    ///   <item><c>reload</c> — recarrega a página (após flush).</item>
    ///   <item><c>message</c> — exibe toast com texto vindo do payload.</item>
    ///   <item><c>pwa_update</c> — força atualização do PWA: limpa caches, dispara
    ///         <c>swReg.update()</c> e recarrega assim que o novo SW assume.
    ///         É a primitiva que o gestor usa pra fazer "atualização pelo web".</item>
    ///   <item><c>clear_cache</c> — limpa caches do SW sem reload (debug).</item>
    /// </list>
    /// </summary>
    private static readonly HashSet<string> AllowedCommandTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "flush_now", "pull_now", "reload", "message", "pwa_update", "clear_cache"
    };

    /// <summary>
    /// Onda 4 — Web autenticado: enfileira um comando remoto pro device.
    /// Lista de tipos válidos em <see cref="AllowedCommandTypes"/>.
    /// Device executa na próxima chamada de /sync, /sync/pull ou via SSE realtime.
    /// </summary>
    [HttpPost("{id}/commands")]
    [Authorize(Policy = "Gerente")]
    public async Task<ActionResult<object>> EnqueueCommand(
        string id,
        [FromBody] EnqueueCommandRequest req,
        CancellationToken ct)
    {
        if (req == null || string.IsNullOrWhiteSpace(req.CommandType))
            return BadRequest(new { error = "commandType obrigatório" });

        // Auditoria 2026-04-30 (CRITICAL fix): só comanda devices da própria empresa.
        if (!await DeviceBelongsToCurrentTenantAsync(id, ct)) return Forbid();
        if (_currentUser.Nivel == NivelAcesso.SuperAdmin) await _db.UsarEmpresaDoAparelhoAsync(id, ct);

        var device = await _db.Set<MobileDevice>().AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, ct);
        if (device == null) return NotFound();
        if (device.Revoked) return BadRequest(new { error = "device revogado" });

        if (!AllowedCommandTypes.Contains(req.CommandType))
            return BadRequest(new { error = "commandType inválido. Use: " + string.Join(", ", AllowedCommandTypes) });

        var cmd = new DeviceCommand
        {
            Id = Guid.NewGuid(),
            DeviceId = id,
            EmpresaId = device.EmpresaId,
            CommandType = req.CommandType.ToLowerInvariant(),
            PayloadJson = req.PayloadJson,
            CreatedAt = DateTime.UtcNow,
            CreatedByUserId = ResolveUserId(),
            ExpiresAt = DateTime.UtcNow.AddHours(24)
        };
        _db.Set<DeviceCommand>().Add(cmd);
        await _db.SaveChangesAsync(ct);

        _log.LogInformation("Comando enfileirado: {Cmd} pra device {DeviceId} by {User}",
            cmd.CommandType, id, cmd.CreatedByUserId);
        return Ok(new { id = cmd.Id, commandType = cmd.CommandType, expiresAt = cmd.ExpiresAt });
    }

    /// <summary>
    /// Onda 9 — Broadcast de comando para múltiplos devices duma empresa/loja.
    ///
    /// Usado principalmente pra "forçar atualização pelo web": o gestor empurra
    /// pwa_update pra todos os devices de uma vez. Ignora devices revogados.
    /// Filtra por <c>lojaId</c> opcional. Retorna quantos comandos foram enfileirados.
    /// </summary>
    [HttpPost("broadcast")]
    [Authorize(Policy = "Gerente")]
    public async Task<ActionResult<object>> BroadcastCommand(
        [FromBody] BroadcastCommandRequest req,
        CancellationToken ct)
    {
        if (req == null || string.IsNullOrWhiteSpace(req.CommandType))
            return BadRequest(new { error = "commandType obrigatório" });
        if (req.EmpresaId == Guid.Empty)
            return BadRequest(new { error = "empresaId obrigatório" });

        if (!RequestedEmpresaMatchesCurrentUser(req.EmpresaId)) return Forbid();
        if (!AllowedCommandTypes.Contains(req.CommandType))
            return BadRequest(new { error = "commandType inválido. Use: " + string.Join(", ", AllowedCommandTypes) });

        var devicesQ = _db.Set<MobileDevice>().AsNoTracking()
            .Where(d => d.EmpresaId == req.EmpresaId && !d.Revoked && d.PairingCode == null);
        if (req.LojaId.HasValue && req.LojaId != Guid.Empty)
            devicesQ = devicesQ.Where(d => d.LojaId == req.LojaId);

        var deviceIds = await devicesQ.Select(d => d.Id).ToListAsync(ct);
        if (deviceIds.Count == 0)
            return Ok(new { enqueued = 0, deviceIds = Array.Empty<string>() });

        var now = DateTime.UtcNow;
        var userId = ResolveUserId();
        var cmdType = req.CommandType.ToLowerInvariant();
        var expires = now.AddHours(24);

        var cmds = deviceIds.Select(did => new DeviceCommand
        {
            Id = Guid.NewGuid(),
            DeviceId = did,
            EmpresaId = req.EmpresaId,
            CommandType = cmdType,
            PayloadJson = req.PayloadJson,
            CreatedAt = now,
            CreatedByUserId = userId,
            ExpiresAt = expires
        }).ToList();

        _db.Set<DeviceCommand>().AddRange(cmds);
        await _db.SaveChangesAsync(ct);

        _log.LogInformation(
            "Broadcast {Cmd}: {Count} device(s) na empresa {EmpresaId} loja {LojaId} by {User}",
            cmdType, cmds.Count, req.EmpresaId, req.LojaId, userId);

        return Ok(new { enqueued = cmds.Count, deviceIds });
    }

    /// <summary>
    /// Onda 6 — App pareado pega lista de lojas da empresa pra trocar.
    /// Apenas lojas <c>Ativa</c>. Empresa do device é a única visível.
    /// </summary>
    [HttpGet("me/lojas-disponiveis")]
    [MobileApiKey]
    public async Task<ActionResult<LojaDisponivelDto[]>> ListarLojasDisponiveis(CancellationToken ct)
    {
        var device = HttpContext.GetMobileDevice();
        if (device == null) return Unauthorized(new { error = "device não pareado" });

        var lojas = await _db.Set<Loja>().AsNoTracking()
            .Where(l => l.EmpresaId == device.EmpresaId && l.Ativa)
            .OrderBy(l => l.Nome)
            .Select(l => new LojaDisponivelDto(
                l.Id, l.Nome, l.Descricao, l.Endereco, l.Id == device.LojaId
            ))
            .ToListAsync(ct);

        return Ok(lojas);
    }

    /// <summary>
    /// Onda 6 — Operador troca a loja do próprio device. Empresa fixa.
    /// Audita a mudança em <c>created_by_user_id</c>=null + log.
    /// </summary>
    [HttpPost("me/switch-loja")]
    [MobileApiKey]
    public async Task<IActionResult> SwitchLoja(
        [FromBody] SwitchLojaRequest req,
        CancellationToken ct)
    {
        var device = HttpContext.GetMobileDevice();
        if (device == null) return Unauthorized(new { error = "device não pareado" });
        if (req == null || req.LojaId == Guid.Empty)
            return BadRequest(new { error = "lojaId obrigatório" });
        if (req.LojaId == device.LojaId)
            return Ok(new { changed = false });

        // Valida que a loja pertence à empresa do device + está ativa.
        var loja = await _db.Set<Loja>().AsNoTracking()
            .FirstOrDefaultAsync(l => l.Id == req.LojaId && l.EmpresaId == device.EmpresaId && l.Ativa, ct);
        if (loja == null)
            return BadRequest(new { error = "loja não encontrada nesta empresa ou inativa" });

        // Atualiza via SQL pra evitar tracking issues (device veio AsNoTracking).
        var oldLojaId = device.LojaId;
        await _db.Database.ExecuteSqlInterpolatedAsync($@"
            UPDATE mobile_devices
            SET loja_id = {loja.Id},
                updated_at = {DateTime.UtcNow}
            WHERE ""Id"" = {device.Id}", ct);

        _log.LogInformation("Device {DeviceId} trocou de loja {Old} → {New} ({LojaNome})",
            device.Id, oldLojaId, loja.Id, loja.Nome);

        return Ok(new { changed = true, lojaId = loja.Id, lojaNome = loja.Nome });
    }

    /// <summary>Web autenticado — revoga device. App correspondente para de funcionar.</summary>
    [HttpDelete("{id}")]
    [Authorize(Policy = "Gerente")]
    public async Task<IActionResult> Revoke(string id, CancellationToken ct)
    {
        // Auditoria 2026-04-30 (CRITICAL fix): só revoga devices da própria empresa.
        if (!await DeviceBelongsToCurrentTenantAsync(id, ct)) return Forbid();

        return await _db.ExecuteInTransactionSemRetryAsync<IActionResult>(async token =>
        {
            // A autorização acima já limitou o gerente à própria empresa. O SuperAdmin revoga aparelho de
            // outra (#2184), que a RLS de mobile_devices (#2180) esconderia: bypass só nesta transação,
            // com leitura e escrita presas ao id do aparelho.
            await using var rlsDoAparelho = await _db.UseRowLevelSecurityBypassAsync(token);
            var device = await _db.Set<MobileDevice>()
                .FromSqlInterpolated($"SELECT * FROM mobile_devices WHERE \"Id\" = {id} FOR UPDATE").SingleOrDefaultAsync(token);
            if (device == null) return NotFound();
            var agora = DateTime.UtcNow;
            // SuperAdmin pode revogar outro tenant: autorização acima, escrita limitada ao aparelho e empresa dele.
            await using (await _db.UseRowLevelSecurityBypassAsync(token))
            {
                var familias = _db.Set<SessaoNativa>().IgnoreQueryFilters()
                    .Where(s => s.DispositivoId == id && s.EmpresaId == device.EmpresaId);
                await familias.Where(s => s.RevogadaEm == null).ExecuteUpdateAsync(s => s.SetProperty(x => x.RevogadaEm, agora), token);
                await _db.Set<RefreshToken>().Where(r => !r.Revogado && familias.Any(s => s.Id == r.SessaoNativaId))
                    .ExecuteUpdateAsync(r => r.SetProperty(x => x.Revogado, true).SetProperty(x => x.RevogadoEm, agora), token);
            }
            device.Revoked = true;
            device.RevokedAt = agora;
            device.RevokedByUserId = ResolveUserId();
            device.UpdatedAt = agora;
            await _db.SaveChangesAsync(token);
            _log.LogInformation("Device revogado: id={DeviceId} by={UserId}", id, device.RevokedByUserId);
            return NoContent();
        }, ct);
    }

    // ---------- Helpers ----------

    private Guid? ResolveUserId()
    {
        var sub = User.FindFirstValue("sub")
                  ?? User.FindFirstValue(ClaimTypes.NameIdentifier);
        return Guid.TryParse(sub, out var g) ? g : null;
    }

    /// <summary>Código de 6 dígitos pseudo-aleatório (entropia ~20 bits, suficiente pra short-lived).</summary>
    private static string GeneratePairingCode()
    {
        var bytes = RandomNumberGenerator.GetBytes(4);
        var n = BitConverter.ToUInt32(bytes, 0) % 1_000_000u;
        return n.ToString("D6");
    }

    /// <summary>API key opaca de 32 bytes em base64url (43 chars). Inclui prefixo legível pra debug.</summary>
    private static string GenerateApiKey()
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        var b64 = Convert.ToBase64String(bytes)
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return "mk_" + b64;
    }
}

// ---------- DTOs ----------

public record CreatePairCodeRequest(
    Guid EmpresaId,
    Guid LojaId,
    string? DeviceId,
    string? Label,
    string? DefaultOperatorName
);

public record PairCodeResponse(string PairingCode, DateTime ExpiresAt, string DeviceRecordId);

public record PairRequest(string PairingCode, string DeviceId, string? Label);

public record PairAutoRequest(string ProvisioningSecret, string DeviceId, string? Label);

public record PairSessionRequest(string DispositivoId, Guid? LojaId = null, string? Label = null);

public record PairResponse(
    string DeviceId,
    string ApiKey,
    Guid EmpresaId,
    Guid LojaId,
    string? Label,
    string? DefaultOperatorName,
    DateTime PairedAt,
    // #1474: o PWA usa para trocar o "Minha empresa" do topo apos parear.
    string? EmpresaNome = null,
    string? LojaNome = null
);

public record DeviceSummary(
    string Id,
    string? Label,
    Guid EmpresaId,
    Guid LojaId,
    string? DefaultOperatorName,
    DateTime? PairedAt,
    DateTime? LastSeenAt,
    string? LastSeenIp,
    bool Revoked,
    DateTime? RevokedAt,
    bool PendingPair,
    string? AppVersion = null,
    string? BundleVersion = null,
    string? CacheVersion = null,
    int? QueueSize = null,
    long? PullCursor = null,
    DateTime? LastPullAt = null,
    DateTime? LastPushAt = null,
    int? LastPushTamanho = null,
    long? LastPushAtrasoMs = null,
    int? LastPushReenviadas = null,
    DateTime? ConferenciaEm = null,
    bool? ConferenciaIgual = null
);

/// <summary>Onda 4 — request pra enfileirar comando remoto.</summary>
public record EnqueueCommandRequest(string CommandType, string? PayloadJson);

/// <summary>Onda 9 — request pra broadcast (todos os devices de uma empresa/loja).</summary>
public record BroadcastCommandRequest(
    Guid EmpresaId,
    Guid? LojaId,
    string CommandType,
    string? PayloadJson
);

/// <summary>Onda 6 — item da lista de lojas disponíveis pro device.</summary>
public record LojaDisponivelDto(
    Guid Id, string Nome, string? Descricao, string? Endereco, bool Atual
);

/// <summary>Onda 6 — request pra trocar de loja.</summary>
public record SwitchLojaRequest(Guid LojaId);
