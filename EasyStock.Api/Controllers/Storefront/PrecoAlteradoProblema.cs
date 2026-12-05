using EasyStock.Application.Services.Storefront;

namespace EasyStock.Api.Controllers.Storefront;

/// <summary>#3479: o mesmo 409 de preço alterado no checkout e no link da conversa, com o valor novo para o site.</summary>
internal static class PrecoAlteradoProblema
{
    public static ProblemDetails De(PrecoAlteradoCheckoutException ex) => new()
    {
        Type = "https://httpstatuses.com/409",
        Status = StatusCodes.Status409Conflict,
        Title = "Preço alterado",
        Detail = ex.Message,
        Extensions = { ["error"] = new { code = "PRECO_ALTERADO", message = ex.Message, subtotalItens = ex.SubtotalItens } },
    };
}
