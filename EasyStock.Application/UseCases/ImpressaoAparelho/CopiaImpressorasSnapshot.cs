using System.Text.Json;

namespace EasyStock.Application.UseCases.ImpressaoAparelho;

/// <summary>
/// #3638: tira o perfil de impressora de um snapshot de backup do app.
///
/// O app já manda todas as chaves <c>cdb-*</c> do localStorage em <c>POST api/mobile/devices/me/backup</c>
/// (<c>pwa/sync.js</c>, <c>_collectSnapshot</c>), e o perfil de cada impressora vive em
/// <c>cdb-impressoras.v2</c>. Aqui só se lê: o servidor não entende o formato do perfil nem o valida,
/// porque quem manda nele é o aparelho (regra 3 da spec impressão v3).
///
/// Snapshot de aparelho antigo, truncado ou com a chave em formato estranho nunca derruba a rota:
/// o resultado é "não tem perfil".
/// </summary>
public static class CopiaImpressorasSnapshot
{
    /// <summary>Chave do localStorage com as impressoras do aparelho.</summary>
    public const string Chave = "cdb-impressoras.v2";

    /// <summary>
    /// O perfil real tem poucos KB (uma entrada por impressora pareada). 64 KB folga para apelido e
    /// calibração de muitas impressoras sem deixar um snapshot estranho virar resposta enorme.
    /// </summary>
    public const int TamanhoMaximoPerfil = 64 * 1024;

    /// <summary>
    /// Devolve <c>true</c> quando o texto é um perfil com pelo menos uma impressora. É o que o banco extrai
    /// do snapshot, sem a API carregar o resto (clientes, pedidos e caixa ficam onde estão).
    /// </summary>
    public static bool TryLerPerfil(string? perfilJson, out JsonElement? perfil, out int quantidade)
    {
        perfil = null;
        quantidade = 0;
        if (string.IsNullOrWhiteSpace(perfilJson)) return false;
        if (System.Text.Encoding.UTF8.GetByteCount(perfilJson) > TamanhoMaximoPerfil) return false;

        JsonDocument candidato;
        try
        {
            candidato = JsonDocument.Parse(perfilJson);
        }
        catch (JsonException)
        {
            return false;
        }

        using (candidato)
        {
            if (candidato.RootElement.ValueKind != JsonValueKind.Object
                || !candidato.RootElement.TryGetProperty("impressoras", out var impressoras)
                || impressoras.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            var total = 0;
            foreach (var _ in impressoras.EnumerateObject()) total++;
            // Aparelho pareado que nunca cadastrou impressora não serve de origem de cópia.
            if (total == 0) return false;

            // Clone: o perfil sai sem dono, para o documento morrer aqui e não vazar camada acima.
            perfil = candidato.RootElement.Clone();
            quantidade = total;
            return true;
        }
    }

    /// <summary>
    /// Devolve <c>true</c> quando o snapshot tem perfil com pelo menos uma impressora.
    /// <paramref name="quantidade"/> é quantas impressoras o aparelho tinha, para a tela dizer o que vai copiar.
    /// </summary>
    public static bool TryLer(string? snapshotJson, out JsonElement? perfil, out int quantidade)
    {
        perfil = null;
        quantidade = 0;
        if (string.IsNullOrWhiteSpace(snapshotJson)) return false;

        JsonDocument snapshot;
        try
        {
            snapshot = JsonDocument.Parse(snapshotJson);
        }
        catch (JsonException)
        {
            return false;
        }

        using (snapshot)
        {
            if (snapshot.RootElement.ValueKind != JsonValueKind.Object) return false;
            if (!snapshot.RootElement.TryGetProperty("data", out var dados) || dados.ValueKind != JsonValueKind.Object) return false;
            if (!dados.TryGetProperty(Chave, out var bruto)) return false;

            // O localStorage guarda texto, então a chave normalmente chega como string com JSON dentro.
            // Backup de versão futura que já grave objeto também serve.
            var texto = bruto.ValueKind switch
            {
                JsonValueKind.String => bruto.GetString(),
                JsonValueKind.Object => bruto.GetRawText(),
                _ => null
            };
            return TryLerPerfil(texto, out perfil, out quantidade);
        }
    }
}
