using EasyStock.Application.Common;
using EasyStock.Application.UseCases.Producao;
using EasyStock.Domain.Defaults;
using EasyStock.Domain.Entities.Mobile;
using EasyStock.Domain.Services;
using EasyStock.Domain.ValueObjects;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Infra.Postgre.Repositories;

namespace EasyStock.Api.Mobile.Services.Linkers;

/// <summary>
/// Auto-linker: promove <c>Batch</c> mobile a <c>Lote</c> ERP. Cria ItemEstoque
/// + MovimentacaoEstoque (Entrada) idempotente para cada LoteItem (F8-A).
/// Idempotente via FindByMobileBatchIdAsync + CodigoInterno="lote:loteId:produtoId".
///
/// Extraido do god-Service <c>SyncAutoLinker</c> (F8).
/// <para>
/// #1526: depois da entrada, baixa insumo e embalagem pela receita com a mesma regra da produção do
/// console (<see cref="BaixaDeInsumosDaProducao"/>: prato marcado baixa a receita toda; embalagem desce
/// sempre; falta avisa e não trava). No PWA, Qty conta pacotes: porções = Qty, peso = Qty × WeightG.
/// </para>
/// </summary>
public sealed class BatchLinker(
    EasyStockDbContext db,
    ILoteRepository loteRepo,
    LoteMobileEstadoReconciler loteEstado,
    ILogger<BatchLinker> log,
    BaixaDeInsumosDaProducao? baixaDeInsumos = null)
{
    /// <summary>Marcador em <c>Lote.Observacoes</c>: a baixa de insumo falhou e o reenvio do lote a refaz (#3925).</summary>
    public const string AvisoDeBaixaPendente = "Insumos: baixa pendente, reenvie o lote";

    internal static string CodigoDoLote(Batch batch)
    {
        // #2317: só o namespace novo usa UUID integral. Não altera códigos dos lotes legados.
        if (batch.Id.Length == 39 && batch.Id.StartsWith("b2-", StringComparison.Ordinal)
            && Guid.TryParseExact(batch.Id[3..], "D", out var uuid))
            return uuid.ToString("N").ToUpperInvariant();

        var codigoBase = !string.IsNullOrWhiteSpace(batch.Lote) ? batch.Lote
            : !string.IsNullOrWhiteSpace(batch.Code) ? batch.Code : $"LOT-{batch.CreatedAt:yyMMdd}";
        var sufixo = new string(batch.Id.TakeLast(6).Where(char.IsLetterOrDigit).ToArray());
        return string.IsNullOrEmpty(sufixo) ? codigoBase : codigoBase + "-" + sufixo;
    }
    public async Task ExecuteAsync(IEnumerable<string> mobileBatchIds, Guid? empresaId)
    {
        var idsList = mobileBatchIds as ICollection<string> ?? mobileBatchIds.ToList();
        if (!empresaId.HasValue)
        {
            log.LogWarning(
                "AutoLink Lote SKIPPED: device nao pareado (empresaId=null), {Count} lotes ficam orfaos em mobile_batches",
                idsList.Count);
            return;
        }
        var created = 0;
        var idempotentSkip = 0;
        var errorSkip = 0;
        foreach (var bid in idsList)
        {
            try
            {
                var mobileB = await db.Set<Batch>().IgnoreQueryFilters()
                    .Include(b => b.Items)
                    .FirstOrDefaultAsync(b => b.Id == bid && b.EmpresaId == empresaId);
                if (mobileB == null) { idempotentSkip++; continue; }
                if (mobileB.ErpLoteId.HasValue && mobileB.ErpLoteId.Value != Guid.Empty)
                {
                    await RefazerInsumosDoLoteRestauradoAsync(mobileB);
                    idempotentSkip++;
                    continue;
                }

                var jaPromovido = await loteRepo.FindByMobileBatchIdAsync(empresaId.Value, mobileB.Id);
                if (jaPromovido != null)
                {
                    mobileB.ErpLoteId = jaPromovido.Id;
                    // Grava já: o vínculo não pode depender do lote seguinte dar certo.
                    await db.SaveChangesAsync();
                    idempotentSkip++;
                    log.LogInformation("AutoLink Lote (idempotente): mobile={MobileId} → erp={ErpId}", bid, jaPromovido.Id);
                    continue;
                }

                // #3760 (mobile-sync-2): produto do lote ainda sem vínculo com o ERP. Promover agora criaria o lote sem
                // ProdutoId (sem entrada nem baixa de insumo) e ele nunca mais voltaria ao linker. Fica pendente.
                var produtosDoLote = mobileB.Items.Select(i => i.ProductId).Where(id => !string.IsNullOrWhiteSpace(id)).Distinct().ToList();
                if (produtosDoLote.Count > 0 && await db.Set<Product>().IgnoreQueryFilters()
                        .AnyAsync(p => produtosDoLote.Contains(p.Id) && p.EmpresaId == empresaId && p.ErpProductId == null))
                {
                    errorSkip++;
                    log.LogWarning("AutoLink Lote ADIADO: mobile={MobileId} tem produto sem vinculo ERP; tenta de novo no proximo envio", bid);
                    continue;
                }

                var codigo = CodigoDoLote(mobileB);

                var lote = Lote.Criar(empresaId.Value, codigo, mobileB.CreatedAt, mobileB.LojaId);
                lote.MobileBatchId = mobileB.Id;
                lote.OperadorNome = mobileB.LastOperatorName;
                lote.Origem = "mobile";

                foreach (var item in mobileB.Items)
                {
                    Guid? produtoIdResolved = null;
                    if (!string.IsNullOrWhiteSpace(item.ProductId))
                    {
                        // A referencia mobile e a ponte ERP precisam pertencer a mesma empresa do lote.
                        produtoIdResolved = await db.Set<Product>().IgnoreQueryFilters()
                            .Where(p => p.Id == item.ProductId && p.EmpresaId == empresaId)
                            .Join(db.Set<Produto>().IgnoreQueryFilters().Where(p => p.EmpresaId == empresaId),
                                p => p.ErpProductId, p => (Guid?)p.Id, (_, p) => (Guid?)p.Id)
                            .FirstOrDefaultAsync();
                    }
                    lote.Itens.Add(new LoteItem
                    {
                        Id = Guid.NewGuid(),
                        LoteId = lote.Id,
                        ProdutoId = produtoIdResolved,
                        Nome = item.Name,
                        Emoji = item.Emoji,
                        Unidade = item.Unit,
                        Quantidade = item.Qty,
                        PesoG = item.WeightG,
                        ValidadeDias = item.ValidityDays,
                        ExpiraEm = item.ExpiresAt,
                        CriadoEm = DateTime.UtcNow
                    });
                }

                lote.Finalizar();
                await loteRepo.AddAsync(lote);
                mobileB.ErpLoteId = lote.Id;
                if (db.ChangeTracker.HasChanges()) await db.SaveChangesAsync();
                created++;
                log.LogInformation("F2 Lote CRIADO: mobile={MobileId} → erp={ErpId} itens={N}",
                    bid, lote.Id, lote.Itens.Count);

                await EnsureEntradaEstoqueDoLoteAsync(lote);
                await BaixarInsumosDoLoteAsync(lote);

                // #1464: lote que ja chega excluido/descartado no primeiro sync. #1543: o excluido baixa
                // o insumo acima e o devolve aqui, como qualquer outro; assim, se for restaurado depois,
                // a baixa e refeita pelo mesmo caminho.
                await loteEstado.AplicarAsync(mobileB);
                if (db.ChangeTracker.HasChanges()) await db.SaveChangesAsync();
            }
            catch (Exception ex)
            {
                errorSkip++;
                // #1543: o que este lote deixou pela metade nao pode ir ao banco com o proximo lote nem
                // com os pedidos, que agora sao vinculados depois.
                db.DescartarMudancasPendentes();
                log.LogError(ex,
                    "F2 AutoLink Lote FALHOU mobile={MobileId} empresaId={EmpresaId} exType={ExType}: {Mensagem}",
                    bid, empresaId, ex.GetType().Name, ex.Message);
            }
        }
        log.LogInformation(
            "AutoLink Lote summary empresaId={EmpresaId} total={Total} created={Created} idempotent={Idempotent} errors={Errors}",
            empresaId, idsList.Count, created, idempotentSkip, errorSkip);
    }

    /// <summary>
    /// #1543: a exclusão do lote devolve o insumo (<see cref="LoteMobileEstadoReconciler"/>); se o lote
    /// volta a valer, a baixa é refeita. Só refaz quando a última baixa do lote foi devolvida pela
    /// exclusão: lote antigo, que nunca teve baixa, e baixa que alguém estornou à mão no ERP não
    /// voltam por causa de um reenvio.
    /// </summary>
    private async Task RefazerInsumosDoLoteRestauradoAsync(Batch mobileB)
    {
        if (baixaDeInsumos is null || mobileB.Excluido) return;
        var lote = await db.Set<Lote>().IgnoreQueryFilters().Include(l => l.Itens)
            .FirstOrDefaultAsync(l => l.Id == mobileB.ErpLoteId && l.EmpresaId == mobileB.EmpresaId);
        if (lote is null) return;

        // #2003 (estoque-21): pelo documento do lote; a descricao cobre as saidas gravadas antes dele.
        var descricao = $"{BaixaDeInsumosDaProducao.PrefixoDaDescricao} {lote.Codigo}";
        var documento = BaixaDeInsumosDaProducao.DocumentoDaProducao(lote.Codigo);
        var saidas = await db.Set<MovimentacaoEstoque>().IgnoreQueryFilters().AsNoTracking()
            .Where(m => m.EmpresaId == lote.EmpresaId && (m.DocumentoReferencia == documento || m.Descricao == descricao)
                        && m.Tipo == TipoMovimentacaoEstoque.Saida)
            .Select(m => new { m.Id, m.CriadoEm, m.EstornadaEm })
            .ToListAsync();
        // Nunca baixou, ou a baixa esta valendo: nada a refazer.
        // #3925: baixa que falhou deixou o marcador no lote; o reenvio a refaz (a trava e a idempotência ficam na baixa).
        if (saidas.Count == 0)
        {
            if (PossuiMarcador(lote.Observacoes)) await BaixarInsumosDoLoteAsync(lote);
            return;
        }
        if (saidas.Any(s => s.EstornadaEm is null))
        {
            // #3925: a saída já foi gravada; o marcador que sobrou (só o aviso falhou depois) sai aqui.
            if (PossuiMarcador(lote.Observacoes)) await AjustarMarcadorAsync(lote, pendente: false);
            return;
        }

        // A ultima baixa e o conjunto de saidas do mesmo instante (uma por lote de insumo). So volta
        // inteira: se alguem estornou parte dela a mao, refazer pela receita desfaria essa correcao.
        var instante = saidas.Max(s => s.CriadoEm);
        var ultimaBaixa = saidas.Where(s => s.CriadoEm == instante).Select(s => (Guid?)s.Id).ToList();
        var devolvidasPelaExclusao = await db.Set<MovimentacaoEstoque>().IgnoreQueryFilters().AsNoTracking()
            .CountAsync(m => m.EmpresaId == lote.EmpresaId && ultimaBaixa.Contains(m.MovimentacaoEstornadaId)
                             && m.MotivoEstorno == LoteMobileEstadoReconciler.MotivoDoEstornoDeInsumo);
        if (devolvidasPelaExclusao == ultimaBaixa.Count) await BaixarInsumosDoLoteAsync(lote);
        else if (devolvidasPelaExclusao > 0)
            log.LogWarning(
                "Lote {Codigo} restaurado: parte da baixa de insumo foi estornada à mão no ERP, então ela não foi refeita. Confira o insumo do lote.",
                lote.Codigo);
    }

    /// <summary>
    /// #1526: baixa de insumo e embalagem do lote, uma vez só (a saída leva "Insumo da produção {codigo}").
    /// Falha aqui não derruba o sync: o lote e a entrada já estão gravados. #3925: a falha deixa
    /// <see cref="AvisoDeBaixaPendente"/> no lote, e o reenvio refaz.
    /// </summary>
    private async Task BaixarInsumosDoLoteAsync(Lote lote)
    {
        if (baixaDeInsumos is null) return;
        try
        {
            var pratos = new List<PratoParaBaixa>();
            foreach (var item in lote.Itens.Where(i => i.ProdutoId.HasValue && i.Quantidade > 0))
            {
                var produto = await db.Set<Produto>().IgnoreQueryFilters().AsNoTracking()
                    .FirstOrDefaultAsync(p => p.Id == item.ProdutoId && p.EmpresaId == lote.EmpresaId);
                if (produto is null) continue;
                pratos.Add(new PratoParaBaixa(produto, item.Quantidade, item.PesoG is { } peso ? item.Quantidade * peso : null));
            }
            if (pratos.Count == 0) return;

            // #3925: o contexto é compartilhado entre os lotes do envio. Sem isso, o FOR UPDATE devolve o
            // ItemEstoque rastreado pelo lote anterior, com saldo e xmin velhos (outro caixa pode ter vendido).
            DesanexarEstoque();

            // #3915: conferir o saldo e baixar na mesma transação; o FOR UPDATE da conferência só vale até o commit.
            var avisos = await db.ExecuteInTransactionSemRetryAsync<IReadOnlyList<string>?>(async ct =>
            {
                // #3925: a trava do lote vem antes da checagem; dois envios do mesmo lote se enfileiram aqui e o
                // segundo enxerga a saída do primeiro. Saída estornada não conta: o lote foi excluído e voltou (#1543).
                // A trava é SQL: só existe no banco relacional (o InMemory dos testes unitários pula a linha).
                if (db.Database.IsRelational())
                    await db.Database.SqlQuery<Guid>($"""
                        SELECT "Id" AS "Value" FROM lotes WHERE "EmpresaId" = {lote.EmpresaId} AND "Id" = {lote.Id} FOR UPDATE
                        """).ToListAsync(ct);
                if (await LoteMobileEstadoReconciler.SaidasDeInsumoAbertas(db, lote).AsNoTracking().AnyAsync(ct)) return null;
                return await baixaDeInsumos.BaixarAsync(lote.EmpresaId, pratos, lote.Codigo, lote.DataProducao, ct, lote.LojaId);
            });
            if (avisos is null)
            {
                // #3925: a saída já existia (a baixa gravou e só o aviso falhou); o marcador que sobrou sai agora.
                if (PossuiMarcador(lote.Observacoes)) await AjustarMarcadorAsync(lote, pendente: false);
                return;
            }
            if (avisos.Count == 0 && !PossuiMarcador(lote.Observacoes)) return;
            foreach (var aviso in avisos)
                log.LogWarning("Baixa de insumo do lote {Codigo} (PWA): {Aviso}", lote.Codigo, aviso);
            var rastreado = await db.Set<Lote>().FirstOrDefaultAsync(l => l.Id == lote.Id && l.EmpresaId == lote.EmpresaId);
            if (rastreado is not null)
            {
                var observacoes = TirarMarcador(rastreado.Observacoes);
                if (avisos.Count > 0) observacoes = Juntar(observacoes, $"Insumos: {string.Join(" ", avisos)}");
                if (observacoes != rastreado.Observacoes)
                {
                    rastreado.Observacoes = observacoes;
                    await db.SaveChangesAsync();
                }
            }
        }
        catch (Exception ex)
        {
            // #1543: a baixa pode ter falhado no meio. O que ela deixou no contexto nao pode ir ao banco
            // no proximo SaveChanges (insumo baixado pela metade, sem a saida que o explica).
            db.DescartarMudancasPendentes();
            DesanexarEstoque();
            log.LogError(ex, "Baixa de insumo do lote {LoteId} (PWA) FALHOU: {Tipo}: {Mensagem}", lote.Id, ex.GetType().Name, ex.Message);
            await AjustarMarcadorAsync(lote, pendente: true);
        }
    }

    /// <summary>#3925: põe ou tira <see cref="AvisoDeBaixaPendente"/> num SaveChanges próprio; falhar aqui só vai ao log.</summary>
    private async Task AjustarMarcadorAsync(Lote lote, bool pendente)
    {
        try
        {
            var rastreado = await db.Set<Lote>().FirstOrDefaultAsync(l => l.Id == lote.Id && l.EmpresaId == lote.EmpresaId);
            if (rastreado is null || PossuiMarcador(rastreado.Observacoes) == pendente) return;
            rastreado.Observacoes = pendente
                ? Juntar(rastreado.Observacoes, AvisoDeBaixaPendente)
                : TirarMarcador(rastreado.Observacoes);
            await db.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            db.DescartarMudancasPendentes();
            log.LogError(ex, "Marcador de baixa pendente do lote {LoteId} (PWA) não foi ajustado", lote.Id);
        }
    }

    // Só entidades sem pendência saem do rastreamento: o resto segue para o SaveChanges de quem chamou.
    private void DesanexarEstoque()
    {
        foreach (var entrada in db.ChangeTracker.Entries()
                     .Where(e => e.Entity is ItemEstoque or MovimentacaoEstoque && e.State == EntityState.Unchanged).ToList())
            entrada.State = EntityState.Detached;
    }

    private static bool PossuiMarcador(string? observacoes) =>
        observacoes?.Contains(AvisoDeBaixaPendente, StringComparison.Ordinal) == true;

    private static string? TirarMarcador(string? observacoes)
    {
        if (observacoes is null) return null;
        var restante = string.Join(" ", observacoes.Split(AvisoDeBaixaPendente).Select(p => p.Trim()).Where(p => p.Length > 0));
        return restante.Length == 0 ? null : restante;
    }

    private static string Juntar(string? atual, string novo) =>
        string.Join(" ", new[] { atual, novo }.Where(t => !string.IsNullOrWhiteSpace(t)));

    // O codigo que o PWA gerou pode ter caractere que o VO recusa; sem codigo e melhor que sem entrada.
    private static CodigoLote? CodigoDoLote(string codigo)
    {
        try { return CodigoLote.From(codigo); }
        catch (ArgumentException) { return null; }
    }

    /// <summary>
    /// F8-A — Cria ItemEstoque + MovimentacaoEstoque (Entrada) para cada LoteItem.
    /// Idempotente: CodigoInterno="lote:loteId:produtoId".
    /// </summary>
    private async Task EnsureEntradaEstoqueDoLoteAsync(Lote lote)
    {
        foreach (var item in lote.Itens.Where(i => i.ProdutoId.HasValue && i.Quantidade > 0))
        {
            try
            {
                var codigoInterno = $"lote:{lote.Id}:{item.ProdutoId}";
                var jaTem = await db.Set<ItemEstoque>().IgnoreQueryFilters().AsNoTracking()
                    .AnyAsync(ie => ie.EmpresaId == lote.EmpresaId && ie.CodigoInterno == codigoInterno);
                if (jaTem)
                {
                    log.LogInformation("F8-A skip (idempotente): lote={LoteId} produto={ProdutoId} codigoInterno={Codigo}",
                        lote.Id, item.ProdutoId, codigoInterno);
                    continue;
                }

                var produto = await db.Set<Produto>().IgnoreQueryFilters().AsNoTracking()
                    .FirstOrDefaultAsync(p => p.Id == item.ProdutoId && p.EmpresaId == lote.EmpresaId);
                if (produto == null)
                {
                    log.LogWarning("F8-A: produto {ProdutoId} nao existe; pulando entrada do lote {LoteId}",
                        item.ProdutoId, lote.Id);
                    continue;
                }

                var custoUnit = produto.CustoReferencia ?? Dinheiro.Zero;
                var precoVenda = produto.PrecoReferencia;
                // #2083 (A3): ExpiraEm é um instante UTC. A validade é o dia da etiqueta em Brasília; a data UTC
                // somava um dia ao lote feito depois das 21h. #4053: o dia vai como meia-noite UTC (o Postgres
                // recusa Kind=Unspecified).
                Validade? validade = item.ExpiraEm.HasValue
                    ? Validade.From(HorarioBrasil.CivilComoInstanteUtc(OperacionalFuso.DataOperacional(item.ExpiraEm.Value)))
                    : null;
                var qtd = Quantidade.From(item.Quantidade);
                // #2003 (estoque-20): o item de estoque leva o codigo do lote, como na entrada do console
                // (RegistrarEntradaEstoque). Sem ele aparecia como "sem lote" em "Vencidos com saldo" e no Estoque do dia.
                var codigoDoLote = CodigoDoLote(lote.Codigo);
                var categoria = await db.Set<Categoria>().IgnoreQueryFilters().AsNoTracking()
                    .FirstOrDefaultAsync(c => c.Id == produto.CategoriaId);
                var configuracao = await ConfiguracaoLojaRepository.DaLojaAsync(db.Set<ConfiguracaoLoja>(), lote.EmpresaId, lote.LojaId);

                var itemEstoque = ItemEstoque.CriarParaEntrada(
                    id: Guid.NewGuid(),
                    empresaId: lote.EmpresaId,
                    produto: produto,
                    variacao: null,
                    quantidade: qtd,
                    custoUnitario: custoUnit,
                    precoVendaSugerido: precoVenda,
                    dataEntrada: lote.DataProducao,
                    codigoInterno: codigoInterno,
                    codigoLote: codigoDoLote,
                    codigoMarketplace: null,
                    variacaoDescricao: null,
                    cor: null,
                    tamanho: null,
                    descricaoAnuncio: null,
                    dimensoesReais: null,
                    fornecedorNome: null,
                    validade: validade,
                    observacoes: $"Auto-gerado pelo F8-A a partir do Lote {lote.Codigo}",
                    criadoEm: DateTime.UtcNow);
                if (lote.LojaId.HasValue) itemEstoque.LojaId = lote.LojaId;

                var limiares = LimiarEstoqueResolver.Resolver(produto, categoria, configuracao);
                itemEstoque.QuantidadeMinima = limiares.QuantidadeMinima;
                itemEstoque.QuantidadeCritica = limiares.QuantidadeCritica;
                itemEstoque.RecalcularIndicadores(lote.DataProducao, configuracao?.DiasAlertaParado ?? OperacionalDefaults.DiasAlertaParado);

                db.Add(itemEstoque);

                var movimentacao = MovimentacaoEstoque.CriarEntrada(
                    id: Guid.NewGuid(),
                    empresaId: lote.EmpresaId,
                    item: itemEstoque,
                    natureza: NaturezaMovimentacaoEstoque.Producao,
                    quantidade: qtd,
                    valorUnitario: custoUnit,
                    dataMovimentacao: lote.DataProducao,
                    descricao: $"Producao lote {lote.Codigo}",
                    documentoReferencia: $"lote:{lote.Id}",
                    criadoEm: DateTime.UtcNow);
                db.Add(movimentacao);

                await db.SaveChangesAsync();
                log.LogInformation(
                    "F8-A ItemEstoque + Movimentacao CRIADOS: lote={LoteId} produto={ProdutoId} qtd={Qtd}",
                    lote.Id, item.ProdutoId, item.Quantidade);
            }
            catch (Exception ex)
            {
                // #1543: a entrada que nao gravou sai do contexto; senao o proximo SaveChanges a tenta de novo
                // junto com o que vier depois.
                db.DescartarMudancasPendentes();
                log.LogError(ex,
                    "F8-A FALHOU pra lote={LoteId} produto={ProdutoId}: {Tipo}: {Mensagem}",
                    lote.Id, item.ProdutoId, ex.GetType().Name, ex.Message);
            }
        }
    }
}
