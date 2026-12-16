using System.Text.Json;
using EasyStock.Application.Ports.Output.Notifications;
using EasyStock.Domain.Enums.Notifications;
using Microsoft.Extensions.Configuration;
using EasyStock.Domain.ValueObjects;

namespace EasyStock.Application.Services.Auth;

/// <summary>
/// A regra única da troca de contato do usuário (N4): senha atual exigida (a errada conta como falha de login e responde
/// 403, não 401), troca de e-mail em duas etapas (<c>Usuario.EmailPendente</c>, confirmação no endereço novo, aviso mascarado
/// no antigo) e aviso de contato alterado. Serve ao <c>PATCH api/auth/me</c>, ao <c>PUT api/auth/me/telefone</c> e ao
/// <c>PUT api/usuarios/{id}</c> do Admin, para os três não divergirem. Não faz commit: o use case que chama faz.
/// </summary>
public sealed class TrocaDeContatoService(
    IUsuarioRepository usuarios,
    IEmailConfirmationTokenRepository tokens,
    INotificadorService notificador,
    IEmpresaPadraoResolver empresaPadrao,
    ITenantContextAccessor tenantContext,
    ICurrentUserAccessor usuarioAtual,
    IPasswordHasher passwordHasher,
    IConfiguration configuration,
    TimeProvider relogio,
    ILogger<TrocaDeContatoService> logger)
{
    /// <summary>Validade do link de confirmação do endereço novo (a de <c>EmailConfirmationToken.Criar</c>).</summary>
    public const int ValidadeDoLinkEmHoras = 24;

    /// <summary>
    /// A empresa em que nasce o evento: a do token e, sem empresa (SuperAdmin), a empresa padrão da plataforma (N13), com o
    /// tenant ligado no escopo. Chame antes de ler ou gravar, e falha cedo quando não há onde publicar.
    /// </summary>
    public async Task<Guid> ResolverEmpresaDoEventoAsync(CancellationToken ct = default)
    {
        if (usuarioAtual.EmpresaId != Guid.Empty) return usuarioAtual.EmpresaId;

        var padrao = await empresaPadrao.ResolverAsync(ct);
        if (padrao is { } id && id != Guid.Empty)
        {
            tenantContext.SetCurrentTenant(id);
            return id;
        }

        logger.LogWarning(
            "Troca de contato sem empresa: o token não traz empresa e {Chave} não resolve.", EmpresaPadraoResolver.Chave);
        throw new UseCaseValidationException(
            "EMPRESA_PADRAO_NAO_RESOLVIDA",
            $"Sem empresa no token e sem empresa padrão: configure {EmpresaPadraoResolver.Chave} (CNPJ ou nome exato).");
    }

    /// <summary>
    /// Exige a senha atual. Ausente, ou com a conta bloqueada, ou errada: <see cref="UsuarioNaoAutorizadoException"/> (403).
    /// A tentativa é reservada num UPDATE atômico antes do hash (#3837, como <c>ConferenciaDaSenhaAtual</c>): cinco erradas
    /// bloqueiam por 15 minutos mesmo em rajada, e a reserva já grava a falha, então nada é gravado de novo. Com a senha certa
    /// a reserva é devolvida na hora, porque o use case que chama pode retornar ou lançar sem commit.
    /// </summary>
    public async Task ExigirSenhaAtualAsync(Usuario usuario, string? senhaAtual)
    {
        if (string.IsNullOrWhiteSpace(senhaAtual))
            throw new UsuarioNaoAutorizadoException("Informe a senha atual para trocar o contato.");

        if (usuario.EstaBloqueado() || !await usuarios.ReservarTentativaDeSenhaAsync(usuario.Id, relogio.GetUtcNow().UtcDateTime))
            throw new UsuarioNaoAutorizadoException("Conta temporariamente bloqueada por tentativas de senha. Tente mais tarde.");

        if (!passwordHasher.Verify(senhaAtual, usuario.SenhaHash))
        {
            logger.LogWarning("Senha atual incorreta na troca de contato do usuario {UsuarioId}", usuario.Id);
            throw new UsuarioNaoAutorizadoException("Senha atual incorreta.");
        }

        await usuarios.DevolverTentativaDeSenhaAsync(usuario.Id);
        // A entidade em memória segue o banco: o UpdateAsync do chamador não regrava o contador antigo.
        usuario.ResetarTentativasFalha();
    }

    /// <summary>
    /// Pede a troca de e-mail: valida o formato e a unicidade, grava <c>EmailPendente</c> (o <c>Email</c> e a confirmação
    /// ficam como estão), apaga os tokens de confirmação anteriores (o link só vale para o pendente mais recente) e
    /// enfileira a confirmação para o endereço NOVO e o aviso, com o endereço novo mascarado, para o ANTIGO.
    /// </summary>
    public async Task SolicitarTrocaDeEmailAsync(
        Usuario usuario, string novoEmail, Guid empresaId, CancellationToken ct = default)
    {
        EmailValidator.EnsureValidDeUsuario(novoEmail);
        var novo = novoEmail.Trim();

        var existente = await usuarios.GetByEmailAsync(novo);
        if (existente is not null && existente.Id != usuario.Id)
            throw new UseCaseValidationException("Email ja cadastrado.");

        // Sem link ninguém confirma: recusa antes de gravar, como no convite.
        var token = Guid.NewGuid().ToString();
        var link = LinkConfirmacaoEmail.Montar(configuration, token);
        if (link is null)
        {
            logger.LogError(
                "Troca de e-mail sem base de link: configure {Chave} ou uma origem em Auth:TrustedLinkOrigins.", LinkConfirmacaoEmail.Chave);
            throw new UseCaseValidationException(
                "CONFIRMACAO_SEM_LINK", $"Não há link seguro para confirmar o e-mail: configure {LinkConfirmacaoEmail.Chave}.");
        }

        var emailAntigo = usuario.Email;
        usuario.SolicitarTrocaDeEmail(novo);
        await usuarios.UpdateAsync(usuario);

        // Um novo pedido invalida o link anterior.
        await tokens.DeleteAllByUsuarioIdAsync(usuario.Id);
        await tokens.AddAsync(EmailConfirmationToken.Criar(
            usuario.Id, TokenHashHelper.ComputeSha256Hash(token), usuarioAtual.Ip, usuarioAtual.UserAgent));

        await notificador.EnfileirarEventoAsync(
            TipoEventoNotificacao.ConfirmacaoEmail, empresaId,
            Serializar(new Dictionary<string, object?>
            {
                ["nome"] = usuario.Nome,
                ["email"] = novo,
                ["link_confirmacao"] = link,
                ["expira_em_horas"] = ValidadeDoLinkEmHoras,
            }), ct: ct);

        await AvisarContatoAlteradoAsync(usuario, emailAntigo, "e-mail", MascararEmail(novo), empresaId, ct);
    }

    /// <summary>Enfileira o aviso de contato alterado (<c>ContatoAlterado</c>, categoria Segurança) para <paramref name="emailDoAviso"/>.</summary>
    public async Task AvisarContatoAlteradoAsync(
        Usuario usuario, string emailDoAviso, string contato, string novoMascarado, Guid empresaId, CancellationToken ct = default)
    {
        await notificador.EnfileirarEventoAsync(
            TipoEventoNotificacao.ContatoAlterado, empresaId,
            Serializar(new Dictionary<string, object?>
            {
                ["nome"] = usuario.Nome,
                ["email"] = emailDoAviso,
                ["contato"] = contato,
                ["novo_mascarado"] = novoMascarado,
                ["quando"] = FormatarInstante(relogio.GetUtcNow().UtcDateTime),
            }), ct: ct);
    }

    /// <summary><c>maria@casadababa.com</c> vira <c>m***@casadababa.com</c>: o aviso nunca revela o endereço novo inteiro.</summary>
    public static string MascararEmail(string email)
    {
        var arroba = email.IndexOf('@');
        if (arroba <= 0) return "***";
        return $"{email[0]}***{email[arroba..]}";
    }

    /// <summary><c>+5511997573992</c> vira <c>+55 11 *****-3992</c>: só o final e o DDD aparecem.</summary>
    public static string MascararTelefone(string e164)
    {
        var digitos = TelefoneE164.SoDigitos(e164);
        return digitos.Length < 6 ? "***" : $"+{digitos[..2]} {digitos[2..4]} *****-{digitos[^4..]}";
    }

    private static string Serializar(Dictionary<string, object?> payload) => JsonSerializer.Serialize(payload);

    private static string FormatarInstante(DateTime utc) => HorarioBrasil.Formatar(utc);
}
