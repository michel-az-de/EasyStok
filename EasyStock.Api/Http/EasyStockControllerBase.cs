namespace EasyStock.Api.Http;

[ApiController]
public abstract class EasyStockControllerBase : ControllerBase
{
    // ── Success helpers ─────────────────────────────────────────────────────

    /// <summary>200 with { data, meta: {} }</summary>
    protected IActionResult DataOk<T>(T data) =>
        base.Ok(new ApiResponse<T>(data, new { }));

    /// <summary>200 with { data: [...], meta: { total, pages, page, limit } }</summary>
    protected IActionResult DataPaged<T>(IEnumerable<T> items, int total, int page, int limit)
    {
        var pages = limit > 0 ? (int)Math.Ceiling((double)total / limit) : 0;
        return base.Ok(new ApiResponse<IEnumerable<T>>(items, new PagedMeta(total, pages, page, limit)));
    }

    /// <summary>
    /// #2598: 200 com o vazio da leitura e <c>meta.lojaDisponivel = false</c> quando a empresa não tem vitrine ativa,
    /// o mesmo sinal da agenda de entregas. A tela mostra o vazio sem 404 no navegador.
    /// </summary>
    protected IActionResult DataSemLoja<T>(T vazio) =>
        base.Ok(new ApiResponse<T>(vazio, new { lojaDisponivel = false }));

    /// <summary>#2598: lê o que depende da vitrine e devolve <see cref="DataSemLoja{T}"/> quando ela não está ativa.</summary>
    protected async Task<IActionResult> LerDaLoja<T>(Func<Task<T>> ler, T vazio)
    {
        try
        {
            return DataOk(await ler());
        }
        catch (EasyStock.Domain.Exceptions.Storefront.StorefrontNaoEncontradoException)
        {
            return DataSemLoja(vazio);
        }
    }

    /// <summary>201 with { data, meta: {} }</summary>
    protected IActionResult DataCreated<T>(string uri, T data) =>
        base.Created(uri, new ApiResponse<T>(data, new { }));

    // ── Error helpers ────────────────────────────────────────────────────────

    /// <summary>400 with { error: { code, message, detail } }</summary>
    protected IActionResult DataBadRequest(string message, string? detail = null) =>
        base.BadRequest(new ApiErrorResponse(new ApiError("BAD_REQUEST", message, detail, null)));

    /// <summary>
    /// 400 de uma <see cref="UseCaseValidationException"/>: o mesmo envelope que o <c>GlobalExceptionHandler</c> devolve para a
    /// rota que não a pega (<see cref="ApiErrors.Validacao"/>), com o <c>code</c> e os <c>details</c> da exceção.
    /// </summary>
    protected IActionResult DataBadRequest(EasyStock.Application.UseCases.Common.UseCaseValidationException ex) =>
        base.BadRequest(ApiErrors.Validacao(ex));

    /// <summary>404 with { error: { code: NOT_FOUND, ... } }</summary>
    protected IActionResult DataNotFound(string message = "Recurso não encontrado.", string? detail = null) =>
        base.NotFound(new ApiErrorResponse(new ApiError("NOT_FOUND", message, detail, null)));

    /// <summary>404 de uma <see cref="EasyStock.Application.UseCases.Common.UseCaseValidationException"/>, com o <c>code</c> estável da exceção (mesmo envelope de <see cref="ApiErrors.Validacao"/>).</summary>
    protected IActionResult DataNotFound(EasyStock.Application.UseCases.Common.UseCaseValidationException ex) =>
        base.NotFound(ApiErrors.Validacao(ex));

    /// <summary>#2598: 404 com o código estável VITRINE_DESLIGADA, que o console lê no lugar da mensagem.</summary>
    protected IActionResult VitrineDesligada() =>
        base.NotFound(new ApiErrorResponse(new ApiError("VITRINE_DESLIGADA", "A empresa não tem vitrine ativa.", null, null)));

    /// <summary>409 de uma <see cref="EasyStock.Application.UseCases.Common.UseCaseValidationException"/>, com o <c>code</c> estável da exceção (mesmo envelope de <see cref="ApiErrors.Validacao"/>).</summary>
    protected IActionResult DataConflict(EasyStock.Application.UseCases.Common.UseCaseValidationException ex) =>
        base.Conflict(ApiErrors.Validacao(ex));

    /// <summary>409 with { error: { code: CONFLICT, ... } }</summary>
    protected IActionResult DataConflict(string message, string? detail = null) =>
        base.Conflict(new ApiErrorResponse(new ApiError("CONFLICT", message, detail, null)));

