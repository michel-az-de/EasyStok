using System.Security.Cryptography;
using System.Text;
using EasyStock.Api.Authentication;
using EasyStock.Application.UseCases.Common;
using EasyStock.Domain.Entities.Mobile;
using EasyStock.Infra.Postgre.Data;

namespace EasyStock.Api.Mobile.Security;

/// <summary>
/// Resolve o aparelho pela chave do header, sem decidir o que fazer com a resposta. Compartilhado por
/// <see cref="MobileApiKeyFilter"/> (que recusa com 401) e pelo heartbeat anonimo (que so grava se valido).
/// </summary>
internal static class MobileDeviceResolver
{
    /// <summary>Busca pelo hash (indice unico). Devolve tambem o revogado: quem chama decide. Sem tenant ainda: bypass de RLS (#2180) so neste lookup.</summary>
    public static async Task<MobileDevice?> BuscarPorChaveAsync(EasyStockDbContext db, string apiKey, CancellationToken ct = default)
    {
        var hash = TokenHashHelper.ComputeSha256Hash(apiKey);
        using (db.UseRowLevelSecurityBypass())
        {
            return await db.Set<MobileDevice>().AsNoTracking().FirstOrDefaultAsync(d => d.ApiKeyHash == hash, ct);
        }
    }

    /// <summary>Nao revogado, com sessao nativa valida (quando ha) e hash igual em tempo constante.</summary>
    public static async Task<bool> EstaAtivoAsync(MobileDevice? device, string apiKey, ValidadorSessaoUsuario? sessoes)
    {
        if (device is null || device.Revoked) return false;
        if (device.SessaoNativaId is { } sessaoId
            && (sessoes is null || !await sessoes.ValidarNativaAsync(sessaoId, device.Id, device.EmpresaId)))
            return false;
        return FixedTimeEquals(device.ApiKeyHash, TokenHashHelper.ComputeSha256Hash(apiKey));
    }

    /// <summary>Comparação em tempo constante para evitar timing attack.</summary>
    private static bool FixedTimeEquals(string a, string b)
    {
        var ba = Encoding.UTF8.GetBytes(a);
        var bb = Encoding.UTF8.GetBytes(b);
        return ba.Length == bb.Length && CryptographicOperations.FixedTimeEquals(ba, bb);
    }
}
