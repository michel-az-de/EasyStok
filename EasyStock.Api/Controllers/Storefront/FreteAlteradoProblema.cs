using EasyStock.Application.Services.Storefront;

namespace EasyStock.Api.Controllers.Storefront;

/// <summary>#3759: 409 de frete alterado no checkout, com o valor novo (em reais) para o site mostrar.</summary>
internal static class FreteAlteradoProblema
{
    public static ProblemDetails De(FreteAlteradoCheckoutException ex) => new()
    {
        Type = "https://httpstatuses.com/409",
        Status = StatusCodes.Status409Conflict,
        Title = "Frete alterado",
        Detail = ex.Message,
        Extensions = { ["error"] = new { code = "FRETE_ALTERADO", message = ex.Message, frete = ex.Frete } },
    };
}
