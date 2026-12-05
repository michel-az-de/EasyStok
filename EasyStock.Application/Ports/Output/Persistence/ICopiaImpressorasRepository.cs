namespace EasyStock.Application.Ports.Output.Persistence;

/// <summary>
/// #3638: aparelhos pareados da loja e o perfil de impressora que cada um guardou no último backup.
/// Entidade do módulo mobile não entra no filtro global de empresa, então empresa e loja vão escritas em toda
/// consulta: aparelho de outra loja ou de outra empresa responde como inexistente.
/// </summary>
public interface ICopiaImpressorasRepository
{
    /// <summary>Aparelhos da mesma empresa e loja, fora o que está pedindo, do mais usado para o menos.</summary>
    Task<IReadOnlyList<AparelhoDaLoja>> ListarAparelhosAsync(
        Guid empresaId, Guid lojaId, string deviceIdAtual, int limite, CancellationToken ct = default);

    /// <summary><c>null</c> quando o aparelho não é desta loja, foi revogado ou não existe.</summary>
    Task<AparelhoDaLoja?> ObterAparelhoAsync(
        Guid empresaId, Guid lojaId, string deviceId, CancellationToken ct = default);

    /// <summary>
    /// Só o perfil de impressora do último backup de cada aparelho, nunca o snapshot inteiro — ele tem
    /// clientes, pedidos e caixa, e chega a megabytes. Aparelho sem backup fica fora do resultado.
    /// A loja é a da captura, lida do próprio backup: aparelho que trocou de loja não entrega o perfil
    /// que guardou enquanto estava na outra.
    /// </summary>
    Task<IReadOnlyList<PerfilDeAparelho>> ListarUltimosPerfisAsync(
        Guid empresaId, Guid lojaId, IReadOnlyCollection<string> deviceIds, CancellationToken ct = default);

    /// <summary>O mesmo de um aparelho só. <c>null</c> quando ele nunca enviou backup nesta loja.</summary>
    Task<PerfilDeAparelho?> ObterUltimoPerfilAsync(
        Guid empresaId, Guid lojaId, string deviceId, CancellationToken ct = default);
}

/// <param name="Label">Nome que a loja deu ao aparelho; pode ser nulo.</param>
public sealed record AparelhoDaLoja(string DeviceId, string? Label);

/// <param name="PerfilJson">O <c>cdb-impressoras.v2</c> como texto, ou <c>null</c> se o backup não tinha a chave.</param>
public sealed record PerfilDeAparelho(string DeviceId, string? PerfilJson, DateTime CapturadoEm);
