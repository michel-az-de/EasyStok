namespace EasyStock.Application.Services.Auth;

/// <summary>
/// #3761: confere a senha atual de quem troca a própria senha com a mesma contagem e o mesmo bloqueio do login
/// (#1781). Sem isso, um JWT emprestado ou roubado adivinha a senha em laço, sem limite.
/// </summary>
public static class ConferenciaDaSenhaAtual
{
    /// <summary>
    /// <c>true</c> só com a conta livre, a tentativa reservada e a senha certa; então zera o contador. Conta
    /// bloqueada nem chega ao hash. A falha já ficou gravada pela reserva atômica.
    /// </summary>
    public static async Task<bool> ConfereAsync(
        this IUsuarioRepository usuarios, IPasswordHasher hasher, Domain.Entities.Usuario usuario, string senhaAtual)
    {
        if (usuario.EstaBloqueado()
            || !await usuarios.ReservarTentativaDeSenhaAsync(usuario.Id, DateTime.UtcNow)
            || !hasher.Verify(senhaAtual, usuario.SenhaHash))
            return false;

        // A troca grava a entidade inteira: o contador zerado aqui vai junto e desfaz a reserva.
        usuario.ResetarTentativasFalha();
        return true;
    }
}
