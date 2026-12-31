using System.Security.Claims;
using EasyStock.Api.Mobile.Services;
using EasyStock.Api.Mobile.Services.Linkers;
using EasyStock.Application.UseCases.RegistrarMovimentoCaixa;
using EasyStock.Domain.Entities.Mobile;
using EasyStock.Infra.Postgre.Data;

namespace EasyStock.Api.Mobile.Controllers;

/// <summary>
/// Onda P3 — Revisão e linkagem de lançamentos de caixa mobile↔ERP.
/// Auditoria 2026-04-30: tenant guard via <see cref="MobileManagementControllerBase"/>.
/// </summary>
[ApiController]
[Route("api/mobile/cash")]
[Authorize]
public class MobileCashController(
    EasyStockDbContext db,
    RegistrarMovimentoCaixaUseCase registrarMovUseCase,
    ICaixaRepository caixa,
    ICurrentUserAccessor currentUser,
    ILogger<MobileCashController> log) : MobileManagementControllerBase(currentUser)
{
    // #2828: traz valor; mesma regra da leitura do caixa do ERP.
    [HttpGet]
    [Authorize(Policy = "Operador")]
    public async Task<IActionResult> List(
        [FromQuery] Guid? empresaId,
        [FromQuery] bool? pendingOnly,
        CancellationToken ct)
    {
        if (!TryResolveEmpresaId(empresaId, out var emp, out var err)) return err!;

        // #2730: excluído no PWA não entra na revisão; o tombstone do sync sai pelo SyncController.
        var q = db.Set<CashEntry>().AsNoTracking().Where(c => c.EmpresaId == emp && c.DeletedAt == null);
        // #2813: o arquivo do histórico importado (marca NaoPromoverEm) não é pendência de promoção.
        if (pendingOnly == true) q = q.Where(c => c.ErpMovimentoCaixaId == null && c.NaoPromoverEm == null);

        var items = await q.OrderByDescending(c => c.CreatedAt).Take(500).ToListAsync(ct);

        return Ok(items.Select(c => new MobileCashSummary(
            c.Id, c.Type, c.Amount, c.Description, c.CreatedAt,
            c.EmpresaId, c.LojaId, c.ErpMovimentoCaixaId,
            c.LastDeviceId, c.LastOperatorName
        )).ToArray());
    }

    /// <summary>
    /// Promove mobile cash entry → cria MovimentoCaixa no ERP e linka.
    /// (Não há "modo link a existente" porque mobile_cash_entry é único e
    /// tem que ser representado 1:1 no ERP — sempre promove se não estiver linkado.)
    /// </summary>
    [HttpPost("{id}/promover")]
    [Authorize(Policy = "Operador")]
    public async Task<IActionResult> Promover(string id, [FromQuery] Guid? empresaId, CancellationToken ct)
    {
        if (!TryResolveEmpresaId(empresaId, out var emp, out var err)) return err!;
        var entry = await db.Set<CashEntry>().FirstOrDefaultAsync(c => c.Id == id && c.EmpresaId == emp, ct);
        if (entry == null) return NotFound();
        if (entry.ErpMovimentoCaixaId.HasValue)
            return BadRequest(new { error = "Já está linkado a um movimento ERP." });

        // #4149: enquanto espera a trava do dia, o aparelho pode editar ou excluir o lançamento; relê antes de conferir.
        return await db.ExecuteInTransactionSemRetryAsync(async token =>
        {
            await caixa.TravarSaidasAsync(emp, entry.LojaId, token);
            await db.Entry(entry).ReloadAsync(token);
            return db.Entry(entry).State == EntityState.Detached ? NotFound() : await PromoverNaTravaAsync(entry, emp, token);
        }, ct);
    }

    private async Task<IActionResult> PromoverNaTravaAsync(CashEntry entry, Guid emp, CancellationToken ct)
    {
        if (entry.EmpresaId == null || entry.EmpresaId == Guid.Empty)
            return BadRequest(new { error = "mobile_cash_entry sem empresa associada" });
        // Duplo clique: a outra requisição promoveu durante a espera, e a resposta é a mesma dela.
        if (entry.ErpMovimentoCaixaId is { } promovidoNaEspera)
            return Ok(new { erpMovimentoCaixaId = promovidoNaEspera });
        if (entry.DeletedAt != null)
            return BadRequest(new { error = "Lançamento excluído no aparelho não entra no caixa." });
        if (entry.NaoPromoverEm != null)
            return BadRequest(new { error = "Lançamento do histórico importado fica só como arquivo e não entra no caixa." });

        // #1615: mesma referência do vínculo automático. Desvincular não estorna o movimento;
        // promover de novo criava um segundo e o valor entrava duas vezes no caixa.
        var referencia = CashEntryLinker.ReferenciaDe(entry);
        var jaPromovido = await db.Set<MovimentoCaixa>().IgnoreQueryFilters()
            .Where(m => m.EmpresaId == emp && m.Referencia == referencia)
            .OrderBy(m => m.EstornadoEm != null)
            .Select(m => new { m.Id, m.EstornadoEm }).FirstOrDefaultAsync(ct);
        // Religar num movimento estornado mostraria "vinculado" com o valor fora do caixa.
        if (jaPromovido?.EstornadoEm != null)
            return BadRequest(new { error = "O movimento deste lançamento foi estornado no caixa. Lance de novo pelo caixa." });
        if (jaPromovido != null)
        {
            entry.ErpMovimentoCaixaId = jaPromovido.Id;
            await db.SaveChangesAsync(ct);
            return Ok(new { erpMovimentoCaixaId = jaPromovido.Id });
        }

        // expense -> saida, income -> entrada
        var tipo = entry.Type?.ToLowerInvariant() == "income" ? "entrada" : "saida";

        // Valor e forma como no vínculo automático (CashEntryLinker.Espelhar).
        var result = await registrarMovUseCase.ExecuteAsync(new RegistrarMovimentoCaixaCommand(
            EmpresaId: entry.EmpresaId.Value,
            Tipo: tipo,
            Valor: Math.Abs(entry.Amount),
            Descricao: entry.Description,
            LojaId: entry.LojaId,
            Metodo: FormaPagamentoMobile.ParaErp(entry.Metodo),
            Referencia: referencia,
            DataMovimento: entry.CreatedAt,
            RegistradoPorUserId: ResolveUserId(),
            RegistradoPorNome: entry.LastOperatorName,
            Origem: "mobile"));

        entry.ErpMovimentoCaixaId = result.Id;
        await db.SaveChangesAsync(ct);

        log.LogInformation("Mobile cash {MobileId} promovido a Movimento {ErpId} ({Tipo}).", entry.Id, result.Id, tipo);
        return Ok(new { erpMovimentoCaixaId = result.Id });
    }

    [HttpPost("{id}/unlink")]
    [Authorize(Policy = "Operador")]
    public async Task<IActionResult> Unlink(string id, [FromQuery] Guid? empresaId, CancellationToken ct)
    {
        if (!TryResolveEmpresaId(empresaId, out var emp, out var err)) return err!;
        var entry = await db.Set<CashEntry>().FirstOrDefaultAsync(c => c.Id == id && c.EmpresaId == emp, ct);
        if (entry == null) return NotFound();

        entry.ErpMovimentoCaixaId = null;
        await db.SaveChangesAsync(ct);

        log.LogInformation("Mobile cash {Id} unlink.", id);
        return NoContent();
    }

    private Guid? ResolveUserId()
    {
        var sub = User.FindFirstValue("sub") ?? User.FindFirstValue(ClaimTypes.NameIdentifier);
        return Guid.TryParse(sub, out var g) ? g : null;
    }
}

public record MobileCashSummary(
    string Id,
    string Type,
    decimal Amount,
    string Description,
    DateTime CreatedAt,
    Guid? EmpresaId,
    Guid? LojaId,
    Guid? ErpMovimentoCaixaId,
    string? LastDeviceId,
    string? LastOperatorName
);
