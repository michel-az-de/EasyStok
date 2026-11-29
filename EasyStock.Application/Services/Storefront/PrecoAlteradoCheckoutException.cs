namespace EasyStock.Application.Services.Storefront;

/// <summary>#3479: o subtotal dos itens que o cliente viu não é mais o do cardápio; nenhum pedido foi criado.</summary>
public sealed class PrecoAlteradoCheckoutException(decimal subtotalItens) : Exception(
    $"O preço mudou desde a escolha: os itens agora somam {subtotalItens.ToString("C", Cultura.PtBr)}. Confira o total e envie de novo.")
{
    public decimal SubtotalItens { get; } = subtotalItens;
}
