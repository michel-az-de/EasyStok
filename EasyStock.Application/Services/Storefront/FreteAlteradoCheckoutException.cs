namespace EasyStock.Application.Services.Storefront;

/// <summary>#3759: o frete recotado passou do que o cliente viu; nenhum pedido foi criado.</summary>
public sealed class FreteAlteradoCheckoutException(decimal frete) : Exception(
    $"O frete mudou desde a escolha: agora é {frete.ToString("C", Cultura.PtBr)}. Confira o total e envie de novo.")
{
    public decimal Frete { get; } = frete;
}
