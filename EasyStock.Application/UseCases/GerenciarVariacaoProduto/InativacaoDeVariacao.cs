namespace EasyStock.Application.UseCases.GerenciarVariacaoProduto;

/// <summary>Regra única para tirar uma variação de uso: na exclusão avulsa e na edição do produto (#4143).</summary>
internal static class InativacaoDeVariacao
{
    public static async Task EnsurePodeInativarAsync(
        IItemEstoqueRepository itemEstoqueRepository, Guid empresaId, Guid produtoId, Guid variacaoId, string mensagemComEstoque)
    {
        if (await itemEstoqueRepository.ExisteEstoqueDaVariacaoAsync(empresaId, produtoId, variacaoId))
            throw new UseCaseValidationException(mensagemComEstoque);
    }

    public static void Inativar(ProdutoVariacao variacao, DateTime agora)
    {
        variacao.Ativa = false;
        variacao.AlteradoEm = agora;
    }
}