    /// <summary>
    /// #1776 (item 19): 409 SALDO_A_RECEBER com o valor em <c>details.valor</c>. Toda rota que marca entregue
    /// (KDS e viagem) responde igual, e o console pede a confirmação pelo mesmo código.
    /// </summary>
    protected IActionResult SaldoAReceber(EasyStock.Application.Services.Pedidos.SaldoAReceberNaEntregaException ex) =>
        base.Conflict(new ApiErrorResponse(new ApiError(
            EasyStock.Application.Services.Pedidos.SaldoAReceberNaEntregaException.Codigo, ex.Message, null, null)
        { Details = new { valor = ex.Valor } }));

    /// <summary>
    /// Guarda HTTP-aware: se <paramref name="id"/> for <see cref="Guid.Empty"/>,
    /// devolve 400 <see cref="DataBadRequest(string, string?)"/> com mensagem
    /// "X inválido." Caller usa: <c>if (!TryEnsureNotEmpty(tenantId, "Cliente", out var err)) return err;</c>
    ///
    /// Espelha <see cref="EasyStock.Application.UseCases.Common.UseCaseGuards.EnsureNotEmpty"/>
    /// mas envolve em <see cref="IActionResult"/> em vez de lancar
    /// <c>UseCaseValidationException</c> — controllers ja estao no boundary HTTP.
    ///
    /// Apenas single-Guid. Validacoes compostas (ex: <c>id1 == Empty || id2 == Empty</c>
    /// com mensagem como "Cliente ou loja inválidos.") ficam inline — KISS.
    /// </summary>
    protected bool TryEnsureNotEmpty(Guid id, string nomeRecurso, out IActionResult? error)
    {
        if (id == Guid.Empty)
        {
            error = DataBadRequest($"{nomeRecurso} inválido.");
            return false;
        }
        error = null;
        return true;
    }

    protected bool TryResolveEmpresaId(
        ICurrentUserAccessor currentUser,
        Guid? requestedEmpresaId,
        out Guid empresaId,
        out IActionResult? error)
    {
        error = null;
        empresaId = requestedEmpresaId.GetValueOrDefault();

        if (currentUser.Nivel == NivelAcesso.SuperAdmin)
        {
            // #1434: o console entra como SuperAdmin com o claim da empresa padrão e não manda
            // ?empresaId=. A query explícita continua tendo precedência.
            if (empresaId == Guid.Empty)
                empresaId = currentUser.EmpresaId;

            if (empresaId == Guid.Empty)
            {
                error = DataBadRequest("EmpresaId é obrigatório.");
                return false;
            }

            return true;
        }

        if (currentUser.EmpresaId != Guid.Empty)
        {
            if (requestedEmpresaId.HasValue && requestedEmpresaId.Value != Guid.Empty && requestedEmpresaId.Value != currentUser.EmpresaId)
            {
                error = Forbid();
                empresaId = Guid.Empty;
                return false;
            }

            empresaId = currentUser.EmpresaId;
            return true;
        }

        // Não-SuperAdmin SEM empresa vinculada no token (0 ou 2+ empresas ativas sem
        // seleção → claim empresaId ausente): fail-closed. NÃO aceitar um empresaId
        // arbitrário da request — isso permitia acesso cross-tenant, já que o filtro
        // [ValidateEmpresaId] pula justamente este caso (short-circuit p/ claim vazio).
        // Todo acesso legítimo carrega o claim empresaId: o signup real (RegistrarEmpresa)
        // vincula 1 empresa e emite o claim, e o Web recusa login sem claim. Seleção
        // multi-empresa reemite o token com o claim (cai no ramo anterior).
        empresaId = Guid.Empty;
        if (requestedEmpresaId is { } req && req != Guid.Empty)
        {
            error = Forbid();
            return false;
        }

        error = DataBadRequest("EmpresaId é obrigatório.");
        return false;
    }

    // ── Sorting helpers ──────────────────────────────────────────────────────

    /// <summary>Validates and normalises the order parameter to "asc" or "desc".</summary>
    protected static string NormaliseOrder(string? order) =>
        string.Equals(order, "desc", StringComparison.OrdinalIgnoreCase) ? "desc" : "asc";

    // ── Pagination helpers ───────────────────────────────────────────────────

    /// <summary>Clamps page (min 1) and pageSize (1..maxPageSize) to safe values.</summary>
    protected static (int Page, int PageSize) NormalisePage(int page, int pageSize, int maxPageSize = 200) =>
        (Math.Max(1, page), Math.Clamp(pageSize, 1, maxPageSize));
}
