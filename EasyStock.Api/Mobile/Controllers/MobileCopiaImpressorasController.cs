using EasyStock.Api.Mobile.Security;
using EasyStock.Application.UseCases.ImpressaoAparelho;

namespace EasyStock.Api.Mobile.Controllers;

/// <summary>
/// #3638: celular novo copia o perfil de impressora de outro aparelho da mesma loja.
///
/// Só leitura, e a fonte é o backup que o app já envia (<c>POST api/mobile/devices/me/backup</c>): o perfil
/// continua sendo do aparelho (decisão D4 da spec impressão v3), nada desce no login e a cópia só acontece
/// quando o operador toca no botão. Empresa e loja vêm do pareamento da chave <c>X-Mobile-Api-Key</c>, nunca
/// da URL — aparelho de outra loja ou de outra empresa não aparece na lista e responde 404 no perfil.
/// </summary>
[ApiController]
[Route("api/mobile/impressoras/copias")]
[MobileApiKey]
[AllowAnonymous]
public sealed class MobileCopiaImpressorasController(
    ListarCopiasDeImpressorasUseCase listarUseCase,
    ObterCopiaDeImpressorasUseCase obterUseCase) : EasyStockControllerBase
{
    /// <summary>Aparelhos da mesma loja que têm perfil de impressora para copiar.</summary>
    [HttpGet]
    public async Task<IActionResult> Listar(CancellationToken ct)
    {
        // Com Mobile:RequireApiKey=false o filtro deixa passar sem aparelho; sem aparelho não há loja.
        var aparelho = HttpContext.GetMobileDevice();
        if (aparelho is null) return Unauthorized(new { error = "Aparelho não pareado." });

        var copias = await listarUseCase.ExecuteAsync(aparelho.EmpresaId, aparelho.LojaId, aparelho.Id, ct);
        return DataOk(copias);
    }

    /// <summary>O perfil de impressora de um aparelho da mesma loja, como ele estava no último backup.</summary>
    [HttpGet("{deviceId}")]
    public async Task<IActionResult> Obter(string deviceId, CancellationToken ct)
    {
        var aparelho = HttpContext.GetMobileDevice();
        if (aparelho is null) return Unauthorized(new { error = "Aparelho não pareado." });

        var copia = await obterUseCase.ExecuteAsync(aparelho.EmpresaId, aparelho.LojaId, deviceId, ct);
        return copia is null
            ? DataNotFound("Esse aparelho não tem impressora guardada nesta loja.")
            : DataOk(copia);
    }
}
