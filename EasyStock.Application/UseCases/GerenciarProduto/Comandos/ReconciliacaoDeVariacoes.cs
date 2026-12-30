using EasyStock.Domain.ValueObjects;

namespace EasyStock.Application.UseCases.GerenciarProduto.Comandos;

/// <summary>Cada variação enviada com a gravada que ela atualiza (nula = nova), e as ativas que saíram da lista.</summary>
internal sealed record PlanoDeVariacoes(
    IReadOnlyList<(ProdutoVariacaoInput Enviada, ProdutoVariacao? Atual)> Enviadas,
    IReadOnlyList<ProdutoVariacao> Removidas);

/// <summary>
/// #4143: casa a lista enviada com as variações gravadas, por Id; as sem Id, por SKU e depois por nome, cor e tamanho.
/// O Id precisa sobreviver: lote, movimentação, venda e cardápio apontam para ele.
/// </summary>
internal static class ReconciliacaoDeVariacoes
{
    public static PlanoDeVariacoes Planejar(
        IEnumerable<ProdutoVariacao> gravadas, IReadOnlyList<ProdutoVariacaoInput> enviadas)
    {
        // Ativas primeiro: uma inativa antiga não toma o lugar da que está em uso.
        var livres = gravadas.OrderByDescending(v => v.Ativa).ToList();
        var pares = new ProdutoVariacao?[enviadas.Count];

        CasarPorId(enviadas, pares, livres);
        Casar(enviadas, pares, livres, MesmoSku);
        Casar(enviadas, pares, livres, MesmaDescricao);

        return new PlanoDeVariacoes(
            enviadas.Select((enviada, i) => (enviada, pares[i])).ToList(),
            livres.Where(v => v.Ativa).ToList());
    }

    public static ProdutoVariacao Preencher(ProdutoVariacao destino, ProdutoVariacaoInput enviada, DateTime agora)
    {
        destino.Nome = enviada.Nome.Trim();
        destino.Cor = enviada.Cor?.Trim();
        destino.Tamanho = enviada.Tamanho?.Trim();
        destino.DescricaoComercial = enviada.DescricaoComercial?.Trim();
        destino.Sku = string.IsNullOrWhiteSpace(enviada.Sku) ? null : CodigoSku.From(enviada.Sku);
        destino.CodigoBarras = enviada.CodigoBarras?.Trim();
        // Nulo aqui é "não veio": as telas não devolvem estes dois campos.
        if (enviada.AtributosJson is not null) destino.AtributosJson = enviada.AtributosJson;
        if (enviada.DimensoesPadrao is not null) destino.DimensoesPadrao = enviada.DimensoesPadrao.ToValueObjectOrNull();
        destino.Ativa = enviada.Ativa;
        destino.AlteradoEm = agora;
        return destino;
    }

    // Id de fora do produto ou repetido não vira variação nova: recusa.
    private static void CasarPorId(
        IReadOnlyList<ProdutoVariacaoInput> enviadas, ProdutoVariacao?[] pares, List<ProdutoVariacao> livres)
    {
        for (var i = 0; i < enviadas.Count; i++)
        {
            if (enviadas[i].Id is not { } id) continue;
            pares[i] = livres.Find(v => v.Id == id)
                ?? throw new UseCaseValidationException("Variação não encontrada neste produto.");
            livres.Remove(pares[i]!);
        }
    }

    private static void Casar(
        IReadOnlyList<ProdutoVariacaoInput> enviadas, ProdutoVariacao?[] pares, List<ProdutoVariacao> livres,
        Func<ProdutoVariacaoInput, ProdutoVariacao, bool> combina)
    {
        for (var i = 0; i < enviadas.Count; i++)
        {
            if (pares[i] is not null) continue;
            pares[i] = livres.Find(v => combina(enviadas[i], v));
            if (pares[i] is not null) livres.Remove(pares[i]!);
        }
    }

    private static bool MesmoSku(ProdutoVariacaoInput enviada, ProdutoVariacao gravada) =>
        !string.IsNullOrWhiteSpace(enviada.Sku) && CodigoSku.From(enviada.Sku) == gravada.Sku;

    private static bool MesmaDescricao(ProdutoVariacaoInput enviada, ProdutoVariacao gravada) =>
        Igual(enviada.Nome, gravada.Nome) && Igual(enviada.Cor, gravada.Cor) && Igual(enviada.Tamanho, gravada.Tamanho);

    private static bool Igual(string? a, string? b) =>
        string.Equals(a?.Trim() ?? "", b?.Trim() ?? "", StringComparison.OrdinalIgnoreCase);
}
