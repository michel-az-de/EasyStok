using EasyStock.Domain.ValueObjects;
using EasyStock.Application.Events.Pedidos;
using EasyStock.Application.Ports.Output.Integration;
using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Application.UseCases.AtualizarStatusPedido;
using EasyStock.Application.UseCases.Common;
using EasyStock.Application.UseCases.CriarPedido;
using EasyStock.Domain.Entities.Mobile;
using EasyStock.Domain.Entities.Pagamentos;
using EasyStock.Domain.Enums.Pagamentos;
using EasyStock.Domain.Sales;
using EasyStock.Infra.Postgre.Data;

namespace EasyStock.Api.Mobile.Services.Linkers;

/// <summary>
/// Auto-linker: promove <c>Order</c> mobile a <c>Pedido</c> ERP. Maior linker da F8:
/// orquestra criação do pedido via CriarPedidoUseCase, links de FKs (Cliente, Produto),
/// sync de status (F8-F), match de cliente por nome (F9-B), e quando entregue: cria
/// Pagamento + MovCaixa (F7-A/F8-C), Venda (F8-G), saída de estoque (F8-J).
///
/// Idempotente em múltiplas camadas: FindByMobileOrderIdAsync, Guid.TryParse do mobile.Id,
/// AnyAsync para Pagamento, DocumentoReferencia para estoque, mobileO.ErpVendaId para Venda.
///
/// Extraido do god-Service <c>SyncAutoLinker</c> (F8 final).
/// <para>
/// #1543 — quem é dono do quê. Pedido que <b>nasceu no aparelho</b>: o aparelho manda; o status do
/// Pedido do ERP espelha o dele e o estoque sai pelo <see cref="MobileStockReconciler"/>. Pedido que
/// <b>nasceu no ERP</b> (console, site, atendimento) e o aparelho só avançou: a troca de status passa
/// pela esteira do ERP (<see cref="AtualizarStatusPedidoUseCase"/>: máquina de estados, estoque,
/// outbox e avisos). Antes o status desse pedido era gravado direto na tabela, por fora de tudo isso.
/// </para>
/// </summary>
public sealed partial class OrderLinker(
    EasyStockDbContext db,
    IPedidoRepository pedidoRepo,
    MobileStockReconciler stockReconciler,
    MobileSaleSyncService saleSync,
    CriarPedidoUseCase criarPedidoUseCase,
    ILogger<OrderLinker> log,
    ICaixaRepository caixa,
    AtualizarStatusPedidoUseCase? atualizarStatus = null,
    IPublicadorEventoIntegracao? publicadorEventos = null,
    IVagaOcupadaRepository? vagas = null)
{
    /// <summary>Motivo da vaga solta porque o aparelho cancelou o pedido (#3474). Só essa volta no desfazer.</summary>
    public const string MotivoVagaCanceladaNoAparelho = "Pedido cancelado no aparelho";

    /// <summary>Até quanto tempo depois a entrega feita no aparelho ainda avisa o cliente (#3075).</summary>
    public static readonly TimeSpan JanelaDoAvisoDeEntrega = TimeSpan.FromHours(2);

    /// <summary>
    /// #3328: o <see cref="CriarPedidoUseCase"/> recusa agenda que já passou ("Data agendada precisa ser no futuro."),
    /// regra certa para o pedido criado no console. A venda feita no aparelho cuja hora marcada venceu antes do envio
    /// (o APK chegou a atrasar de 5 a 29 dias) não pode ficar sem Pedido por isso: leva ao ERP só a agenda que ainda
    /// vai acontecer, e a vencida segue sem agendamento. Mesma leitura de Kind do use case (sem Kind é UTC).
    /// </summary>
    /// <returns>A agenda em UTC se for depois de <paramref name="agoraUtc"/>; senão <c>null</c>.</returns>
    public static DateTime? AgendaQueAindaVaiAcontecer(DateTime? agendadoNoAparelho, DateTime agoraUtc)
    {
        var agenda = DataUtc.ParaUtcOpcional(agendadoNoAparelho);
        return agenda.HasValue && agenda.Value > agoraUtc ? agenda : null;
    }

    public async Task ExecuteAsync(IEnumerable<string> mobileOrderIds, Guid? empresaId)
    {
        var idsList = mobileOrderIds as ICollection<string> ?? mobileOrderIds.ToList();
        if (!empresaId.HasValue)
        {
            log.LogWarning(
                "AutoLink Pedido SKIPPED: device nao pareado (empresaId=null), {Count} pedidos ficam orfaos em mobile_orders",
                idsList.Count);
            return;
        }
        var processed = 0;
        var errorSkip = 0;
        foreach (var oid in idsList)
        {
            try
            {
                var mobileO = await db.Set<Order>().IgnoreQueryFilters()
                    .Include(o => o.Items)
                    .FirstOrDefaultAsync(o => o.Id == oid && o.EmpresaId == empresaId);
                if (mobileO == null) continue;
                // #4149: o EF devolve a cópia que o envio deixou, e outro envio pode ter mudado o pedido na espera da trava.
                await RelerDoAparelhoAsync(mobileO);
                // O vínculo regrava UpdatedAt ao criar o pedido; a hora que o aparelho mandou é esta.
                var carimboDoAparelho = mobileO.UpdatedAt;
                processed++;

                Guid? pedidoIdResolvido = null;

                if (mobileO.ErpPedidoId.HasValue && mobileO.ErpPedidoId.Value != Guid.Empty)
                {
                    pedidoIdResolvido = mobileO.ErpPedidoId.Value;
                }
                else
                {
                    var jaPromovido = await pedidoRepo.FindByMobileOrderIdAsync(empresaId.Value, mobileO.Id);
                    if (jaPromovido != null)
                    {
                        mobileO.ErpPedidoId = jaPromovido.Id;
                        mobileO.UpdatedAt = DateTime.UtcNow;
                        pedidoIdResolvido = jaPromovido.Id;
                        log.LogInformation("AutoLink Pedido (idempotente MobileOrderId): mobile={MobileId} → erp={ErpId}", oid, jaPromovido.Id);
                    }
                    // F6 idempotencia: pull web→mobile retornou Pedido web com Guid,
                    // APK reenfileirou de volta com mobile.Id=Guid.
                    else if (Guid.TryParse(mobileO.Id, out var pedidoIdAsGuid))
                    {
                        var pedidoExistente = await pedidoRepo.GetByIdAsync(empresaId.Value, pedidoIdAsGuid);
                        if (pedidoExistente != null)
                        {
                            mobileO.ErpPedidoId = pedidoExistente.Id;
                            mobileO.UpdatedAt = DateTime.UtcNow;
                            if (string.IsNullOrEmpty(pedidoExistente.MobileOrderId))
                            {
                                pedidoExistente.MobileOrderId = mobileO.Id;
                                await pedidoRepo.UpdateAsync(pedidoExistente);
                            }
                            pedidoIdResolvido = pedidoExistente.Id;
                            log.LogInformation("AutoLink Pedido (idempotente Guid eco): mobile={MobileId} ↔ erp={ErpId}",
                                oid, pedidoExistente.Id);
                        }
                    }

                    if (pedidoIdResolvido == null)
                    {
                        Client? mClient = null;
                        if (!string.IsNullOrWhiteSpace(mobileO.ClientId))
                        {
                            mClient = await db.Set<Client>().IgnoreQueryFilters().AsNoTracking()
                                .FirstOrDefaultAsync(c => c.Id == mobileO.ClientId && c.EmpresaId == empresaId);
                        }

                        // #3930: linha zerada no aparelho antes do primeiro envio não vira item; o CriarPedido recusaria o pedido inteiro.
                        var itens = mobileO.Items.Where(i => i.Qty > 0).Select(i => new CriarPedidoItemInput(
                            Nome: i.Name,
                            Quantidade: i.Qty,
                            PrecoUnitario: i.UnitPrice,
                            ProdutoId: null,
                            Emoji: i.Emoji,
                            Unidade: i.Unit,
                            Observacao: null
                        )).ToList();

                        var clienteNomeFinal = !string.IsNullOrWhiteSpace(mobileO.ClientSnapshotName)
                            ? mobileO.ClientSnapshotName
                            : (mClient?.Name ?? "Avulso");
                        var agenda = AgendaQueAindaVaiAcontecer(mobileO.ScheduledDeliveryAt, DateTime.UtcNow);
                        if (mobileO.ScheduledDeliveryAt.HasValue && agenda is null)
                            log.LogInformation(
                                "AutoLink Pedido: agenda {Agenda:o} do aparelho ja passou, pedido criado sem agendamento mobile={MobileId}",
                                mobileO.ScheduledDeliveryAt, oid);
                        var result = await criarPedidoUseCase.ExecuteAsync(new CriarPedidoCommand(
                            EmpresaId: empresaId.Value,
                            LojaId: mobileO.LojaId,
                            ClienteId: null,
                            ClienteNomeAdHoc: clienteNomeFinal,
                            ClienteAptAdHoc: mClient?.Apt,
                            ClienteTelefoneAdHoc: mClient?.Phone,
                            Observacoes: mobileO.Notes,
                            Origem: Pedido.OrigemDoAparelho,
                            MobileOrderId: mobileO.Id,
                            Itens: itens,
                            CriadoPorUserId: null,
                            CriadoPorNome: mobileO.LastOperatorName,
                            AgendadoParaEm: agenda,
                            CriadoEmOriginal: mobileO.CreatedAt,
                            Canal: mobileO.Channel
                        ));

                        try
                        {
                            Guid? clienteFk = null;
                            if (mClient?.ErpClienteId.HasValue == true)
                            {
                                var existeErp = await db.Set<Cliente>().IgnoreQueryFilters().AsNoTracking()
                                    .AnyAsync(c => c.Id == mClient.ErpClienteId.Value && c.EmpresaId == empresaId);
                                if (existeErp) clienteFk = mClient.ErpClienteId;
                            }
                            if (clienteFk.HasValue)
                            {
                                await db.Set<Pedido>().IgnoreQueryFilters()
                                    .Where(p => p.Id == result.Id)
                                    .ExecuteUpdateAsync(s => s.SetProperty(p => p.ClienteId, clienteFk));
                            }

                            var productIds = mobileO.Items.Where(i => !string.IsNullOrWhiteSpace(i.ProductId))
                                .Select(i => i.ProductId).Distinct().ToList();
                            var produtoMap = await db.Set<Product>().IgnoreQueryFilters().AsNoTracking()
                                .Where(p => productIds.Contains(p.Id) && p.EmpresaId == empresaId)
                                .Join(db.Set<Produto>().IgnoreQueryFilters().Where(p => p.EmpresaId == empresaId),
                                    p => p.ErpProductId, p => (Guid?)p.Id, (mobile, produto) => new { mobile.Id, ErpProductId = (Guid?)produto.Id })
                                .ToDictionaryAsync(p => p.Id, p => p.ErpProductId);

                            // #1571: o id do item é sorteado, então casar por posição na ordem do id ligava
                            // o produto ao item errado em pedido com mais de um produto (e a esteira baixava
                            // o produto trocado). Casa pelo conteúdo com que o item acabou de ser criado.
                            var semProduto = await db.Set<PedidoItem>().IgnoreQueryFilters()
                                .Where(pi => pi.PedidoId == result.Id)
                                .ToListAsync();
                            foreach (var mobItem in mobileO.Items)
                            {
                                var doItem = semProduto.FirstOrDefault(pi =>
                                    pi.Nome == mobItem.Name.Trim() && pi.Quantidade == mobItem.Qty && pi.PrecoUnitario == mobItem.UnitPrice);
                                if (doItem is null) continue;
                                semProduto.Remove(doItem);
                                if (!string.IsNullOrWhiteSpace(mobItem.ProductId)
                                    && produtoMap.TryGetValue(mobItem.ProductId, out var prodFk)
                                    && prodFk.HasValue)
                                {
                                    doItem.ProdutoId = prodFk;
                                }
                            }
                            if (db.ChangeTracker.HasChanges()) await db.SaveChangesAsync();
                        }
                        catch (Exception linkEx)
                        {
                            log.LogWarning(linkEx, "Pedido {ErpId}: falha ao linkar Cliente/Produto FKs (pedido criado mas ad-hoc). {Msg}",
                                result.Id, linkEx.Message);
                        }

                        mobileO.ErpPedidoId = result.Id;
                        mobileO.UpdatedAt = DateTime.UtcNow;
                        if (db.ChangeTracker.HasChanges()) await db.SaveChangesAsync();
                        pedidoIdResolvido = result.Id;
                        log.LogInformation("AutoLink Pedido CRIADO: mobile={MobileId} → erp={ErpId} status={Status}",
                            oid, result.Id, mobileO.Status);
                    }
                }

                if (!pedidoIdResolvido.HasValue) continue;
                // #3492: daqui para baixo grava no pedido; ele tem de existir na empresa do aparelho.
                if (!await db.Set<Pedido>().IgnoreQueryFilters().AsNoTracking()
                        .AnyAsync(p => p.Id == pedidoIdResolvido.Value && p.EmpresaId == empresaId))
                {
                    log.LogWarning(
                        "AutoLink Pedido ignorado: pedido do ERP {ErpId} não encontrado na empresa {EmpresaId} (mobile={MobileId})",
                        pedidoIdResolvido.Value, empresaId, oid);
                    continue;
                }
                // Historico da primeira carga nao recria pagamento, venda ou baixa no backfill.
                if (await db.Set<Pedido>().AnyAsync(p => p.Id == pedidoIdResolvido.Value && p.Origem == LegacySnapshotImportService.HistoryOrigin))
                {
                    // So o pronto importado que foi entregue depois pode registrar recebimento novo.
                    // O estoque desse pedido ja estava incluido no saldo inicial do snapshot.
                    if (mobileO.Status == "entregue" && mobileO.Metodo is not null
                        && await db.Set<PedidoEvento>().AnyAsync(e => e.PedidoId == pedidoIdResolvido.Value && e.Tipo == "importado" && e.StatusNovo == "pronto"))
                    {
                        if (!await LevarStatusAEsteiraAsync(pedidoIdResolvido.Value, mobileO)) continue;
                        await RegistrarEntregaNoCaixaAsync(pedidoIdResolvido.Value, mobileO, empresaId.Value, carimboDoAparelho);
                    }
                    continue;
                }

                // O vinculo fica gravado antes do status: se a esteira recusar a troca, o que ela
                // deixou pela metade e descartado sem levar o vinculo junto.
                if (db.ChangeTracker.HasChanges()) await db.SaveChangesAsync();
                var nasceuNoErp = await SyncMutationDispatcher.PedidoNasceuNoErpAsync(db, empresaId, pedidoIdResolvido.Value);
                if (nasceuNoErp) await AlinharAgendaComOConsoleAsync(pedidoIdResolvido.Value, mobileO, empresaId.Value);
                if (!nasceuNoErp && await ReenvioDoStatusJaLevadoAsync(pedidoIdResolvido.Value, mobileO))
                {
                    await EnsureClienteLinkAsync(pedidoIdResolvido.Value, mobileO);
                    continue;
                }

                // F8-F: o status do aparelho chega ao Pedido do ERP.
                var erpAcompanhou = true;
                if (nasceuNoErp) erpAcompanhou = await LevarStatusAEsteiraAsync(pedidoIdResolvido.Value, mobileO);
                var espelho = nasceuNoErp ? EspelhoDoStatus.SemTroca : await EnsureStatusSyncAsync(pedidoIdResolvido.Value, mobileO);
                // #3836: perdeu a corrida para o console (o pedido ficou em outro status): a marca de levado fica, mas
                // recebimento e Venda não rodam num pedido que o ERP não entregou.
                if (!nasceuNoErp) erpAcompanhou = espelho.Acompanhou;
                if (!nasceuNoErp) await AcertarVagaDeEntregaAsync(pedidoIdResolvido.Value, empresaId.Value);
                await EnsureClienteLinkAsync(pedidoIdResolvido.Value, mobileO);
                // Depois do vínculo do cliente: sem ClienteId o aviso não tem para quem ir.
                if (espelho.Trocou)
                    await PublicarEntregaAsync(pedidoIdResolvido.Value, mobileO, espelho.StatusAnterior!, espelho.LojaId, carimboDoAparelho);

                // F7-A — Pagamento auto quando mobileO.Status == "entregue" (entregar no aparelho e receber).
                // Se a esteira recusou a entrega do pedido do ERP, ele não está entregue: não recebe.
                if (erpAcompanhou && EhEntregue(mobileO.Status))
                    erpAcompanhou = await RegistrarEntregaNoCaixaAsync(pedidoIdResolvido.Value, mobileO, empresaId.Value, carimboDoAparelho);
                // A Venda do pedido do ERP é deste vínculo (o envio não mexe nela): só é marcada como
                // cancelada quando a esteira aceitou o cancelamento.
                else if (nasceuNoErp && erpAcompanhou && string.Equals(mobileO.Status, "cancelado", StringComparison.OrdinalIgnoreCase))
                    await CancelarVendaAsync(mobileO);
                // #1543: o estoque do pedido do ERP e da esteira dele. No pedido do aparelho, o produto pode
                // ter sido ligado ao ERP so agora (nasceu no mesmo envio); a baixa que nao pode sair no
                // envio sai aqui, em qualquer status que ja desconta. Pedido que o ERP nao acompanhou (cancelado
                // no meio do envio) nao baixa de novo o que o cancelamento estornou (#3836).
                if (!nasceuNoErp && erpAcompanhou && SyncMutationDispatcher.StatusDescontaEstoque(mobileO.Status))
                    await EnsureStockSaidaAsync(mobileO);
            }
            catch (Exception ex)
            {
                errorSkip++;
                // O que este pedido deixou pela metade não pode ir ao banco junto com o próximo.
                db.DescartarMudancasPendentes();
                log.LogError(ex,
                    "AutoLink Pedido FALHOU mobile={MobileId} empresaId={EmpresaId} exType={ExType}: {Mensagem}",
                    oid, empresaId, ex.GetType().Name, ex.Message);
            }
        }
        log.LogInformation(
            "AutoLink Pedido summary empresaId={EmpresaId} total={Total} processed={Processed} errors={Errors}",
            empresaId, idsList.Count, processed, errorSkip);
    }

    private static readonly HashSet<string> StatusQueOAparelhoManda = ["aguardando", "preparando", "pronto", "entregue", "cancelado"];

    /// <summary>
    /// #3776 (mobile-sync-6): o pedido do aparelho só se liga ao cliente do ERP de mesmo nome quando o telefone bate
    /// (mesmo celular em qualquer grafia: DDI 55, zero do tronco, nono dígito, #3341) e é um só. Nome sem telefone junta homônimos e leva histórico e aviso à pessoa errada.
    /// </summary>
    public static Guid? ClienteQueCasa(IReadOnlyList<(Guid Id, string? Telefone)> candidatosDeMesmoNome, string? telefoneDoPedido)
    {
        var formas = TelefoneE164.FormasDeBusca(telefoneDoPedido);
        if (formas.Count == 0) return null;
        var casam = candidatosDeMesmoNome.Where(c => TelefoneE164.FormasDeBusca(c.Telefone).Intersect(formas).Any()).Select(c => c.Id).Take(2).ToList();
        return casam.Count == 1 ? casam[0] : null;
    }

    /// <summary>Início da observação do recebimento que este vínculo registra sozinho na entrega (F7-A).</summary>
    public const string MarcaDoRecebimentoAutomatico = "Auto-registrado pelo F7-A";

    /// <summary>
    /// #1543 — o aparelho avançou (ou cancelou) um pedido que nasceu no ERP. A troca passa pelo caso de
    /// uso do ERP: valida a transição, baixa ou devolve o estoque pelos itens do pedido, grava o evento
    /// e publica no outbox.
    /// <para>
    /// O aparelho junta na fila os toques do mesmo pedido e manda só o último status ("pronto" para um
    /// pedido que o ERP ainda tem em "aguardando"). A esteira não aceita salto, então o caminho é
    /// percorrido passo a passo (<see cref="PedidoStateMachine.CaminhoPelaCozinha"/>).
    /// </para>
    /// <para>
    /// Sem caminho (pedido aguardando pagamento ou aprovação, pedido já cancelado no ERP), o ERP fica
    /// como estava. Se a esteira recusa um passo, os passos já dados ficam (cada um é uma troca válida
    /// e gravada) e o pedido para ali. O motivo vai para o log, e o próximo envio do pedido, ou o
    /// backfill, retoma de onde parou.
    /// </para>
    /// </summary>
    /// <returns>Se o pedido do ERP terminou no status que o aparelho mandou.</returns>
    private async Task<bool> LevarStatusAEsteiraAsync(Guid pedidoId, Order mobileO)
    {
        var alvoTexto = (mobileO.Status ?? "").ToLowerInvariant();
        if (!StatusQueOAparelhoManda.Contains(alvoTexto) || mobileO.EmpresaId is not { } empresaId) return false;
        if (!StatusPedidoMapper.TryParse(alvoTexto, out var alvo)) return false;
        try
        {
            var atualTexto = await db.Set<Pedido>().IgnoreQueryFilters().AsNoTracking()
                .Where(p => p.Id == pedidoId && p.EmpresaId == empresaId).Select(p => p.Status).FirstOrDefaultAsync();
            if (!StatusPedidoMapper.TryParse(atualTexto, out var atual)) return false;
            if (atual == alvo) return true;
            // #3835: rascunho e aguardando_aprovacao_baba não descem para o aparelho; "cancelado" vindo dele é eco de
            // uma carga antiga, não decisão de quem opera. O ERP fica como está e o espelho deixa de guardar o
            // "cancelado", que o backfill reaplicaria depois da aprovação (aprovado_baba tem caminho para cancelado).
            if (atual is StatusPedido.Rascunho or StatusPedido.AguardandoAprovacaoBaba or StatusPedido.AguardandoAceiteCanal)
            {
                log.LogWarning("Pedido do ERP {ErpId}: está em {De}, ainda não é da cozinha, e o aparelho {Device} mandou {Para}. Ignorado.",
                    pedidoId, atualTexto, mobileO.LastDeviceId, alvoTexto);
                await DescartarStatusDoEspelhoAsync(mobileO);
                return false;
            }
            if (atualizarStatus is null)
            {
                log.LogWarning("Pedido do ERP {ErpId}: o aparelho pediu {Status}, mas a esteira não está disponível neste contexto. Nada foi gravado.",
                    pedidoId, alvoTexto);
                return false;
            }
            if (PedidoStateMachine.CaminhoPelaCozinha(atual, alvo) is not { } caminho)
            {
                log.LogWarning("Pedido do ERP {ErpId}: está em {De} e o aparelho {Device} pediu {Para}. Não há caminho na esteira; o ERP fica como está.",
                    pedidoId, atualTexto, mobileO.LastDeviceId, alvoTexto);
                return false;
            }

            var nivel = alvo == StatusPedido.Cancelado && await SoTemRecebimentoDoProprioVinculoAsync(pedidoId, empresaId)
                ? NivelAcesso.Gerente
                : NivelAcesso.Operador;
            for (var i = 0; i < caminho.Count; i++)
            {
                // Cada passo com o seu instante (o último é o do toque), para a trilha do pedido sair na ordem.
                var ocorridoEm = mobileO.UpdatedAt.AddMilliseconds(i - (caminho.Count - 1));
                var resultado = await atualizarStatus.ExecuteAsync(new AtualizarStatusPedidoCommand(
                    empresaId, pedidoId, StatusPedidoMapper.Format(caminho[i]),
                    UsuarioNome: mobileO.LastOperatorName,
                    Origem: SyncMutationDispatcher.OrigemDoPwa,
                    OcorridoEm: ocorridoEm,
                    NivelSolicitante: nivel));
                if (resultado is null)
                {
                    log.LogWarning("Pedido do ERP {ErpId}: a esteira não achou o pedido ao levar {Status}.", pedidoId, alvoTexto);
                    return false;
                }
            }
            log.LogInformation("Pedido do ERP {ErpId}: {De} → {Para} pela esteira, a pedido do aparelho {Device}.",
                pedidoId, atualTexto, alvoTexto, mobileO.LastDeviceId);
            return true;
        }
        catch (Exception ex)
        {
            // O caso de uso pode ter mexido em entidades antes de recusar; nada disso vai ao banco.
            db.DescartarMudancasPendentes();
            log.LogWarning(ex, "Pedido do ERP {ErpId}: a esteira recusou {Status} vindo do aparelho: {Msg}",
                pedidoId, alvoTexto, ex.Message);
            return false;
        }
    }

    /// <summary>
    /// #3895: o eco do aparelho de um pedido que nasceu no ERP (console, site, WhatsApp) pode subir com a data velha, de antes do
    /// reagendamento do console, e o sync não a aplica mais. Se o Order difere do Pedido, assume a data do Pedido, como o
    /// console faria (#3892). Lê o Pedido depois do save do vínculo e escreve com compare-and-set sobre a data do Order lida
    /// agora: um reagendamento concorrente do console (que já grava o Order) não é pisado, e o próximo vínculo realinha.
    /// </summary>
    private Task AlinharAgendaComOConsoleAsync(Guid pedidoId, Order mobileO, Guid empresaId) =>
        AlinharAgendaAsync(db, mobileO.Id, pedidoId, empresaId);

    /// <summary>
    /// Lê o Order ANTES do Pedido: o console grava os dois num commit só, então um commit entre as leituras deixa o Order lido
    /// velho e a CAS (que compara com ele) recusa; na ordem inversa a CAS passaria e gravaria a data velha do Pedido.
    /// </summary>
    public static async Task AlinharAgendaAsync(EasyStockDbContext db, string orderId, Guid pedidoId, Guid empresaId)
    {
        var agendaDoOrder = await db.Set<Order>().IgnoreQueryFilters().AsNoTracking()
            .Where(o => o.Id == orderId && o.EmpresaId == empresaId)
            .Select(o => new { o.ScheduledDeliveryAt }).FirstOrDefaultAsync();
        if (agendaDoOrder is null) return;
        var agendaDoPedido = await db.Set<Pedido>().IgnoreQueryFilters().AsNoTracking()
            .Where(p => p.Id == pedidoId && p.EmpresaId == empresaId)
            .Select(p => new { p.AgendadoParaEm }).FirstOrDefaultAsync();
        if (agendaDoPedido is null) return;
        await AplicarAgendaDoConsoleAsync(db, orderId, empresaId, agendaDoOrder.ScheduledDeliveryAt, agendaDoPedido.AgendadoParaEm);
    }

    /// <summary>
    /// Compare-and-set da data do Order: só grava se o Order ainda está em <paramref name="lida"/> (o ExecuteUpdate não passa
    /// pelo interceptor de auditoria, então grava também os 3 carimbos nulos, o autor e o <c>ServerUpdatedAt</c> que o pull usa).
    /// Datas comparadas em milissegundos (Pedido em µs, fio em ms); igual não escreve.
    /// <para>
    /// #3918: o autor é a marca do aparelho que gravou por último, a mesma de <see cref="Order.ReenvioDe"/> (aqui em SQL): o pull
    /// devolve a data a ele e o envio seguinte dele não vira conflito. Sem aparelho, é <see cref="Order.AlteradoPeloConsole"/>.
    /// </para>
    /// </summary>
    public static async Task<bool> AplicarAgendaDoConsoleAsync(EasyStockDbContext db, string orderId, Guid empresaId, DateTime? lida, DateTime? alvo)
    {
        var alvoMs = AteMilissegundos(alvo);
        if (AteMilissegundos(lida) == alvoMs) return false;
        var rows = await db.Set<Order>().IgnoreQueryFilters()
            .Where(o => o.Id == orderId && o.EmpresaId == empresaId && o.ScheduledDeliveryAt == lida)
            .ExecuteUpdateAsync(s => s
                .SetProperty(o => o.ScheduledDeliveryAt, alvoMs)
                .SetProperty(o => o.AgendamentoNotificadoDiaEm, (DateTime?)null)
                .SetProperty(o => o.AgendamentoNotificado1hEm, (DateTime?)null)
                .SetProperty(o => o.AgendamentoNotificado10minEm, (DateTime?)null)
                .SetProperty(o => o.LastDeviceId, o =>
                    o.LastDeviceId == null || o.LastDeviceId == Order.AlteradoPeloConsole ? Order.AlteradoPeloConsole
                    : o.LastDeviceId.StartsWith("~") ? o.LastDeviceId
                    : ("~" + o.LastDeviceId).Substring(0, 64))
                .SetProperty(o => o.ServerUpdatedAt, DateTime.UtcNow));
        return rows > 0;
    }

    private static DateTime? AteMilissegundos(DateTime? d) =>
        d is { } v ? new DateTime(v.Ticks - v.Ticks % TimeSpan.TicksPerMillisecond, v.Kind) : null;

    /// <summary>
    /// #3835: o status recusado sai do espelho (volta à raia de entrada), para o backfill não o reaplicar quando o ERP
    /// mudar de estado. O espelho ganha <c>ServerUpdatedAt</c> novo e perde o <c>LastDeviceId</c>: o pull o devolve
    /// também ao aparelho que mandou o eco, como <c>order.delete</c> enquanto o ERP for pré-operacional.
    /// </summary>
    private async Task DescartarStatusDoEspelhoAsync(Order mobileO)
    {
        await db.Set<Order>().IgnoreQueryFilters()
            .Where(o => o.Id == mobileO.Id && o.EmpresaId == mobileO.EmpresaId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(o => o.Status, "aguardando")
                // Sem autor e com carimbo novo: o pull devolve o espelho também ao aparelho que mandou o eco, que o
                // recebe como order.delete (o ERP ainda é pré-operacional) e não reenvia o "cancelado" depois da aprovação.
                .SetProperty(o => o.LastDeviceId, (string?)null)
                .SetProperty(o => o.ServerUpdatedAt, DateTime.UtcNow));
    }

    /// <summary>
    /// O aparelho cancela um pedido já entregue, e o único recebimento dele é o que este vínculo
    /// registrou sozinho no ato da entrega (<see cref="EnsurePagamentoEntregueAsync"/>). É o aparelho
    /// desfazendo a entrega que ele mesmo registrou: no ERP o cancelamento de pedido pago é do gerente,
    /// e sem este caso o pedido ficaria entregue e pago para sempre, com o aparelho dizendo cancelado.
    /// Recebimento lançado por alguém no ERP (tem usuário, ou não leva a marca do automático), ou
    /// cobrança paga no provedor, segue a regra do ERP.
    /// </summary>
    private async Task<bool> SoTemRecebimentoDoProprioVinculoAsync(Guid pedidoId, Guid empresaId)
    {
        var recebimentos = await db.Set<PedidoPagamento>().IgnoreQueryFilters().AsNoTracking()
            .Where(pp => pp.PedidoId == pedidoId)
            .Select(pp => new { pp.Observacao, pp.RegistradoPorUserId })
            .ToListAsync();
        if (recebimentos.Count == 0) return false;
        if (recebimentos.Any(r => r.RegistradoPorUserId is not null
                                  || r.Observacao?.StartsWith(MarcaDoRecebimentoAutomatico, StringComparison.Ordinal) != true))
            return false;
        return !await db.Set<CobrancaPedido>().IgnoreQueryFilters().AsNoTracking()
            .AnyAsync(c => c.PedidoId == pedidoId && c.EmpresaId == empresaId && c.Status == StatusCobrancaPedido.Paga);
    }

    /// <summary>Marca como cancelada a Venda que a entrega pelo aparelho criou. Idempotente.</summary>
    private async Task CancelarVendaAsync(Order mobileO)
    {
        try
        {
            var rastreado = await db.Set<Order>().IgnoreQueryFilters()
                .FirstOrDefaultAsync(o => o.Id == mobileO.Id && o.EmpresaId == mobileO.EmpresaId);
            if (rastreado is not null && await saleSync.CancelVendaForOrderAsync(rastreado) && db.ChangeTracker.HasChanges())
                await db.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            db.DescartarMudancasPendentes();
            log.LogWarning(ex, "Venda do pedido_mobile={MobileId} não foi marcada como cancelada: {Msg}", mobileO.Id, ex.Message);
        }
    }

    /// <summary>
    /// F8-F — espelha no Pedido do ERP o status do pedido que nasceu no aparelho. Idempotente.
    /// Devolve o status que havia antes e a loja quando a troca aconteceu, e se o ERP ficou no status do aparelho.
    /// </summary>
    private async Task<EspelhoDoStatus> EnsureStatusSyncAsync(Guid pedidoId, Order mobileO)
    {
        var alvo = (mobileO.Status ?? "").ToLowerInvariant();
        if (!StatusQueOAparelhoManda.Contains(alvo)) return EspelhoDoStatus.SemTroca;
        try
        {
            var antes = await db.Set<Pedido>().IgnoreQueryFilters().AsNoTracking()
                .Where(p => p.Id == pedidoId).Select(p => new { p.Status, p.LojaId }).FirstOrDefaultAsync();
            // #3776 (pwa-mobile-3): a hora no futuro vira o agora do servidor; a guarda de status evita sobrescrever troca concorrente.
            if (antes is null) return EspelhoDoStatus.SemTroca;
            var instante = InstanteNoCaixa.Saneado(mobileO.UpdatedAt, DateTime.UtcNow);
            var statusAntes = antes.Status;
            var rows = await db.Set<Pedido>().IgnoreQueryFilters()
                .Where(p => p.Id == pedidoId && p.Status != alvo && p.Status == statusAntes)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(p => p.Status, alvo)
                    .SetProperty(p => p.AlteradoEm, DateTime.UtcNow)
                    .SetProperty(p => p.EntreguEm, p =>
                        alvo == "entregue" ? (DateTime?)instante : p.EntreguEm)
                    .SetProperty(p => p.CanceladoEm, p =>
                        alvo == "cancelado" ? (DateTime?)instante : p.CanceladoEm));
            await MarcarStatusLevadoAsync(pedidoId, mobileO, alvo);
            if (rows == 0)
            {
                // Nenhuma linha trocada: ou o ERP já estava no status, ou o console trocou no meio (#3836).
                var agora = await db.Set<Pedido>().IgnoreQueryFilters().AsNoTracking()
                    .Where(p => p.Id == pedidoId).Select(p => p.Status).FirstOrDefaultAsync();
                return new EspelhoDoStatus(null, null, false, string.Equals(agora, alvo, StringComparison.OrdinalIgnoreCase));
            }
            log.LogInformation("F8-F Status sincronizado: pedido={ErpId} → {Status}", pedidoId, alvo);
            return new EspelhoDoStatus(antes.Status, antes.LojaId, true, true);
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "F8-F Status sync falhou pedido={ErpId}: {Msg}", pedidoId, ex.Message);
            return EspelhoDoStatus.SemTroca;
        }
    }

    /// <summary>Resultado do espelho: a troca feita (se houve) e se o ERP ficou no status que o aparelho mandou.</summary>
    private readonly record struct EspelhoDoStatus(string? StatusAnterior, Guid? LojaId, bool Trocou, bool Acompanhou)
    {
        public static EspelhoDoStatus SemTroca => new(null, null, false, true);
    }

    /// <summary>
    /// #3798: o aparelho reenvia o pedido inteiro com o último status que viu. Se esse status já chegou ao ERP e o pedido
    /// está em outro, quem mudou foi o console: o reenvio não volta o pedido nem refaz recebimento, venda, vaga ou baixa.
    /// Toque novo no aparelho (status diferente do levado) segue valendo.
    /// </summary>
    private async Task<bool> ReenvioDoStatusJaLevadoAsync(Guid pedidoId, Order mobileO)
    {
        if (!string.Equals(mobileO.StatusLevadoAoErp, mobileO.Status, StringComparison.OrdinalIgnoreCase)) return false;
        var noErp = await db.Set<Pedido>().IgnoreQueryFilters().AsNoTracking()
            .Where(p => p.Id == pedidoId && p.EmpresaId == mobileO.EmpresaId).Select(p => p.Status).FirstOrDefaultAsync();
        if (noErp is null || string.Equals(noErp, mobileO.Status, StringComparison.OrdinalIgnoreCase)) return false;
        log.LogInformation("Pedido do ERP {ErpId}: o aparelho reenviou {Status}, já levado, e o console deixou o pedido em {NoErp}. Fica como está.",
            pedidoId, mobileO.Status, noErp);
        return true;
    }

    /// <summary>
    /// #3798: depois da tentativa de espelho, o status do aparelho conta como levado, mesmo quando o console trocou o pedido
    /// no meio: vale o console (decisão 2A), e o reenvio do mesmo status não desfaz a troca.
    /// </summary>
    private async Task MarcarStatusLevadoAsync(Guid pedidoId, Order mobileO, string alvo)
    {
        try
        {
            await db.Set<Order>().IgnoreQueryFilters()
                .Where(o => o.Id == mobileO.Id && o.EmpresaId == mobileO.EmpresaId)
                .ExecuteUpdateAsync(s => s.SetProperty(o => o.StatusLevadoAoErp, alvo));
        }
        catch (Exception ex)
        {
            // Sem a marca, o próximo reenvio leva o status de novo, como antes do #3798.
            log.LogWarning(ex, "Pedido do ERP {ErpId}: o status {Status} do aparelho não ficou marcado como levado: {Msg}", pedidoId, alvo, ex.Message);
        }
    }

    /// <summary>
    /// #3474: no pedido que nasceu no aparelho, a vaga de entrega segue o status que o Pedido tem agora, e não o
    /// que este envio gravou: cancelado solta a vaga, e o cancelamento desfeito traz de volta a que foi solta aqui.
    /// Assim o envio seguinte retoma o que falhou. Mexe só na vaga.
    /// </summary>
    private async Task AcertarVagaDeEntregaAsync(Guid pedidoId, Guid empresaId)
    {
        if (vagas is null) return;
        try
        {
            var status = await db.Set<Pedido>().IgnoreQueryFilters().AsNoTracking()
                .Where(p => p.Id == pedidoId && p.EmpresaId == empresaId).Select(p => p.Status).FirstOrDefaultAsync();
            if (status is null) return;
            var mudou = status == StatusPedidoMapper.Cancelado
                ? await vagas.LiberarPorPedidoAsync(empresaId, pedidoId, MotivoVagaCanceladaNoAparelho)
                : await vagas.ReativarPorPedidoAsync(empresaId, pedidoId, MotivoVagaCanceladaNoAparelho);
            if (mudou) await db.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            db.DescartarMudancasPendentes();
            log.LogWarning(ex, "Vaga de entrega do pedido={ErpId} não foi acertada: {Msg}", pedidoId, ex.Message);
        }
    }

    /// <summary>
    /// #3075: o espelho grava o status por fora da esteira, então é ele quem publica a entrega. Sem o evento o
    /// cliente não recebe o agradecimento nem o pedido de avaliação. Só a entrega, e só a recente: pedido
    /// sincronizado dias depois não avisa fora de hora. O instante é o da chegada ao servidor, como na esteira.
    /// </summary>
    private async Task PublicarEntregaAsync(Guid pedidoId, Order mobileO, string statusAnterior, Guid? lojaId, DateTime carimboDoAparelho)
    {
        if (publicadorEventos is null || mobileO.EmpresaId is not { } empresaId
            || !string.Equals(mobileO.Status, StatusPedidoMapper.Entregue, StringComparison.OrdinalIgnoreCase)
            // Cancelado não volta: quem cancelou não recebe agradecimento nem pedido de avaliação.
            || string.Equals(statusAnterior, StatusPedidoMapper.Cancelado, StringComparison.OrdinalIgnoreCase))
            return;
        // O carimbo do aparelho é o da última edição do pedido, não o do toque em "entregue": editar um pedido já
        // entregue há dias e sincronizar reabre a janela. Aceito: o espelho só chega aqui quando o status muda.
        var agora = DateTime.UtcNow;
        if ((agora - carimboDoAparelho).Duration() > JanelaDoAvisoDeEntrega)
        {
            log.LogInformation("Pedido do ERP {ErpId}: entregue no aparelho em {Quando:o}, fora da janela do aviso. O cliente não é avisado.",
                pedidoId, carimboDoAparelho);
            return;
        }
        try
        {
            await publicadorEventos.PublicarAsync(empresaId, "pedido.mudou_status", "pedido", pedidoId,
                new PedidoMudouStatusEvent(pedidoId, empresaId, lojaId, statusAnterior, StatusPedidoMapper.Entregue,
                    SyncMutationDispatcher.OrigemDoPwa, null, mobileO.LastOperatorName, agora),
                correlationId: pedidoId.ToString());
            await db.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            db.DescartarMudancasPendentes();
            // O status já foi espelhado em outra gravação e o espelho não roda de novo: esta perda é definitiva.
            log.LogError(ex, "Pedido do ERP {ErpId}: a entrega feita no aparelho não foi publicada e não será reenviada; "
                + "o cliente fica sem o agradecimento e sem o pedido de avaliação: {Msg}", pedidoId, ex.Message);
        }
    }

    internal static bool EhEntregue(string? status) =>
        string.Equals(status, StatusPedidoMapper.Entregue, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// #4149: o recebimento, a ligação e a Venda que o envio ainda não criou gravam na mesma transação, atrás da trava do
    /// dia do Caixa que o fechamento toma. A trava vem antes da do pedido (#4032). A espera pode ser longa, então o que
    /// decide a gravação é relido depois dela.
    /// </summary>
    /// <returns>
    /// false se o pedido deixou de estar entregue na espera: o cancelamento do console já devolveu o estoque. A gravação que
    /// falha não impede a baixa de quem segue entregue.
    /// </returns>
    private async Task<bool> RegistrarEntregaNoCaixaAsync(Guid pedidoId, Order mobileO, Guid empresaId, DateTime carimboDoAparelho)
    {
        try
        {
            // Reler o pedido do aparelho desfaz o que ainda não foi gravado nele (o vínculo do histórico importado).
            if (db.ChangeTracker.HasChanges()) await db.SaveChangesAsync();
            // Reenvio e backfill de entrega já registrada não esperam o Caixa à toa.
            var pedido = await db.Set<Pedido>().IgnoreQueryFilters().AsNoTracking().FirstAsync(p => p.Id == pedidoId && p.EmpresaId == empresaId);
            if (mobileO.ErpVendaId.HasValue && pedido.VendaId.HasValue && await FaltaReceberAsync(pedido) <= 0) return true;

            return await db.ExecuteInTransactionSemRetryAsync(async ct =>
            {
                await caixa.TravarSaidasAsync(empresaId, null, ct);
                await pedidoRepo.TravarAsync(empresaId, pedidoId, ct);
                if (!await SegueEntregueAsync(pedidoId, mobileO, empresaId, ct)) return false;

                await EnsurePagamentoEntregueAsync(pedidoId, mobileO, carimboDoAparelho);
                await EnsureVendaAsync(mobileO);
                return true;
            });
        }
        catch (Exception ex)
        {
            db.DescartarMudancasPendentes();
            log.LogError(ex, "Pedido do ERP {ErpId}: o recebimento e a Venda da entrega feita no aparelho não entraram no Caixa; "
                + "só o próximo envio do pedido ou o backfill refaz: {Msg}", pedidoId, ex.Message);
            return await SegueEntregueAsync(pedidoId, mobileO, empresaId);
        }
    }

    private async Task RelerDoAparelhoAsync(Order mobileO, CancellationToken ct = default)
    {
        await db.Entry(mobileO).ReloadAsync(ct);
        // Sem soltar os itens antigos e tirá-los da lista, os novos se somariam a eles.
        foreach (var item in mobileO.Items.ToList()) db.Entry(item).State = EntityState.Detached;
        mobileO.Items.Clear();
        await db.Entry(mobileO).Collection(o => o.Items).Query().LoadAsync(ct);
    }

    /// <summary>Relê o pedido do aparelho e o do ERP: outro envio ou o cancelamento do console pode ter chegado na espera.</summary>
    private async Task<bool> SegueEntregueAsync(Guid pedidoId, Order mobileO, Guid empresaId, CancellationToken ct = default)
    {
        await RelerDoAparelhoAsync(mobileO, ct);
        var status = await db.Set<Pedido>().IgnoreQueryFilters().AsNoTracking()
            .Where(p => p.Id == pedidoId && p.EmpresaId == empresaId).Select(p => p.Status).FirstOrDefaultAsync(ct);
        return EhEntregue(status) && EhEntregue(mobileO.Status);
    }

    /// <summary>
    /// F8-G — cria Venda quando pedido entregue. Idempotente via mobileO.ErpVendaId. A falha volta ao ponto de salvamento e
    /// deixa de pé o recebimento gravado antes, na mesma transação (#4149).
    /// </summary>
    private async Task EnsureVendaAsync(Order mobileO)
    {
        try
        {
            await db.ExecutarComPontoDeSalvamentoAsync("venda_da_entrega", async () =>
            {
                var trackedOrder = await db.Set<Order>().IgnoreQueryFilters()
                    .Include(o => o.Items)
                    .FirstOrDefaultAsync(o => o.Id == mobileO.Id);
                if (trackedOrder == null) return false;

                if (!trackedOrder.ErpVendaId.HasValue)
                {
                    var created = await saleSync.CreateVendaForDeliveredOrderAsync(trackedOrder,
                        await saleSync.ItensDaVendaAsync(trackedOrder));
                    if (created && db.ChangeTracker.HasChanges())
                        await db.SaveChangesAsync();
                }

                // F9-A: popula Pedido.VendaId retroativamente.
                await LigarPedidoDoErpAVendaAsync(db, trackedOrder);
                return true;
            });
        }
        catch (Exception ex)
        {
            db.DescartarMudancasPendentes();
            log.LogWarning(ex, "F8-G Venda falhou pedido_mobile={MobileId}: {Msg}", mobileO.Id, ex.Message);
            // A Venda desfeita no banco continua anotada no pedido do aparelho em memória.
            await db.Entry(mobileO).ReloadAsync();
        }
    }

    /// <summary>
    /// #3824: liga o pedido do ERP à Venda do pedido do aparelho (<c>Pedido.VendaId</c>), só quando ainda não tem Venda
    /// (a reentrega mantém a raiz). Ponto único do envio "entregue" e do backfill; sem a ligação o caixa conta a Venda
    /// e os recebimentos do pedido.
    /// </summary>
    public static async Task LigarPedidoDoErpAVendaAsync(EasyStockDbContext db, Order order, CancellationToken ct = default)
    {
        if (order.ErpVendaId is not { } vendaId || order.ErpPedidoId is not { } pedidoId) return;
        await db.Set<Pedido>().IgnoreQueryFilters()
            .Where(p => p.Id == pedidoId && p.EmpresaId == order.EmpresaId && p.VendaId == null)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.VendaId, vendaId), ct);
    }

    /// <summary>F9-B: re-linka Pedido.ClienteId via match por nome. Idempotente.</summary>
    private async Task EnsureClienteLinkAsync(Guid pedidoId, Order mobileO)
    {
        try
        {
            var pedido = await db.Set<Pedido>().IgnoreQueryFilters().AsNoTracking()
                .FirstOrDefaultAsync(p => p.Id == pedidoId);
            if (pedido == null || pedido.ClienteId.HasValue) return;
            if (string.IsNullOrWhiteSpace(pedido.ClienteNome)) return;
            var nome = pedido.ClienteNome.Trim();
            if (string.Equals(nome, "Avulso", StringComparison.OrdinalIgnoreCase)) return;

            // O filtro do telefone vai antes do Take: homônimos sem o número não ocupam as 20 vagas.
            var formas = TelefoneE164.FormasDeBusca(pedido.ClienteTelefone).ToArray();
            if (formas.Length == 0) return;
            var candidatos = await db.Set<Cliente>().IgnoreQueryFilters().AsNoTracking()
                .Where(c => c.EmpresaId == pedido.EmpresaId
                         && c.Nome.ToLower() == nome.ToLower()
                         && c.Telefone != null
                         && formas.Contains(c.Telefone.Replace("(", "").Replace(")", "").Replace("+", "").Replace("-", "").Replace(".", "").Replace(" ", "")))
                .Select(c => new { c.Id, c.Telefone }).OrderBy(c => c.Id).Take(20).ToListAsync();
            // #3776 (mobile-sync-6): nome sozinho junta homônimos; só liga quando o telefone do pedido bate.
            if (ClienteQueCasa(candidatos.Select(c => (c.Id, c.Telefone)).ToList(), pedido.ClienteTelefone) is not { } clienteId) return;
            var rows = await db.Set<Pedido>().IgnoreQueryFilters()
                .Where(p => p.Id == pedidoId && p.ClienteId == null)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.ClienteId, clienteId));
            if (rows > 0)
                log.LogInformation("F9-B: Pedido {PedidoId} linkado ao Cliente {ClienteId} por nome+telefone nome={Nome}",
                    pedidoId, clienteId, nome);
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "F9-B EnsureClienteLink falhou pedido={PedidoId}: {Msg}", pedidoId, ex.Message);
        }
    }

    /// <summary>
    /// F8-J — garante a saída de estoque do pedido do aparelho que já desconta. O envio do pedido já
    /// baixa (dispatcher); isto cobre o produto que só ganhou vínculo com o ERP depois. Não repete o
    /// que já saiu por este pedido (pelo aparelho ou pela esteira, #1571), nem refaz saída que alguém
    /// estornou à mão no ERP.
    /// <para>
    /// A saída que um cancelamento devolveu é outra coisa: se o pedido voltou a valer (o console
    /// cancelou e o aparelho, que não sabia, entregou), ela sai de novo.
    /// </para>
    /// </summary>
    private async Task EnsureStockSaidaAsync(Order mobileO)
    {
        try
        {
            if (mobileO.EmpresaId == null) return;
            // #3941: estorno à mão e o que o console tirou do pedido são regra da própria baixa (BaixarVendaAsync), a mesma do envio.
            var linhas = new List<(Product Produto, int Quantidade)>();
            foreach (var doProduto in mobileO.Items.Where(i => !string.IsNullOrWhiteSpace(i.ProductId)).GroupBy(i => i.ProductId))
            {
                var p = await db.Set<Product>().IgnoreQueryFilters()
                    .FirstOrDefaultAsync(x => x.Id == doProduto.Key && x.EmpresaId == mobileO.EmpresaId);
                if (p is not null) linhas.Add((p, doProduto.Sum(i => i.Qty)));
            }
            foreach (var (produto, quantidade) in MobileStockReconciler.PorProdutoDoErp(linhas))
                await stockReconciler.BaixarVendaAsync(produto, quantidade, mobileO.Id, mobileO.LojaId,
                    $"Pedido mobile {mobileO.Id} -> {mobileO.Status}", mobileO.ErpPedidoId);
            if (db.ChangeTracker.HasChanges()) await db.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            // A baixa que não gravou sai do contexto; senão derruba o SaveChanges dos pedidos seguintes.
            db.DescartarMudancasPendentes();
            log.LogWarning(ex, "F8-J StockSaida falhou pedido_mobile={MobileId}: {Msg}", mobileO.Id, ex.Message);
        }
    }

    /// <summary>F7-A: o pedido entregue no aparelho fica com recebimentos somando o total. #2711: o sinal
    /// fica no dia em que entrou e a entrega grava só o restante (total menos o já recebido), com a
    /// forma da entrega; se o recebido já cobre o total, nada. Idempotente: no reenvio o restante é zero. NAO cria MovimentoCaixa "entrada" espelho: ele duplicava o pagamento no
    /// resumo do caixa e no dashboard (double-count #564 / QA BUG-004). O fluxo web/balcao nunca
    /// criou esse espelho — o mobile agora fica consistente. #4149: com a Venda já criada no envio, o recebimento leva a
    /// data dela, senão o caixa conta os dois, cada um no seu dia.</summary>
    private async Task EnsurePagamentoEntregueAsync(Guid pedidoId, Order mobileO, DateTime carimboDoAparelho)
    {
        var pedido = await db.Set<Pedido>().IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == pedidoId);
        if (pedido == null) return;
        if (pedido.Total.Valor <= 0) return;

        var restante = await FaltaReceberAsync(pedido);
        if (restante <= 0) return;

        var dataDaVenda = await db.Set<Venda>().IgnoreQueryFilters().AsNoTracking()
            .Where(v => v.Id == mobileO.ErpVendaId && v.EmpresaId == pedido.EmpresaId && v.CanceladaEm == null)
            .Select(v => (DateTime?)v.DataVenda).FirstOrDefaultAsync();

        var pagamentoId = Guid.NewGuid();
        var metodo = FormaPagamentoMobile.ParaErp(mobileO.Metodo);
        db.Add(new PedidoPagamento
        {
            Id = pagamentoId,
            PedidoId = pedido.Id,
            Metodo = metodo,
            Valor = restante,
            // #3375: o vínculo regrava UpdatedAt ao criar o pedido; o recebimento é da hora em que o aparelho entregou.
            PagoEm = dataDaVenda ?? await InstanteNoCaixa.DoRegistroAsync(db, pedido.EmpresaId, carimboDoAparelho, pedido.LojaId),
            RegistradoPorNome = mobileO.LastOperatorName,
            Observacao = mobileO.Metodo is null
                ? $"{MarcaDoRecebimentoAutomatico} (mobile→ERP). Aparelho sem forma de pagamento: assumido dinheiro."
                : $"{MarcaDoRecebimentoAutomatico} (mobile→ERP) com a forma escolhida no PWA."
        });

        // BUG-004/#564: NAO criar MovimentoCaixa "entrada" espelho aqui. Ele duplicava o
        // PedidoPagamento acima — o resumo do caixa (totalPagamentosPedidos) e o card do dashboard
        // (pagamentosNoSaldo) ja somam esse pagamento, entao o espelho fazia o mesmo dinheiro contar
        // 2x. O fluxo web/balcao (RegistrarPagamentoPedidoUseCase) nunca criou o espelho. Espelhos
        // historicos sao limpos por SQL idempotente separado (movimentos_caixa Referencia LIKE
        // 'pedido-pagamento:%').

        await db.SaveChangesAsync();
        log.LogInformation(
            "F7-A Pagamento CRIADO: pedido={ErpId} valor={Valor} de {Total} metodo={Metodo}",
            pedido.Id, restante, pedido.Total.Valor, metodo);
    }

    private async Task<decimal> FaltaReceberAsync(Pedido pedido) =>
        pedido.Total.Valor - (await db.Set<PedidoPagamento>().IgnoreQueryFilters().AsNoTracking()
            .Where(pp => pp.PedidoId == pedido.Id)
            .SumAsync(pp => (decimal?)pp.Valor) ?? 0m);
}
