using EasyStock.Application.Services.Storefront;

namespace EasyStock.Application.UseCases.Atendimento.Comanda;

/// <summary>Preço de uma linha (prato e porção como o cliente escolheu) quando ela entrou no rascunho.</summary>
public sealed record PrecoVistoComanda(Guid CardapioItemId, Guid? VariacaoId, decimal Preco);

/// <summary>
/// #3479: o preço guardado no rascunho é o combinado com o cliente. A linha conserva o preço de quando entrou, mesmo salva
/// de novo (o site salva logo antes de enviar); no envio, preço diferente é recusado uma vez, com o valor novo. A seleção
/// recebida vem na ordem das linhas.
/// </summary>
public static class PrecosVistosDaComanda
{
    public static IReadOnlyList<PrecoVistoComanda> Guardar(IReadOnlyList<ItemPedidoCheckout> itens,
        IReadOnlyList<ItemSelecionadoComanda> selecao, IReadOnlyList<PrecoVistoComanda>? anteriores = null) =>
        itens.Zip(selecao, (item, atual) => new PrecoVistoComanda(item.CardapioItemId, item.VariacaoId,
                Visto(anteriores, item) ?? atual.Preco))
            .DistinctBy(p => (p.CardapioItemId, p.VariacaoId)).ToList();

    /// <summary>A mensagem para o cliente quando alguma linha custa diferente do guardado; nulo quando nada mudou.</summary>
    public static string? AvisoDeMudanca(IReadOnlyList<ItemPedidoCheckout> itens,
        IReadOnlyList<ItemSelecionadoComanda> selecao, IReadOnlyList<PrecoVistoComanda>? vistos) =>
        MudancasDePreco(itens, selecao, vistos) is { Count: > 0 } mudancas
            ? $"O preço mudou desde a escolha: {string.Join("; ", mudancas)}. Confira o total e envie de novo."
            : null;

    /// <summary>Cada linha que custa diferente do guardado, como "Nome de R$ A para R$ B".</summary>
    public static IReadOnlyList<string> MudancasDePreco(IReadOnlyList<ItemPedidoCheckout> itens,
        IReadOnlyList<ItemSelecionadoComanda> selecao, IReadOnlyList<PrecoVistoComanda>? vistos) =>
        itens.Zip(selecao, (item, atual) => (atual.Nome, Antes: Visto(vistos, item), Agora: atual.Preco))
            .Where(l => l.Antes is { } antes && antes != l.Agora)
            .Select(l => $"{l.Nome} de {l.Antes!.Value.ToString("C", Cultura.PtBr)} para {l.Agora.ToString("C", Cultura.PtBr)}")
            .Distinct().ToList();

    private static decimal? Visto(IReadOnlyList<PrecoVistoComanda>? vistos, ItemPedidoCheckout item) =>
        vistos?.FirstOrDefault(v => v.CardapioItemId == item.CardapioItemId && v.VariacaoId == item.VariacaoId)?.Preco;
}
