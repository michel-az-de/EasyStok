using EasyStock.Application.Ports.Output.Persistence.Storefront;

namespace EasyStock.Application.UseCases.GerenciarVariacaoProduto;

/// <summary>Regra única para tirar uma variação de uso: na exclusão avulsa e na edição do produto (#4143).</summary>
internal static class InativacaoDeVariacao
{
    public static async Task EnsurePodeInativarAsync(
        IItemEstoqueRepository itemEstoqueRepository, ICardapioItemRepository cardapioItemRepository,
        Guid empresaId, Guid produtoId, ProdutoVariacao variacao, string mensagemComEstoque)
    {
        if (await itemEstoqueRepository.ExisteEstoqueDaVariacaoAsync(empresaId, produtoId, variacao.Id))
            throw new UseCaseValidationException(mensagemComEstoque);

        // Inativa recusa entrada de estoque, e a porção do cardápio seguiria apontando para ela.
        if (await cardapioItemRepository.VariacaoEstaNoCardapioAsync(empresaId, variacao.Id))
            throw new UseCaseValidationException(
                $"Não é permitido inativar a variação \"{variacao.Nome}\": ela está em um prato do cardápio, ativo ou arquivado.");
    }

    public static void Inativar(ProdutoVariacao variacao, DateTime agora)
    {
        variacao.Ativa = false;
        variacao.AlteradoEm = agora;
    }
}
