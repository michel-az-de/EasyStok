using System.Data;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.UseCases.ImpressaoAparelho;
using EasyStock.Domain.Entities.Mobile;
using EasyStock.Infra.Postgre.Data;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using NpgsqlTypes;

namespace EasyStock.Infra.Postgre.Repositories;

/// <summary>
/// #3638: aparelhos da loja e o perfil de impressora do último backup de cada um. Entidade do módulo mobile não
/// entra no filtro global de empresa (o escopo do módulo é a loja), então empresa e loja vão escritas em toda
/// consulta.
///
/// O perfil sai por SQL porque o banco extrai a chave de dentro do snapshot: o resto dele — clientes, pedidos e
/// caixa, megabytes por aparelho — nunca atravessa a rede. A consulta usa a conexão do contexto, então continua
/// sob a RLS da empresa.
///
/// Só o último backup de cada aparelho é lido como JSON: o <c>DISTINCT ON</c> escolhe a linha antes de qualquer
/// parse, senão o Postgres faria o parse dos 7 backups de cada um dos aparelhos a cada chamada.
/// <c>pg_input_is_valid</c> deixa passar snapshot que não é JSON válido em vez de estourar.
///
/// <c>"Id"</c> e <c>"Note"</c> vão entre aspas de propósito: elas nasceram em PascalCase na migration
/// (<c>AddAdminModule</c>), e sem aspas o Postgres rebaixa o identificador e a consulta erra 42703.
/// </summary>
public sealed class CopiaImpressorasRepository(EasyStockDbContext db) : ICopiaImpressorasRepository
{
    /// <summary>
    /// O <c>mobile_device_backups</c> não tem coluna de loja e o aparelho que troca de loja mantém os backups
    /// da loja antiga; a loja da captura vem do próprio envelope (<c>pwa/sync.js</c>, <c>uploadBackup</c>), e
    /// backup antigo, que não tem o campo, não serve de origem. O teto de bytes é aplicado aqui: perfil inflado
    /// nem sai do banco.
    /// </summary>
    private const string ProjecaoDoPerfil = """
        SELECT u.device_id,
               CASE WHEN octet_length(p.perfil) <= @limite THEN p.perfil END AS perfil,
               u.created_at
        FROM ({0}) u
        CROSS JOIN LATERAL (
            SELECT CASE WHEN pg_input_is_valid(u.snapshot_json, 'jsonb')
                        THEN u.snapshot_json::jsonb END AS snap
        ) s
        CROSS JOIN LATERAL (
            SELECT s.snap #>> ARRAY['data', @chave] AS perfil,
                   s.snap #>> ARRAY['lojaId'] AS loja
        ) p
        WHERE lower(p.loja) = @loja
        """;

    public async Task<IReadOnlyList<AparelhoDaLoja>> ListarAparelhosAsync(
        Guid empresaId, Guid lojaId, string deviceIdAtual, int limite, CancellationToken ct = default) =>
        await db.Set<MobileDevice>().AsNoTracking()
            .Where(d => d.EmpresaId == empresaId
                && d.LojaId == lojaId
                && d.Id != deviceIdAtual
                && !d.Revoked)
            .OrderByDescending(d => d.UpdatedAt)
            .ThenBy(d => d.Id)
            .Take(limite)
            .Select(d => new AparelhoDaLoja(d.Id, d.Label))
            .ToListAsync(ct);

    public async Task<AparelhoDaLoja?> ObterAparelhoAsync(
        Guid empresaId, Guid lojaId, string deviceId, CancellationToken ct = default) =>
        await db.Set<MobileDevice>().AsNoTracking()
            .Where(d => d.Id == deviceId
                && d.EmpresaId == empresaId
                && d.LojaId == lojaId
                && !d.Revoked)
            .Select(d => new AparelhoDaLoja(d.Id, d.Label))
            .FirstOrDefaultAsync(ct);

