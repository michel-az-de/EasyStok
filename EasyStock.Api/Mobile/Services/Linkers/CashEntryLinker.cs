using EasyStock.Domain.Entities.Mobile;
using EasyStock.Infra.Postgre.Data;

namespace EasyStock.Api.Mobile.Services.Linkers;

/// <summary>
/// Auto-linker: promove <c>CashEntry</c> mobile a <c>MovimentoCaixa</c> ERP.
///
/// Extraido do god-Service <c>SyncAutoLinker</c> (F8). Strategy isolada
/// pra economizar contexto e facilitar testes individuais. Facade continua
/// expondo o pipeline completo via RunAsync + BackfillAsync.
/// </summary>
public sealed class CashEntryLinker(
    EasyStockDbContext db,
    ILogger<CashEntryLinker> log,
    ICaixaRepository? caixa = null)
{
    /// <summary>Chave que liga o movimento do ERP ao lançamento do PWA.</summary>
    public static string ReferenciaDe(CashEntry lancamento) => $"mobile:{lancamento.Id}";

    private static string TipoErp(CashEntry lancamento) =>
        string.Equals(lancamento.Type, "income", StringComparison.OrdinalIgnoreCase) ? "entrada" : "saida";

    /// <summary>
    /// Leva tipo, valor, descrição e forma do lançamento ao movimento. Usado ao promover e,
    /// desde o #1520, quando o lançamento é editado no PWA.
    /// </summary>
    public static void Espelhar(CashEntry lancamento, MovimentoCaixa movimento)
    {
        movimento.Tipo = TipoErp(lancamento);
        movimento.Valor = Math.Abs(lancamento.Amount);
        movimento.Descricao = lancamento.Description;
        movimento.Metodo = FormaPagamentoMobile.ParaErp(lancamento.Metodo);
    }

    /// <summary>
    /// Não vira movimento do ERP: excluído no PWA antes de ser promovido (#1520), arquivo do histórico importado (marca
    /// NaoPromoverEm, #2813) ou já ligado a um movimento.
    /// </summary>
    private static bool ForaDoVinculo(CashEntry lancamento) =>
        lancamento.DeletedAt != null || lancamento.NaoPromoverEm != null
        || (lancamento.ErpMovimentoCaixaId is { } id && id != Guid.Empty);

    public async Task ExecuteAsync(IEnumerable<string> mobileCashIds, Guid? empresaId)
    {
        var idsList = mobileCashIds as ICollection<string> ?? mobileCashIds.ToList();
        if (!empresaId.HasValue)
        {
            log.LogWarning(
                "AutoLink MovimentoCaixa SKIPPED: device nao pareado (empresaId=null), {Count} entradas ficam orfas em mobile_cash_entries",
                idsList.Count);
            return;
        }
        var created = 0;
        var idempotentSkip = 0;
        var errorSkip = 0;
        foreach (var ceid in idsList)
        {
            try
            {
                var mobileCE = await db.Set<CashEntry>().IgnoreQueryFilters()
                    .FirstOrDefaultAsync(c => c.Id == ceid && c.EmpresaId == empresaId);
                if (mobileCE == null || ForaDoVinculo(mobileCE)) { idempotentSkip++; continue; }

                // #3592: com o repositório do caixa, a conferência e a gravação ficam atrás da trava que o Promover e o
                // fechamento tomam; sem ela, o duplo vínculo e o lançamento depois do retrato do dia voltavam.
                var vinculado = caixa is null
                    ? await VincularAsync(mobileCE, empresaId.Value)
                    : await db.ExecuteInTransactionSemRetryAsync(async ct =>
                    {
                        await caixa.TravarSaidasAsync(empresaId.Value, mobileCE.LojaId, ct);
                        // #4149: enquanto esperava, o aparelho pode ter editado ou excluído o lançamento.
                        await db.Entry(mobileCE).ReloadAsync(ct);
                        if (db.Entry(mobileCE).State == EntityState.Detached || ForaDoVinculo(mobileCE)) return false;
                        return await VincularAsync(mobileCE, empresaId.Value);
                    });
                if (vinculado) created++; else idempotentSkip++;
            }
            catch (Exception ex)
            {
                errorSkip++;
                log.LogError(ex,
                    "AutoLink MovimentoCaixa FALHOU mobile={MobileId} empresaId={EmpresaId} exType={ExType}: {Mensagem}",
                    ceid, empresaId, ex.GetType().Name, ex.Message);
            }
        }
        log.LogInformation(
            "AutoLink MovimentoCaixa summary empresaId={EmpresaId} total={Total} created={Created} idempotent={Idempotent} errors={Errors}",
            empresaId, idsList.Count, created, idempotentSkip, errorSkip);
    }

    /// <summary>Liga o lançamento ao movimento já gravado com a mesma referência ou cria o movimento. True se criou.</summary>
    private async Task<bool> VincularAsync(CashEntry mobileCE, Guid empresaId)
    {
        var referencia = ReferenciaDe(mobileCE);
        var jaPromovido = await db.Set<MovimentoCaixa>().IgnoreQueryFilters()
            .FirstOrDefaultAsync(m => m.EmpresaId == empresaId && m.Referencia == referencia);
        if (jaPromovido != null)
        {
            mobileCE.ErpMovimentoCaixaId = jaPromovido.Id;
            if (db.ChangeTracker.HasChanges()) await db.SaveChangesAsync();
            log.LogInformation("AutoLink MovimentoCaixa (idempotente): mobile={MobileId} → erp={ErpId}", mobileCE.Id, jaPromovido.Id);
            return false;
        }

        var tipo = TipoErp(mobileCE);
        var dataMovimento = await InstanteNoCaixa.DoRegistroAsync(db, empresaId, mobileCE.CreatedAt, mobileCE.LojaId);
        var mov = MovimentoCaixa.Criar(empresaId, tipo, mobileCE.Amount, dataMovimento, mobileCE.LojaId);
        Espelhar(mobileCE, mov);
        mov.Origem = "mobile";
        mov.RegistradoPorNome = mobileCE.LastOperatorName;
        mov.Referencia = referencia;

        db.Add(mov);
        mobileCE.ErpMovimentoCaixaId = mov.Id;
        try
        {
            if (db.ChangeTracker.HasChanges()) await db.SaveChangesAsync();
        }
        catch
        {
            // O próximo item do lote não pode regravar o movimento que falhou.
            db.Entry(mov).State = EntityState.Detached;
            mobileCE.ErpMovimentoCaixaId = null;
            throw;
        }
        log.LogInformation("AutoLink MovimentoCaixa CRIADO: mobile={MobileId} → erp={ErpId} tipo={Tipo} valor={Valor}",
            mobileCE.Id, mov.Id, tipo, mov.Valor);
        return true;
    }
}
