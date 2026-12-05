namespace EasyStock.Application.Ports.Output.Persistence;

/// <summary>
/// #3638: aparelhos pareados da loja e o backup mais recente de cada um, de onde sai o perfil de impressora.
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

    /// <summary>O backup mais recente do aparelho, ou <c>null</c> se ele nunca enviou nenhum.</summary>
    Task<BackupDoAparelho?> ObterUltimoBackupAsync(
        Guid empresaId, string deviceId, CancellationToken ct = default);
}

/// <param name="Label">Nome que a loja deu ao aparelho; pode ser nulo.</param>
public sealed record AparelhoDaLoja(string DeviceId, string? Label);

public sealed record BackupDoAparelho(string SnapshotJson, DateTime CriadoEm);
