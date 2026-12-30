using System.Text.Json;
using EasyStock.Api.Mobile.DTOs;
using EasyStock.Api.Mobile.Services.Linkers;
using EasyStock.Api.Services.Operacao;
using EasyStock.Application.Common;
using EasyStock.Application.UseCases.Common;
using EasyStock.Application.UseCases.EstornarMovimentoCaixa;
using EasyStock.Domain.Entities.Mobile;
using EasyStock.Domain.Sales;
using EasyStock.Domain.ValueObjects;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Infra.Postgre.Security;

namespace EasyStock.Api.Mobile.Services;

/// <summary>
/// Applies a single mobile mutation (product/client/order/batch/cashEntry/closing)
/// to the database. Extracted from SyncController to keep the HTTP layer thin.
/// All Apply* methods are last-write-wins with conflict detection via timestamps.
/// </summary>
public class SyncMutationDispatcher(
    EasyStockDbContext db,
    MobileStockReconciler stockReconciler,
    LoteMobileEstadoReconciler loteEstado,
    MobileSaleSyncService saleSync,
    OperacaoEventBroker eventBroker,
    IProdutoRepository produtoRepo,
    EstornarMovimentoCaixaUseCase estornarMovimentoCaixa,
    ILogger<SyncMutationDispatcher> log)
{
    private readonly EasyStockDbContext _db = db;
    private readonly MobileStockReconciler _stockReconciler = stockReconciler;
    private readonly LoteMobileEstadoReconciler _loteEstado = loteEstado;
    private readonly MobileSaleSyncService _saleSync = saleSync;
    private readonly OperacaoEventBroker _eventBroker = eventBroker;
    private readonly IProdutoRepository _produtoRepo = produtoRepo;
    private readonly EstornarMovimentoCaixaUseCase _estornarMovimentoCaixa = estornarMovimentoCaixa;
    private readonly ILogger<SyncMutationDispatcher> _log = log;

    // #1520 (ADR-0060): produtos que nasceram neste lote ja com o saldo do aparelho. Esse saldo
    // inclui os movimentos que vieram no mesmo lote; soma-los de novo contaria em dobro.
    private readonly HashSet<string> _nascidosComSaldoDoAparelho = new(StringComparer.Ordinal);

    /// <summary>#3935: links do Mercado Pago que este lote cancelou. Quem grava o lote os expira depois do commit.</summary>
    public List<string> PreferenciasCanceladas { get; } = [];

    private bool _snapshotImport;

    // Usado apenas pela primeira carga transacional, depois da prova de que os IDs nao existem.
    public async Task ApplySnapshotAsync(MutationDto mutation, string deviceId, string? operatorName, Guid empresaId, Guid lojaId)
    {
        _snapshotImport = true;
        try { await ApplyMutationAsync(mutation, deviceId, operatorName, empresaId, lojaId); }
        finally { _snapshotImport = false; }
    }

    public virtual async Task ApplyMutationAsync(MutationDto m, string deviceId, string? operatorName,
        Guid? empresaId, Guid? lojaId)
    {
        var parts = m.Type.Split('.');
        if (parts.Length != 2) throw new ArgumentException($"Tipo invalido: {m.Type}");
        // #1509: texto maior que a coluna derrubava o SaveChanges do lote inteiro (22001).
        operatorName = Cortar(operatorName, 64);

        switch (parts[0])
        {
            case "product":   await ApplyProduct(m, deviceId, operatorName, empresaId, lojaId);   break;
            case "client":    await ApplyClient(m, deviceId, operatorName, empresaId, lojaId);    break;
            case "order":     await ApplyOrder(m, deviceId, operatorName, empresaId, lojaId);     break;
            case "batch":     await ApplyBatch(m, deviceId, operatorName, empresaId, lojaId);     break;
            case "cashEntry" when parts[1] == "delete":
                await ApplyCashEntryDelete(m, deviceId, operatorName, empresaId);
                break;
            case "cashEntry": await ApplyCashEntry(m, deviceId, operatorName, empresaId, lojaId); break;
            case "closing":   await ApplyClosing(empresaId);                                      break;
            case "stock":     await ApplyStockDelta(m, deviceId, operatorName, empresaId);        break;
            default: throw new ArgumentException($"Entidade desconhecida: {parts[0]}");
        }
    }

    // Executada antes do push: uma entidade historica recusada nao pode deixar o stock.delta
    // do mesmo envio ser aceito separadamente (cancelamento/descarte no PWA gera ambos).
    public async Task ValidateLegacyHistoryAsync(MutationDto m, Guid? empresaId)
    {
        if (m.Type is not ("order.upsert" or "batch.upsert") || m.Payload.ValueKind != System.Text.Json.JsonValueKind.Object) return;
        // O DTO aceita Id/id; a pre-validacao precisa usar a mesma identidade antes de qualquer delta.
        var keys = m.Payload.EnumerateObject().Where(p => string.Equals(p.Name, "id", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (keys.Length > 1) throw new InvalidOperationException("LEGACY_HISTORY_READ_ONLY: identificacao ambigua; envio inteiro preservado sem aplicar.");
        if (keys.Length == 0 || keys[0].Value.ValueKind != System.Text.Json.JsonValueKind.String) return;
        var entityId = keys[0].Value.GetString();
        if (m.Type == "order.upsert")
        {
            var order = await _db.Set<Order>().Include(x => x.Items).FirstOrDefaultAsync(x => x.Id == entityId && x.EmpresaId == empresaId);
            if (order?.ErpPedidoId is { } id && await _db.Set<Pedido>().AnyAsync(p => p.Id == id && p.Origem == LegacySnapshotImportService.HistoryOrigin))
            {
                OrderDto? dto;
                try { dto = m.Payload.Deserialize<OrderDto>(SyncDtoConverters.JsonOpts); }
                catch (System.Text.Json.JsonException) { throw new InvalidOperationException("LEGACY_HISTORY_READ_ONLY: alteracao historica malformada; envio inteiro preservado sem aplicar."); }
                if (dto is null) throw new InvalidOperationException("LEGACY_HISTORY_READ_ONLY: pedido historico invalido.");
                await AssertHistoricalOrderUpdateAsync(order, dto);
            }
        }
        else if (m.Type == "batch.upsert")
        {
            var batch = await _db.Set<Batch>().FirstOrDefaultAsync(x => x.Id == entityId && x.EmpresaId == empresaId);
            if (batch?.ErpLoteId is { } id && await _db.Set<Lote>().AnyAsync(l => l.Id == id && l.Origem == LegacySnapshotImportService.HistoryOrigin))
            {
                BatchDto? dto;
                try { dto = m.Payload.Deserialize<BatchDto>(SyncDtoConverters.JsonOpts); }
                catch (System.Text.Json.JsonException) { throw new InvalidOperationException("LEGACY_HISTORY_READ_ONLY: alteracao historica malformada; envio inteiro preservado sem aplicar."); }
                if (dto is null || batch.Excluido != (dto.Deleted == true) || batch.Descartado != (dto.Discarded == true))
                    throw new InvalidOperationException("LEGACY_HISTORY_READ_ONLY: lote historico importado exige reconciliacao para excluir ou descartar.");
            }
        }
    }

    private async Task AssertHistoricalOrderUpdateAsync(Order existing, OrderDto dto)
    {
        var erpStatus = await _db.Set<Pedido>().AsNoTracking()
            .Where(p => p.Id == existing.ErpPedidoId && p.EmpresaId == existing.EmpresaId).Select(p => p.Status).SingleOrDefaultAsync();
        if (erpStatus != existing.Status)
            throw new InvalidOperationException("LEGACY_HISTORY_READ_ONLY: o pedido mudou no ERP; confira a esteira antes de alterar o historico no aparelho.");
        AssertHistoricalOrderUpdate(existing, dto);
    }
    private static void AssertHistoricalOrderUpdate(Order existing, OrderDto dto)
    {
        var sameItems = dto.Items is not null && existing.Items.Select(i => (i.ProductId, i.Name, i.Emoji, i.Unit, i.Qty, i.UnitPrice)).Order()
            .SequenceEqual(dto.Items.Select(i => (i.ProductId, i.Name, i.Emoji, i.Unit, QtyDoEspelho(i.Qty), i.UnitPrice)).Order());
        var sameBase = sameItems && existing.Total == dto.Total && existing.ClientId == dto.ClientId
            && existing.ClientSnapshotName == dto.ClientSnapshot?.Name && existing.ClientSnapshotRef == dto.ClientSnapshot?.Ref
            && CarimboMs(existing.CreatedAt) == dto.CreatedAt;
        if (sameBase && existing.Status == "pronto"
            && (dto.Status == "pronto" || dto.Status == "entregue" && FormaPagamentoMobile.Normalizar(dto.Metodo) is not null)) return;
        // Um reenvio integral identico e inofensivo; nao confundir eco com reabertura do historico.
        var historyEqual = System.Text.Json.Nodes.JsonNode.DeepEquals(
            System.Text.Json.Nodes.JsonNode.Parse(existing.HistoryJson ?? "null"),
            dto.History.HasValue ? System.Text.Json.Nodes.JsonNode.Parse(dto.History.Value.GetRawText()) : null);
        if (sameBase && existing.Status == dto.Status && existing.Notes == dto.Notes && existing.Metodo == FormaPagamentoMobile.Normalizar(dto.Metodo)
            && CarimboMs(existing.UpdatedAt) == dto.UpdatedAt && existing.ConfirmedBy == dto.ConfirmedBy
            && existing.ConfirmedAt == MsParaUtc(dto.ConfirmedAt) && existing.FactAt == MsParaUtc(dto.FactAt)
            && existing.ScheduledDeliveryAt == MsParaUtc(dto.ScheduledDeliveryAt) && historyEqual) return;
        throw new InvalidOperationException("LEGACY_HISTORY_READ_ONLY: pedido historico importado; apenas conferencia e entrega de um pedido pronto, sem alterar itens/cliente e com pagamento informado na entrega, podem continuar automaticamente.");
    }

    /// <summary>
    /// O id do cadastro é global e a RLS (#2180) esconde a linha de outra empresa. Sem esta checagem sob
    /// bypass o INSERT bate na PK e o lote inteiro volta 409. Só a existência sai do bypass, nenhum dado.
    /// </summary>
    private async Task<bool> ExisteEmOutraEmpresaAsync<T>(string id, Guid? empresaId) where T : class
    {
        await using var rls = await _db.UseRowLevelSecurityBypassAsync();
        return await _db.Set<T>().AsNoTracking()
            .AnyAsync(x => EF.Property<string>(x, "Id") == id && EF.Property<Guid?>(x, "EmpresaId") != empresaId);
    }

    private async Task ApplyProduct(MutationDto m, string deviceId, string? operatorName,
        Guid? empresaId, Guid? lojaId)
    {
        var dto = CaberNasColunas(m.Payload.Deserialize<ProductDto>(SyncDtoConverters.JsonOpts)!);
        // #1520: com movimento de estoque ("stock.delta") o saldo do cadastro nao e gravado em
        // produto que ja existe; so vale quando o produto nasce aqui.
        var saldoVemNoCadastro = dto.StockByDelta != true && m.Payload.TryGetProperty("stock", out _);
        // Auditoria 2026-04-30 (CRITICAL fix): tenant guard.
        // FindAsync enxerga o produto criado neste mesmo lote, ainda nao salvo.
        var existing = await _db.Set<Product>().FindAsync(dto.Id);
        if (existing != null && existing.EmpresaId != empresaId
            || existing is null && await ExisteEmOutraEmpresaAsync<Product>(dto.Id, empresaId))
            throw new CadastroDeOutraEmpresaException();

        // Onda 5: conflict detection. Tolerância de 2s pra clock skew.
        // #1520: compara com o carimbo do servidor (quando ele gravou), nao com UpdatedAt.
        if (existing != null && m.Ts > 0)
        {
            var serverTsMs = CarimboMs(existing.ServerUpdatedAt);
            if (serverTsMs > m.Ts + 2000 && existing.LastDeviceId != null && existing.LastDeviceId != deviceId)
            {
                throw new ConflictException(
                    $"Servidor já tem versão mais nova ({DateTimeOffset.FromUnixTimeMilliseconds(serverTsMs):HH:mm:ss}) " +
                    $"editada por {existing.LastOperatorName ?? "outro device"}",
                    SyncDtoConverters.Serialize(SyncDtoConverters.ToDto(existing)));
            }
        }

        if (existing == null)
        {
            _db.Add(new Product
            {
                Id = dto.Id, Name = dto.Name, Emoji = dto.Emoji, Category = dto.Category,
                Unit = dto.Unit, Price = CabeNaColuna(dto.Price) ? dto.Price : null, Stock = dto.Stock,
                IsCustom = dto.Custom ?? false,
                Sku = dto.Sku,
                DefaultWeightG = dto.DefaultWeightG,
                DefaultValidityDays = dto.DefaultValidityDays,
                Cost = CustoValido(dto.Cost),
                MinStock = MinimoValido(dto.MinStock),
                LastDeviceId = deviceId,
                LastOperatorName = operatorName,
                EmpresaId = empresaId,
                LojaId = lojaId
            });
            if (dto.StockByDelta == true) _nascidosComSaldoDoAparelho.Add(dto.Id);
        }
        else
        {
            existing.Name = dto.Name;
            existing.Emoji = dto.Emoji;
            existing.Category = dto.Category;
            existing.Unit = dto.Unit;
            if (CabeNaColuna(dto.Price)) existing.Price = dto.Price;
            if (saldoVemNoCadastro) existing.Stock = dto.Stock;
            existing.UpdatedAt = DateTime.UtcNow;
            existing.LastDeviceId = deviceId;
            existing.LastOperatorName = operatorName;
            if (existing.EmpresaId == null && empresaId.HasValue) existing.EmpresaId = empresaId;
            if (existing.LojaId == null && lojaId.HasValue) existing.LojaId = lojaId;
            if (dto.Sku is not null)                 existing.Sku = dto.Sku;
            if (dto.DefaultWeightG.HasValue)         existing.DefaultWeightG = dto.DefaultWeightG;
            if (dto.DefaultValidityDays.HasValue)    existing.DefaultValidityDays = dto.DefaultValidityDays;
            // #1467: so mexe quando o campo veio no payload (null explicito = apagado no PWA).
            if (m.Payload.TryGetProperty("cost", out _) && CabeNaColuna(dto.Cost)) existing.Cost = CustoValido(dto.Cost);
            if (m.Payload.TryGetProperty("minStock", out _)) existing.MinStock = MinimoValido(dto.MinStock);
        }
    }

    /// <summary>
    /// #1520 (ADR-0060) — soma um movimento de estoque do aparelho ao espelho do produto. E o
    /// unico caminho, alem do saldo absoluto do cadastro de aparelho antigo, que altera
    /// <c>mobile_products.Stock</c>: pedido e lote nao recontam o que o aparelho ja contou.
    /// </summary>
    private async Task ApplyStockDelta(MutationDto m, string deviceId, string? operatorName, Guid? empresaId)
    {
        var dto = m.Payload.Deserialize<StockDeltaDto>(SyncDtoConverters.JsonOpts)!;
        // FindAsync enxerga o produto criado neste mesmo lote, ainda nao salvo.
        var p = await _db.Set<Product>().FindAsync(dto.ProductId);
        if (p == null || p.EmpresaId != empresaId)
            throw new InvalidOperationException(
                $"Movimento de estoque de {dto.Qty:+#;-#;0} não aplicado: o produto '{dto.ProductId}' não existe no servidor.");
        if (dto.Qty == 0 || _nascidosComSaldoDoAparelho.Contains(p.Id)) return;
        p.Stock += dto.Qty;
        p.UpdatedAt = DateTime.UtcNow;
        p.LastDeviceId = deviceId;
        p.LastOperatorName = operatorName;
    }

    private static decimal? CustoValido(decimal? c) => c is >= 0 and <= TetoDoValor ? c : null;
    private static int? MinimoValido(int? q) => q is >= 0 ? q : null;

    private async Task ApplyClient(MutationDto m, string deviceId, string? operatorName,
        Guid? empresaId, Guid? lojaId)
    {
        var dto = CaberNasColunas(m.Payload.Deserialize<ClientDto>(SyncDtoConverters.JsonOpts)!);
        // Auditoria 2026-04-30 (CRITICAL fix tenant): filtra por empresa.
        var existing = await _db.Set<Client>()
            .FirstOrDefaultAsync(c => c.Id == dto.Id && c.EmpresaId == empresaId);
        // Id global: verifica apenas a existencia, sem carregar dados de outro tenant.
        if (existing is null && await ExisteEmOutraEmpresaAsync<Client>(dto.Id, empresaId))
            throw new CadastroDeOutraEmpresaException();
        var lastOrderDate = DateTimeOffset.FromUnixTimeMilliseconds(dto.LastOrder).UtcDateTime;
        if (existing == null)
        {
            _db.Add(new Client
            {
                Id = dto.Id, Name = dto.Name, Apt = dto.Apt, Address = dto.Address,
                Phone = dto.Phone, LastOrder = lastOrderDate, OrderCount = dto.OrderCount,
                LastDeviceId = deviceId,
                LastOperatorName = operatorName,
                EmpresaId = empresaId,
                LojaId = lojaId
            });
        }
        else
        {
            // CLI-2: a edição no app chega ao Cliente do ERP ligado (mesma empresa).
            var erp = existing.ErpClienteId is { } erpId && empresaId.HasValue
                ? await _db.Set<Cliente>().IgnoreQueryFilters()
                    .FirstOrDefaultAsync(c => c.Id == erpId && c.EmpresaId == empresaId.Value)
                : null;
            if (erp != null) await RecusarSeOConsoleEditouDepoisAsync(m, erp, existing);

            existing.Name = dto.Name;
            existing.Apt = dto.Apt;
            existing.Address = dto.Address;
            existing.Phone = dto.Phone;
            existing.LastOrder = lastOrderDate;
            existing.OrderCount = dto.OrderCount;
            existing.UpdatedAt = DateTime.UtcNow;
            existing.LastDeviceId = deviceId;
            existing.LastOperatorName = operatorName;
            if (existing.EmpresaId == null && empresaId.HasValue) existing.EmpresaId = empresaId;
            if (existing.LojaId == null && lojaId.HasValue) existing.LojaId = lojaId;

            if (erp != null)
            {
                // Campo vazio no app nao apaga o dado do ERP: o app nem sempre o recebeu.
                if (!string.IsNullOrWhiteSpace(dto.Name)) erp.Nome = dto.Name;
                if (!string.IsNullOrWhiteSpace(dto.Phone)) erp.Telefone = dto.Phone;
                if (!string.IsNullOrWhiteSpace(dto.Apt)) erp.Apt = dto.Apt;
                if (!string.IsNullOrWhiteSpace(dto.Address)) erp.Endereco = dto.Address;
                if (DocumentoClienteMobile.Normalizar(dto.Document) is { } documento) erp.Documento = documento;
            }
        }
    }

    // Campos que o CLI-2 grava no Cliente do ERP; so a edicao deles pelo console conta como conflito.
    private static readonly string[] CamposDoClienteVindosDoApp = ["Nome", "Telefone", "Apt", "Endereco", "Documento"];

    /// <summary>
    /// #2440: um aparelho que ficou offline reenviava um <c>client.upsert</c> velho e apagava a edicao
    /// mais nova do console. Como no produto, a mutacao mais antiga que a ultima edicao do console
    /// (fora a do proprio app) vira conflito; o aparelho recebe a versao do ERP para decidir.
    /// <c>Cliente.AlteradoEm</c> nao serve: muda a cada pedido e acesso da loja virtual.
    /// </summary>
    private async Task RecusarSeOConsoleEditouDepoisAsync(MutationDto m, Cliente erp, Client espelho)
    {
        if (m.Ts <= 0) return;
        var ultimaEdicao = await _db.Set<ClienteAlteracao>().IgnoreQueryFilters().AsNoTracking()
            .Where(a => a.ClienteId == erp.Id && a.EmpresaId == erp.EmpresaId && a.Origem != "mobile"
                && CamposDoClienteVindosDoApp.Contains(a.Campo))
            .MaxAsync(a => (DateTime?)a.AlteradoEm);
        if (ultimaEdicao is null) return;
        var edicaoMs = CarimboMs(DateTime.SpecifyKind(ultimaEdicao.Value, DateTimeKind.Utc));
        if (edicaoMs <= m.Ts + 2000) return;
        var versaoDoErp = SyncDtoConverters.ToDto(espelho) with
        {
            Name = erp.Nome, Phone = erp.Telefone, Apt = erp.Apt, Address = erp.Endereco
        };
        throw new ConflictException(
            $"Servidor já tem versão mais nova do cliente ({DateTimeOffset.FromUnixTimeMilliseconds(edicaoMs):HH:mm:ss}) editada no console",
            SyncDtoConverters.Serialize(versaoDoErp));
    }

    // #2343 (R2-API-11): campos que, ausentes, estouravam NullReferenceException no meio do apply.
    private static readonly string[] CamposObrigatoriosDoPedido = ["id", "clientSnapshot", "items"];

    private static OrderDto DeserializarOrderUpsert(MutationDto m)
    {
        if (m.Payload.ValueKind != System.Text.Json.JsonValueKind.Object)
            throw new ArgumentException("order.upsert: o payload precisa ser um objeto.");
        // #2343: campo nulo conta como ausente; tipo errado vira motivo legivel, nao NullReference/JsonException.
        var ausentes = CamposObrigatoriosDoPedido
            .Where(c => !m.Payload.TryGetProperty(c, out var v) || v.ValueKind is System.Text.Json.JsonValueKind.Null)
            .ToList();
        if (ausentes.Count > 0)
            throw new ArgumentException($"order.upsert sem campos obrigatorios: {string.Join(", ", ausentes)}.");
        ExigirTipo(m.Payload, "id", System.Text.Json.JsonValueKind.String, "texto");
        ExigirTipo(m.Payload, "clientSnapshot", System.Text.Json.JsonValueKind.Object, "objeto");
        ExigirTipo(m.Payload, "items", System.Text.Json.JsonValueKind.Array, "lista");
        return m.Payload.Deserialize<OrderDto>(SyncDtoConverters.JsonOpts)
            ?? throw new ArgumentException("order.upsert: payload invalido.");
    }

    private static void ExigirTipo(System.Text.Json.JsonElement payload, string campo, System.Text.Json.JsonValueKind tipo, string nome)
    {
        if (payload.GetProperty(campo).ValueKind != tipo)
            throw new ArgumentException($"order.upsert: campo {campo} deve ser {nome}.");
    }

    private async Task ApplyOrder(MutationDto m, string deviceId, string? operatorName,
        Guid? empresaId, Guid? lojaId)
    {
        var dto = CaberNasColunas(DeserializarOrderUpsert(m));
        // Auditoria 2026-04-30 (CRITICAL fix tenant): filtra por empresa.
        var existing = await _db.Set<Order>().Include(o => o.Items)
            .FirstOrDefaultAsync(o => o.Id == dto.Id && o.EmpresaId == empresaId);
        if (existing?.ErpPedidoId is { } erpId && await _db.Set<Pedido>().AnyAsync(p => p.Id == erpId && p.Origem == LegacySnapshotImportService.HistoryOrigin))
            await AssertHistoricalOrderUpdateAsync(existing, dto);
        var createdAt = DateTimeOffset.FromUnixTimeMilliseconds(dto.CreatedAt).UtcDateTime;
        var updatedAt = DateTimeOffset.FromUnixTimeMilliseconds(dto.UpdatedAt).UtcDateTime;

        // C3: conflict detection (last-write-loser). Tolerancia 2s pra clock skew.
        // #1520 (ADR-0060): compara com o carimbo do servidor. O UpdatedAt do pedido e a hora do
        // aparelho que editou por ultimo: relogio adiantado ali fazia todo outro aparelho perder
        // (conflito falso), e relogio atrasado deixava edicao velha passar por cima da nova.
        if (existing != null && m.Ts > 0)
        {
            var serverTsMs = CarimboMs(existing.ServerUpdatedAt);
            if (serverTsMs > m.Ts + 2000 && existing.LastDeviceId != null && existing.LastDeviceId != deviceId
                && existing.LastDeviceId != Order.ReenvioDe(deviceId))
            {
                throw new ConflictException(
                    $"Pedido editado em {DateTimeOffset.FromUnixTimeMilliseconds(serverTsMs):HH:mm:ss} " +
                    $"por {existing.LastOperatorName ?? "outro device"} — status atual: {existing.Status}",
                    SyncDtoConverters.Serialize(SyncDtoConverters.ToDto(existing)));
            }
        }

        var historyJson = dto.History.HasValue ? dto.History.Value.GetRawText() : null;
        var confirmedAt = dto.ConfirmedAt.HasValue
            ? DateTimeOffset.FromUnixTimeMilliseconds(dto.ConfirmedAt.Value).UtcDateTime
            : (DateTime?)null;
        var factAt = dto.FactAt.HasValue
            ? DateTimeOffset.FromUnixTimeMilliseconds(dto.FactAt.Value).UtcDateTime
            : (DateTime?)null;
        var scheduledDeliveryAt = dto.ScheduledDeliveryAt.HasValue
            ? DateTimeOffset.FromUnixTimeMilliseconds(dto.ScheduledDeliveryAt.Value).UtcDateTime
            : (DateTime?)null;

        if (existing == null)
        {
            var order = new Order
            {
                Id = dto.Id,
                ClientId = dto.ClientId,
                ClientSnapshotName = dto.ClientSnapshot.Name,
                ClientSnapshotRef = dto.ClientSnapshot.Ref,
                Notes = dto.Notes,
                Total = dto.Total,
                Status = dto.Status,
                CreatedAt = createdAt,
                UpdatedAt = updatedAt,
                LastDeviceId = deviceId,
                LastOperatorName = operatorName,
                HistoryJson = historyJson,
                ConfirmedBy = dto.ConfirmedBy,
                ConfirmedAt = confirmedAt,
                FactAt = factAt,
                ScheduledDeliveryAt = scheduledDeliveryAt,
                Metodo = FormaPagamentoMobile.Normalizar(dto.Metodo),
                Channel = CanalDoPedido.Normalizar(dto.Channel),
                EmpresaId = empresaId,
                LojaId = lojaId
            };
            foreach (var i in dto.Items)
                order.Items.Add(new OrderItem
                {
                    OrderId = dto.Id, ProductId = i.ProductId, Name = i.Name,
                    Emoji = i.Emoji, Unit = i.Unit, Qty = QtyDoEspelho(i.Qty), UnitPrice = i.UnitPrice
                });
            _db.Add(order);
            // #1543: pedido que ja chega "pronto" (ou adiante) baixa aqui; antes so a troca de status baixava.
            if (!_snapshotImport) await ApplyStockRule(null, dto.Status, dto.Items, empresaId, dto.Id, lojaId);
            // Onda 3 — pedido criado direto como "entregue" (retroativo) cria Venda. #1543: a do pedido
            // que nasceu no ERP so nasce depois que a esteira aceita a entrega (OrderLinker).
            if (!_snapshotImport && order.Status == "entregue" && !await NasceuNoErpAsync(dto.Id, null, empresaId))
            {
                await _saleSync.CreateVendaForDeliveredOrderAsync(order, dto.Items);
            }
        }
        else
        {
            var oldStatus = existing.Status;
            // #3930: antes da troca das linhas e da regra de estoque, que já conta com a quantidade nova.
            if (!_snapshotImport)
                await OrderLinker.LevarAjusteAoPedidoAsync(_db, _stockReconciler, _log, existing, dto.Items, empresaId, operatorName,
                    PreferenciasCanceladas);
            if (oldStatus != dto.Status)
            {
                await ApplyStockRule(oldStatus, dto.Status, dto.Items, empresaId, dto.Id,
                    existing.LojaId ?? lojaId, existing.ErpPedidoId);
            }
            existing.Status = dto.Status;
            existing.Notes = dto.Notes;
            existing.Total = dto.Total;
            existing.UpdatedAt = updatedAt;
            existing.LastDeviceId = deviceId;
            existing.LastOperatorName = operatorName;
            if (existing.EmpresaId == null && empresaId.HasValue) existing.EmpresaId = empresaId;
            if (existing.LojaId == null && lojaId.HasValue) existing.LojaId = lojaId;
            if (historyJson is not null) existing.HistoryJson = historyJson;
            if (dto.ConfirmedBy is not null) existing.ConfirmedBy = dto.ConfirmedBy;
            if (confirmedAt.HasValue) existing.ConfirmedAt = confirmedAt;
            if (factAt.HasValue) existing.FactAt = factAt;
            // #3895: o aparelho não reagenda pedido existente (a data só entra na criação), então o reenvio não troca a data
            // nem zera os carimbos: a do servidor é a do console. O reagendar do console é #3892 (AplicarAgendamentoDoConsole).
            // Se o aparelho está com outra data, o autor vira Order.ReenvioDe: o pull exclui o que o próprio aparelho gravou
            // e sem isso ele ficaria com a data velha; o "console" fazia o envio seguinte dele virar conflito (#3901). Datas em milissegundos (o fio é em ms).
            var dataDoServidorMs = existing.ScheduledDeliveryAt is { } d
                ? new DateTimeOffset(DateTime.SpecifyKind(d, DateTimeKind.Utc)).ToUnixTimeMilliseconds()
                : (long?)null;
            if (dataDoServidorMs != dto.ScheduledDeliveryAt) existing.LastDeviceId = Order.ReenvioDe(deviceId);
            // #1493 — reenvio sem forma (aparelho antigo) nao apaga a forma ja gravada.
            var metodo = FormaPagamentoMobile.Normalizar(dto.Metodo);
            if (metodo is not null) existing.Metodo = metodo;
            // #409: o canal vale o da criação. Reenvio não apaga nem troca, senão diverge de pedidos.Canal,
            // que o vínculo com o ERP copia uma vez só.
            existing.Channel ??= CanalDoPedido.Normalizar(dto.Channel);
            _db.RemoveRange(existing.Items.ToList());
            foreach (var i in dto.Items)
                existing.Items.Add(new OrderItem
                {
                    OrderId = dto.Id, ProductId = i.ProductId, Name = i.Name,
                    Emoji = i.Emoji, Unit = i.Unit, Qty = QtyDoEspelho(i.Qty), UnitPrice = i.UnitPrice
                });

            // Onda 3 — vendas mobile -> ERP. #1543: a Venda do pedido que nasceu no ERP so nasce, ou e
            // cancelada, depois que a esteira aceita a troca; quem cuida dela e o OrderLinker.
            var entregou = oldStatus != "entregue" && dto.Status == "entregue";
            var cancelouEntregue = oldStatus == "entregue" && dto.Status == "cancelado";
            if ((entregou || cancelouEntregue) && !await NasceuNoErpAsync(dto.Id, existing.ErpPedidoId, empresaId))
            {
                if (entregou) await _saleSync.CreateVendaForDeliveredOrderAsync(existing, dto.Items);
                else await _saleSync.CancelVendaForOrderAsync(existing);
            }

            // C4 — Transicao para "pronto" alerta garcom em outros devices via SSE.
            if (oldStatus != "pronto" && dto.Status == "pronto")
            {
                try
                {
                    await _eventBroker.NotifyOrderReadyAsync(
                        existing.EmpresaId, existing.LojaId, deviceId,
                        existing.Id, existing.ClientSnapshotName, existing.Total, existing.Items.Count);
                }
                catch { /* fail-safe — nao bloqueia sync */ }
            }
        }
    }

    /// <summary>Status do Order mobile em que o estoque já foi descontado. Quem decide é o domínio (#2373).</summary>
    public static bool StatusDescontaEstoque(string status)
        => StatusPedidoMapper.TryParse(status, out var s) && PedidoStateMachine.DescontaEstoque(s);

    /// <summary>
    /// Leva ao ERP a baixa (ou a devolução) do pedido quando o produto está linkado: espelha em
    /// itens_estoque + movimentacoes_estoque. Falha NÃO interrompe sync.
    /// #1520 (ADR-0060): não mexe em <c>mobile_products.Stock</c>. O aparelho já contou esse
    /// movimento e o manda em "stock.delta" (ou no saldo absoluto, se for aparelho antigo);
    /// descontar aqui de novo deixava o servidor uma venda abaixo do aparelho.
    /// </summary>
    /// <param name="oldStatus">Status que o servidor tinha; null quando o pedido nasce neste envio.</param>
    /// <param name="lojaDoPedido">Loja do pedido (a do aparelho que o criou): é do estoque dela que a venda sai.</param>
    /// <param name="pedidoErpVinculado">Pedido do ERP a que este pedido do aparelho já está ligado, se estiver.</param>
    private async Task ApplyStockRule(string? oldStatus, string newStatus, List<OrderItemDto> items,
        Guid? empresaId, string orderId, Guid? lojaDoPedido, Guid? pedidoErpVinculado = null)
    {
        var baixar = StatusDescontaEstoque(newStatus) && (oldStatus is null || !StatusDescontaEstoque(oldStatus));
        // O cancelamento devolve o que o pedido baixou por este caminho, venha de onde vier; se nada saiu, nada volta.
        var devolver = newStatus == "cancelado" && oldStatus is not null and not "cancelado";
        if (!baixar && !devolver) return;
        // #3941: vínculo perdido (ErpPedidoId nulo com o Pedido do aparelho no ERP) não pode baixar em dobro nem deixar a
        // devolução da esteira para trás.
        if (pedidoErpVinculado is null && oldStatus is not null)
            pedidoErpVinculado = await _db.Set<Pedido>().IgnoreQueryFilters().AsNoTracking()
                .Where(p => p.EmpresaId == empresaId && p.MobileOrderId == orderId && p.Origem == OrigemDoPwa)
                .Select(p => (Guid?)p.Id).FirstOrDefaultAsync();
        var nasceuNoErp = await NasceuNoErpAsync(orderId, pedidoErpVinculado, empresaId);
        if (baixar && nasceuNoErp) return;
        // #1571: no pedido que nasceu aqui e ja virou Pedido do ERP, o console pode ter baixado antes
        // (com outro documento). A baixa desconta o que ele ja baixou; o cancelamento devolve as duas.
        // No pedido que nasceu no ERP, a esteira e a dona: este caminho nao toca nas saidas dela.
        var pedidoDoErp = nasceuNoErp ? null : pedidoErpVinculado;

        if (devolver)
        {
            if (empresaId is { } empresa)
                await _stockReconciler.DevolverVendaAsync(empresa, orderId, $"Cancelamento de pedido mobile {orderId}", pedidoDoErp);
            return;
        }

        var linhas = new List<(Product Produto, int Quantidade)>();
        foreach (var doProduto in items.Where(i => !string.IsNullOrWhiteSpace(i.ProductId)).GroupBy(i => i.ProductId))
        {
            // FindAsync enxerga o produto criado neste mesmo lote, ainda nao salvo.
            var p = await _db.Set<Product>().FindAsync(doProduto.Key);
            if (p != null && p.EmpresaId == empresaId) linhas.Add((p, doProduto.Sum(i => QtyDoEspelho(i.Qty))));
        }
        foreach (var (produto, quantidade) in MobileStockReconciler.PorProdutoDoErp(linhas))
            await _stockReconciler.BaixarVendaAsync(produto, quantidade, orderId, lojaDoPedido,
                $"Pedido mobile {orderId} -> {newStatus}", pedidoDoErp);
    }

    /// <summary>
    /// #1543 — pedido que nasceu no ERP (console, site, atendimento) desce para o aparelho com o id do
    /// ERP, e o aparelho o devolve quando avança o status. O estoque desse pedido é da esteira do ERP,
    /// que baixa pelos itens do pedido (<see cref="Linkers.OrderLinker"/> leva o status até ela).
    /// Baixar aqui também contaria a mesma venda duas vezes. Vale também para o pedido do aparelho que
    /// alguém ligou à mão a um pedido do ERP: quem decide é o pedido do ERP vinculado.
    /// </summary>
    private async Task<bool> NasceuNoErpAsync(string orderId, Guid? pedidoErpVinculado, Guid? empresaId)
    {
        var pedidoId = pedidoErpVinculado ?? (Guid.TryParse(orderId, out var doProprioId) ? doProprioId : (Guid?)null);
        return pedidoId is { } id && await PedidoNasceuNoErpAsync(_db, empresaId, id);
    }

    /// <summary>
    /// O pedido do ERP foi criado fora do aparelho? Uma pergunta só, para o envio (este dispatcher) e o
    /// vínculo (<see cref="Linkers.OrderLinker"/>) darem a mesma resposta sobre quem é dono do estoque.
    /// </summary>
    public static Task<bool> PedidoNasceuNoErpAsync(EasyStockDbContext db, Guid? empresaId, Guid pedidoId) =>
        db.Set<Pedido>().IgnoreQueryFilters().AsNoTracking()
            .AnyAsync(p => p.Id == pedidoId && p.EmpresaId == empresaId && p.Origem != OrigemDoPwa);

    /// <summary>
    /// #2083: a quantidade do item no espelho (<c>mobile_order_items.qty</c>, inteiro). Só o pedido que nasceu no
    /// console traz fração, e dele o espelho não decide nada: estoque é da esteira do ERP e a Venda sai dos itens do
    /// Pedido (<see cref="MobileSaleSyncService.ItensDaVendaAsync"/>). Trunca em vez de recusar, para o eco do
    /// aparelho não travar o sync do pedido. A coluna decimal fica para a #2707.
    /// </summary>
    public static int QtyDoEspelho(decimal qty) => (int)qty;

    /// <summary>Origem gravada no pedido do ERP que o <see cref="Linkers.OrderLinker"/> cria a partir do aparelho.</summary>
    public const string OrigemDoPwa = Pedido.OrigemDoAparelho;

    private async Task ApplyBatch(MutationDto m, string deviceId, string? operatorName,
        Guid? empresaId, Guid? lojaId)
    {
        var dto = CaberNasColunas(m.Payload.Deserialize<BatchDto>(SyncDtoConverters.JsonOpts)!);
        // Auditoria 2026-04-30 (CRITICAL fix tenant): filtra por empresa.
        var existing = await _db.Set<Batch>().Include(b => b.Items)
            .FirstOrDefaultAsync(b => b.Id == dto.Id && b.EmpresaId == empresaId);
        if (existing != null)
        {
            // Itens sao imutaveis; o re-envio so traz as marcas de exclusao/descarte (#1464).
            if (existing.ErpLoteId is { } loteId
                && await _db.Set<Lote>().AnyAsync(l => l.Id == loteId && l.Origem == LegacySnapshotImportService.HistoryOrigin)
                && (existing.Excluido != (dto.Deleted == true) || existing.Descartado != (dto.Discarded == true)))
                throw new InvalidOperationException("LEGACY_HISTORY_READ_ONLY: lote historico importado; o saldo inicial nao permite recalcular descarte ou exclusao automaticamente.");
            var marcasAntes = (existing.DeletedAt, existing.DeletedBy, existing.DiscardedAt, existing.DiscardedBy, existing.DiscardReason);
            AplicarMarcas(existing, dto);
            // #1520: a marca agora desce no pull (carimbo do servidor). Quem marcou passa a ser o
            // autor, para nao receber de volta o lote que acabou de alterar.
            if (marcasAntes != (existing.DeletedAt, existing.DeletedBy, existing.DiscardedAt, existing.DiscardedBy, existing.DiscardReason))
            {
                existing.LastDeviceId = deviceId;
                existing.LastOperatorName = operatorName;
            }
            await _loteEstado.AplicarAsync(existing);
            return;
        }

        // C2 (RDC 727/2022): valida peso obrigatorio para itens Embalados.
        if (empresaId.HasValue && dto.Items != null && dto.Items.Count > 0)
        {
            var produtoIdsErp = dto.Items
                .Where(i => Guid.TryParse(i.ProductId, out _))
                .Select(i => Guid.Parse(i.ProductId))
                .Distinct()
                .ToList();
            var tipoMap = produtoIdsErp.Count > 0
                ? await _produtoRepo.GetTipoEmbalagemMapAsync(empresaId.Value, produtoIdsErp)
                : new Dictionary<Guid, TipoEmbalagem>();
            foreach (var i in dto.Items)
            {
                if (Guid.TryParse(i.ProductId, out var pid)
                    && tipoMap.TryGetValue(pid, out var t)
                    && t == TipoEmbalagem.Embalado
                    && (i.WeightG == null || i.WeightG <= 0))
                {
                    throw new InvalidOperationException(
                        $"Item '{i.Name}' precisa de peso (produto Embalado — RDC 727/2022). " +
                        $"Atualize o PWA e informe o peso por unidade.");
                }
            }
        }

        var createdAt = DateTimeOffset.FromUnixTimeMilliseconds(dto.CreatedAt).UtcDateTime;
        var batch = new Batch
        {
            Id = dto.Id, Code = dto.Code, BatchPhoto = dto.BatchPhoto,
            CreatedAt = createdAt,
            Lote = dto.Lote,
            LastDeviceId = deviceId,
            LastOperatorName = operatorName,
            EmpresaId = empresaId,
            LojaId = lojaId
        };
        AplicarMarcas(batch, dto);
        if (dto.Items is null)
            throw new InvalidOperationException(
                $"Batch {dto.Id} chegou sem coleção Items — payload mal-formado do PWA. " +
                "Cliente deveria enviar Items=[] em vez de null; rejeita p/ nao corromper estoque.");

        foreach (var i in dto.Items)
        {
            batch.Items.Add(new BatchItem
            {
                BatchId = dto.Id, ProductId = i.ProductId, Name = i.Name,
                Emoji = i.Emoji, Unit = i.Unit, Qty = i.Qty, Photo = i.Photo,
                WeightG = i.WeightG,
                ValidityDays = i.ValidityDays,
                ExpiresAt = i.ExpiresAt.HasValue
                    ? DateTimeOffset.FromUnixTimeMilliseconds(i.ExpiresAt.Value).UtcDateTime
                    : (DateTime?)null
            });
            // #1458: a entrada no ERP e do BatchLinker (um ItemEstoque por lote, com validade).
            // Reconciliar aqui tambem somava o mesmo lote duas vezes no estoque.
            // #1520: o espelho mobile_products.Stock tambem nao e somado aqui; o aparelho ja
            // somou o lote e manda esse movimento em "stock.delta" (ADR-0060).
        }
        _db.Add(batch);
    }

    private static void AplicarMarcas(Batch b, BatchDto dto)
    {
        b.DeletedAt = dto.Deleted == true ? MsParaUtc(dto.DeletedAt) ?? b.DeletedAt ?? DateTime.UtcNow : null;
        b.DeletedBy = dto.Deleted == true ? Cortar(dto.DeletedBy, 64) : null;
        b.DiscardedAt = dto.Discarded == true ? MsParaUtc(dto.DiscardedAt) ?? b.DiscardedAt ?? DateTime.UtcNow : null;
        b.DiscardedBy = dto.Discarded == true ? Cortar(dto.DiscardedBy, 64) : null;
        // Motivo + observacao livre do operador: corta para caber na coluna em vez de rejeitar o sync.
        b.DiscardReason = dto.Discarded == true ? Cortar(dto.DiscardReason, 200) : null;
    }

    private static string? Cortar(string? s, int max)
    {
        if (s is null || s.Length <= max) return s;
        // Nao parte emoji (par substituto) no meio: o Npgsql recusa UTF-16 invalido.
        var fim = char.IsHighSurrogate(s[max - 1]) ? max - 1 : max;
        return s[..fim];
    }

    // #3907: o que não cabe em numeric(10,2) só falharia no SaveChanges (22003) e derrubaria o lote inteiro, que o
    // aparelho reenvia para sempre. Pedido e caixa são recusados: sem o valor não há o que gravar. No produto o valor
    // conta como não informado: recusar o cadastro deixaria a produção dele sem produto, fora do estoque do ERP.
    private const decimal TetoDoValor = 99_999_999.99m;

    private static bool CabeNaColuna(decimal? valor) => Math.Abs(valor ?? 0) <= TetoDoValor;

    private static T ComValoresQueCabem<T>(T dto, params decimal?[] valores) => valores.All(CabeNaColuna)
        ? dto
        : throw new ArgumentException("Valor acima do limite de R$ 99.999.999,99. Confira e lance de novo.");

    // #1509: corta os textos livres no tamanho da coluna (mobile_* VARCHAR, ver entidades em
    // Domain/Entities/Mobile). Um texto longo rejeitado pelo banco derrubava o lote inteiro.
    private static ProductDto CaberNasColunas(ProductDto d) => d with
    {
        Name = Cortar(d.Name, 120)!, Emoji = Cortar(d.Emoji, 16), Category = Cortar(d.Category, 16)!,
        Unit = Cortar(d.Unit, 32), Sku = Cortar(d.Sku, 32)
    };

    private static ClientDto CaberNasColunas(ClientDto d) => d with
    {
        Name = Cortar(d.Name, 120)!, Apt = Cortar(d.Apt, 32), Address = Cortar(d.Address, 255),
        Phone = Cortar(Telefone.TryFrom(d.Phone)?.Value ?? d.Phone, 32), Document = Cortar(d.Document, 32)
    };

    private static OrderDto CaberNasColunas(OrderDto d) => ComValoresQueCabem(d, [d.Total, .. d.Items?.Select(i => (decimal?)i.UnitPrice) ?? []]) with
    {
        ClientSnapshot = d.ClientSnapshot is { } cs
            ? cs with { Name = Cortar(cs.Name, 120)!, Ref = Cortar(cs.Ref, 255) }
            : d.ClientSnapshot!,
        // #2373: o domínio lê o status sem ligar para maiúscula e espaço; o resto do envio compara o texto.
        Status = d.Status?.Trim().ToLowerInvariant()!,
        Items = d.Items?.Select(i => i with { Name = Cortar(i.Name, 120)!, Emoji = Cortar(i.Emoji, 16), Unit = Cortar(i.Unit, 32) }).ToList()!,
        ConfirmedBy = Cortar(d.ConfirmedBy, 64)
    };

    private static BatchDto CaberNasColunas(BatchDto d) => d with
    {
        Code = Cortar(d.Code, 32)!, Lote = Cortar(d.Lote, 32),
        Items = d.Items?.Select(i => i with { Name = Cortar(i.Name, 120)!, Emoji = Cortar(i.Emoji, 16), Unit = Cortar(i.Unit, 32) }).ToList()!
    };

    private static CashEntryDto CaberNasColunas(CashEntryDto d) => ComValoresQueCabem(d, d.Amount) with
    {
        Description = Cortar(d.Description, 255)!
    };

    private static long CarimboMs(DateTime carimbo) =>
        new DateTimeOffset(DateTime.SpecifyKind(carimbo, DateTimeKind.Utc)).ToUnixTimeMilliseconds();

    private static DateTime? MsParaUtc(long? ms) =>
        ms.HasValue ? DateTimeOffset.FromUnixTimeMilliseconds(ms.Value).UtcDateTime : null;

    private async Task ApplyCashEntry(MutationDto m, string deviceId, string? operatorName,
        Guid? empresaId, Guid? lojaId)
    {
        var dto = CaberNasColunas(m.Payload.Deserialize<CashEntryDto>(SyncDtoConverters.JsonOpts)!);
        // Auditoria 2026-04-30 (CRITICAL fix tenant): filtra por empresa.
        var existing = await _db.Set<CashEntry>()
            .FirstOrDefaultAsync(c => c.Id == dto.Id && c.EmpresaId == empresaId);
        if (existing != null)
        {
            await EditarLancamentoAsync(existing, dto, deviceId, operatorName);
            return;
        }

        var createdAt = DateTimeOffset.FromUnixTimeMilliseconds(dto.CreatedAt).UtcDateTime;
        _db.Add(new CashEntry
        {
            Id = dto.Id, Type = dto.Type, Amount = dto.Amount,
            Description = dto.Description, CreatedAt = createdAt,
            Metodo = FormaPagamentoMobile.Normalizar(dto.Metodo),
            LastDeviceId = deviceId,
            LastOperatorName = operatorName,
            EmpresaId = empresaId,
            LojaId = lojaId
        });
    }

    /// <summary>
    /// #1520 (ADR-0060) — edição de lançamento feita no PWA: atualiza tipo, valor, descrição e
    /// forma no lançamento e no <see cref="MovimentoCaixa"/> vinculado. Reenvio sem mudança não
    /// faz nada; lançamento excluído não volta por reenvio de outro aparelho.
    /// </summary>
    private async Task EditarLancamentoAsync(CashEntry existing, CashEntryDto dto, string deviceId, string? operatorName)
    {
        if (existing.DeletedAt != null) return;
        // #1493 — reenvio sem forma (aparelho antigo) nao apaga a forma ja gravada.
        var metodo = FormaPagamentoMobile.Normalizar(dto.Metodo) ?? existing.Metodo;
        if (existing.Type == dto.Type && existing.Amount == dto.Amount
            && existing.Description == dto.Description && existing.Metodo == metodo)
            return;

        await RecusarSeCaixaFechadoAsync(existing, "a alteração");
        existing.Type = dto.Type;
        existing.Amount = dto.Amount;
        existing.Description = dto.Description;
        existing.Metodo = metodo;
        existing.LastDeviceId = deviceId;
        existing.LastOperatorName = operatorName;

        // Movimento ja estornado no ERP fica como estava: e a trilha do estorno.
        var movimento = await MovimentoVinculadoAsync(existing);
        if (movimento is { EstornadoEm: null }) CashEntryLinker.Espelhar(existing, movimento);
    }

    /// <summary>
    /// #1520 (ADR-0060) — exclusão de lançamento, sempre explícita ("cashEntry.delete", nascida
    /// da ação do operador). O PWA limpa lançamentos antigos sozinho, então ausência no aparelho
    /// nunca é exclusão. A linha fica marcada e o movimento vinculado é estornado pelo caso de
    /// uso do ERP. Reenvio e lançamento que o servidor não conhece: aceita sem efeito.
    /// </summary>
    private async Task ApplyCashEntryDelete(MutationDto m, string deviceId, string? operatorName, Guid? empresaId)
    {
        var id = m.Payload.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
        if (string.IsNullOrEmpty(id)) throw new ArgumentException("Exclusão de lançamento sem id.");
        // FindAsync enxerga o lançamento criado neste mesmo envio, ainda não salvo: offline, lançar e
        // excluir sobem juntos, e a consulta ao banco aceitava a exclusão sem excluir nada.
        var existing = await _db.Set<CashEntry>().FindAsync(id);
        if (existing == null || existing.EmpresaId != empresaId || existing.DeletedAt != null) return;

        await RecusarSeCaixaFechadoAsync(existing, "a exclusão");
        var movimento = await MovimentoVinculadoAsync(existing);
        if (movimento != null)
            await _estornarMovimentoCaixa.ExecuteAsync(new EstornarMovimentoCaixaCommand(
                movimento.EmpresaId, movimento.Id,
                Motivo: "Lançamento excluído no PWA", UsuarioNome: operatorName, Origem: "mobile"));

        existing.DeletedAt = DateTime.UtcNow;
        existing.DeletedBy = operatorName;
        // Quem excluiu ja tirou o lancamento da tela; o pull leva a exclusao aos outros aparelhos.
        existing.LastDeviceId = deviceId;
    }

    private async Task<MovimentoCaixa?> MovimentoVinculadoAsync(CashEntry entry)
    {
        // Pela referencia tambem: cobre o movimento ja promovido cujo id nao chegou a ser gravado.
        var referencia = CashEntryLinker.ReferenciaDe(entry);
        return await _db.Set<MovimentoCaixa>().IgnoreQueryFilters()
            .FirstOrDefaultAsync(mv => mv.EmpresaId == entry.EmpresaId
                && (mv.Id == entry.ErpMovimentoCaixaId || mv.Referencia == referencia));
    }

    /// <summary>
    /// Mesma regra do estorno no ERP: dia com caixa fechado não aceita mudança. O dia é o do movimento no caixa,
    /// quando há: o lançamento que chegou depois do fechamento entrou no dia do registro (#2030), não no do aparelho.
    /// </summary>
    private async Task RecusarSeCaixaFechadoAsync(CashEntry entry, string oQue)
    {
        if (entry.EmpresaId is not { } empresaId) return;
        var instante = (await MovimentoVinculadoAsync(entry))?.DataMovimento ?? entry.CreatedAt;
        var dia = HorarioBrasil.DataOperacional(instante);
        if (await InstanteNoCaixa.DiaFechadoAsync(_db, empresaId, instante, entry.LojaId))
            throw new UseCaseValidationException(
                $"O caixa de {dia:dd/MM/yyyy} já foi fechado: {oQue} do lançamento '{entry.Description}' não foi aplicada.");
    }

    /// <summary>
    /// #2030: o fechamento do caixa é do console (<c>FecharCaixaUseCase</c>, com o movimento marcador). O do
    /// aparelho criava ou sobrescrevia o <c>FechamentoCaixa</c> com saldo inicial e vendas zerados e sem marcador,
    /// e a abertura do dia seguinte recusava. O PWA não manda esta mutação; a de um cliente antigo é ignorada.
    /// </summary>
    private Task ApplyClosing(Guid? empresaId)
    {
        // Só a empresa (do servidor): id do aparelho e da mutação vêm do corpo do sync (CodeQL cs/log-forging).
        _log.LogWarning("Fechamento de caixa vindo do aparelho ignorado: empresa={EmpresaId}", empresaId);
        return Task.CompletedTask;
    }
}