    public async Task<IReadOnlyList<PerfilDeAparelho>> ListarUltimosPerfisAsync(
        Guid empresaId, Guid lojaId, IReadOnlyCollection<string> deviceIds, CancellationToken ct = default)
    {
        if (deviceIds.Count == 0) return [];

        // DISTINCT ON resolve "o último de cada aparelho" numa consulta só, sem uma ida por aparelho.
        const string ultimos = """
            SELECT DISTINCT ON (b.device_id) b.device_id, b.snapshot_json, b.created_at
            FROM mobile_device_backups b
            WHERE b.empresa_id = @empresa
              AND b.device_id = ANY(@aparelhos)
              AND (b."Note" IS NULL OR b."Note" NOT LIKE 'legacy-import:%')
            ORDER BY b.device_id, b.created_at DESC, b."Id" DESC
            """;

        await using var cmd = Comando(string.Format(null, ProjecaoDoPerfil, ultimos), empresaId, lojaId);
        cmd.Parameters.Add(new NpgsqlParameter("aparelhos", NpgsqlDbType.Array | NpgsqlDbType.Text)
        {
            Value = deviceIds.ToArray()
        });

        var perfis = new List<PerfilDeAparelho>();
        await using var leitor = await ExecutarAsync(cmd, ct);
        while (await leitor.ReadAsync(ct)) perfis.Add(Ler(leitor));
        return perfis;
    }

    public async Task<PerfilDeAparelho?> ObterUltimoPerfilAsync(
        Guid empresaId, Guid lojaId, string deviceId, CancellationToken ct = default)
    {
        const string ultimo = """
            SELECT b.device_id, b.snapshot_json, b.created_at
            FROM mobile_device_backups b
            WHERE b.empresa_id = @empresa
              AND b.device_id = @aparelho
              AND (b."Note" IS NULL OR b."Note" NOT LIKE 'legacy-import:%')
            ORDER BY b.created_at DESC, b."Id" DESC
            LIMIT 1
            """;

        await using var cmd = Comando(string.Format(null, ProjecaoDoPerfil, ultimo), empresaId, lojaId);
        cmd.Parameters.Add(new NpgsqlParameter("aparelho", deviceId));

        await using var leitor = await ExecutarAsync(cmd, ct);
        return await leitor.ReadAsync(ct) ? Ler(leitor) : null;
    }

    private NpgsqlCommand Comando(string sql, Guid empresaId, Guid lojaId)
    {
        var cmd = (NpgsqlCommand)db.Database.GetDbConnection().CreateCommand();
        cmd.CommandText = sql;
        var transacao = db.Database.CurrentTransaction?.GetDbTransaction();
        if (transacao is not null) cmd.Transaction = (NpgsqlTransaction)transacao;
        cmd.Parameters.Add(new NpgsqlParameter("empresa", empresaId));
        cmd.Parameters.Add(new NpgsqlParameter("loja", lojaId.ToString("D").ToLowerInvariant()));
        cmd.Parameters.Add(new NpgsqlParameter("chave", CopiaImpressorasSnapshot.Chave));
        cmd.Parameters.Add(new NpgsqlParameter("limite", CopiaImpressorasSnapshot.TamanhoMaximoPerfil));
        return cmd;
    }

    private async Task<NpgsqlDataReader> ExecutarAsync(NpgsqlCommand cmd, CancellationToken ct)
    {
        // A conexão é a do contexto: ela já tem o app.empresa_id da RLS. Abrir aqui não a fecha depois,
        // porque o EF é quem a administra.
        if (cmd.Connection!.State != ConnectionState.Open) await db.Database.OpenConnectionAsync(ct);
        return await cmd.ExecuteReaderAsync(ct);
    }

    private static PerfilDeAparelho Ler(NpgsqlDataReader leitor) => new(
        leitor.GetString(0),
        leitor.IsDBNull(1) ? null : leitor.GetString(1),
        leitor.GetDateTime(2));
}
