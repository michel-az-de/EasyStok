using EasyStock.Application.Ports.Output.Storage;

namespace EasyStock.Application.UseCases.Atendimento.Comanda;

public sealed record FotoCardapioResult(byte[] Conteudo, string Mime);

/// <summary>
/// Foto do cardápio servida pela API por chave (#1448). As URLs gravadas no banco carregam o host da
/// época do upload (ex.: <c>ez-api.92.113.33.60.sslip.io/files/...</c>) e o console em produção só
/// alcança a API pelo <c>/api</c> da própria origem. O console troca <c>.../files/cardapios/X</c> por
/// <c>api/public/cardapio/fotos/X</c> e a foto sai daqui, de qualquer host gravado, sem reescrever dado.
///
/// <para>
/// Só lê o prefixo <see cref="Prefixo"/>, que já é público (é a foto que a vitrine mostra). Mídia do
/// atendimento e qualquer outra pasta do storage ficam de fora; caminho com <c>..</c>, segmento vazio,
/// barra invertida ou extensão que não é foto devolve nulo (404 na borda).
/// </para>
///
/// <para>
/// Miniatura: a rota é anônima, então a largura vem de uma lista fechada (<see cref="LarguraMiniatura"/>);
/// qualquer outra serve o original. A miniatura sai em cache de memória por chave + largura (<see cref="IMiniaturaFotoCache"/>),
/// com uma única geração por chave, para a mesma foto não ser redimensionada em paralelo.
/// </para>
/// </summary>
public sealed class ObterFotoCardapioUseCase(IFileStorage fileStorage, IImageProcessor imagens, IMiniaturaFotoCache miniaturas)
{
    public const string Prefixo = "cardapios/";
    public const int CaminhoTamanhoMaximo = 400;
    public const int LarguraMiniatura = 320;
    private const int QualidadeMiniatura = 75;
    private static readonly TimeSpan ValidadeMiniatura = TimeSpan.FromDays(1);

    private static readonly Dictionary<string, string> MimePorExtensao = new(StringComparer.OrdinalIgnoreCase)
    {
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".png"] = "image/png",
        [".webp"] = "image/webp",
        [".gif"] = "image/gif",
    };

    public async Task<FotoCardapioResult?> ExecuteAsync(string? caminho, int? largura = null, CancellationToken ct = default)
    {
        var chave = ChaveDoCaminho(caminho);
        if (chave is null) return null;

        if (largura != LarguraMiniatura)
        {
            if (!await fileStorage.ExistsAsync(chave, ct)) return null;
            return await LerOriginalAsync(chave, ct);
        }

        // Só entra no cache foto que existe: caminho válido e inexistente não enche a memória.
        if (!await fileStorage.ExistsAsync(chave, ct)) return null;
        return await miniaturas.ObterOuGerarAsync($"{chave}?largura={LarguraMiniatura}", ValidadeMiniatura, () => GerarMiniaturaAsync(chave));
    }

    private async Task<FotoCardapioResult> LerOriginalAsync(string chave, CancellationToken ct)
    {
        var conteudo = await fileStorage.DownloadAsync(chave, ct);
        return new FotoCardapioResult(conteudo, MimePorExtensao[Path.GetExtension(chave)]);
    }

    private async Task<FotoCardapioResult> GerarMiniaturaAsync(string chave)
    {
        // Sem o token do primeiro chamador: a geração é compartilhada e não pode morrer com a requisição dele.
        var original = await LerOriginalAsync(chave, CancellationToken.None);
        var (dados, mime, _) = imagens.Optimize(original.Conteudo, original.Mime, LarguraMiniatura, QualidadeMiniatura);
        return new FotoCardapioResult(dados, mime);
    }

    /// <summary>Chave do storage para o caminho depois de <c>cardapios/</c>, ou nulo se não for foto do cardápio.</summary>
    public static string? ChaveDoCaminho(string? caminho)
    {
        if (string.IsNullOrWhiteSpace(caminho) || caminho.Length > CaminhoTamanhoMaximo) return null;
        if (caminho.IndexOfAny(['\\', ':', '\0', '%']) >= 0) return null;

        var segmentos = caminho.Split('/');
        if (segmentos.Any(s => s.Length == 0 || s == "." || s == "..")) return null;
        if (!MimePorExtensao.ContainsKey(Path.GetExtension(segmentos[^1]))) return null;

        return Prefixo + caminho;
    }
}
