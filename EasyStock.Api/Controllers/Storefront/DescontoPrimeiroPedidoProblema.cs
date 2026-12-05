using EasyStock.Application.Services.Storefront;

namespace EasyStock.Api.Controllers.Storefront;

/// <summary>#3545: o 409 do desconto de primeiro pedido recusado, no mesmo formato do preço alterado (<c>error.code</c>).</summary>
internal static class DescontoPrimeiroPedidoProblema
{
    public static ProblemDetails De(DescontoPrimeiroPedidoIndisponivelException ex) => new()
    {
        Type = "https://httpstatuses.com/409",
        Status = StatusCodes.Status409Conflict,
        Title = "Desconto de primeiro pedido indisponível",
        Detail = ex.Message,
        Extensions =
        {
            ["error"] = new
            {
                code = DescontoPrimeiroPedidoIndisponivelException.Codigo,
                message = ex.Message,
                descontoAtualCentavos = ex.DescontoAtual is { } d ? (int?)decimal.Round(d * 100m) : null,
            },
        },
    };
}
