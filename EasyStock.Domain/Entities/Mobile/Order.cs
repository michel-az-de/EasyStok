namespace EasyStock.Domain.Entities.Mobile;

/// <summary>
/// Pedido do app. Estados: aguardando → preparando → pronto → entregue.
/// "Cancelado" pode ser atingido a partir de qualquer estado. Ao virar "pronto"
/// ou "entregue", o Stock dos produtos é descontado (regra de reserva).
/// Cancelar de "pronto"/"entregue" devolve ao estoque.
/// </summary>
[Table("mobile_orders")]
public class Order
{
    [Key]
    [MaxLength(64)]
    public string Id { get; set; } = default!;

    /// <summary>Id do cliente. Null para pedidos avulsos.</summary>
    [Column("client_id"), MaxLength(64)]
    public string? ClientId { get; set; }

    /// <summary>Nome do cliente congelado no momento do pedido (histórico).</summary>
    [Required, MaxLength(120), Column("client_snapshot_name")]
    public string ClientSnapshotName { get; set; } = default!;

    /// <summary>Referência do cliente congelada no momento do pedido (ex: "apto 204").</summary>
    [Column("client_snapshot_ref"), MaxLength(255)]
    public string? ClientSnapshotRef { get; set; }

    /// <summary>Observação livre do pedido.</summary>
    public string? Notes { get; set; }

    [Column(TypeName = "numeric(10,2)")]
    public decimal Total { get; set; }

    /// <summary>"aguardando", "preparando", "pronto", "entregue", "cancelado".</summary>
    [Required, MaxLength(16)]
    public string Status { get; set; } = "aguardando";

    /// <summary>
    /// #3798: último status do aparelho que o Pedido do ERP aceitou. O reenvio com esse mesmo status não volta o pedido
    /// que o console mudou depois. NULL = nada levado ainda; o pedido que nasceu no ERP segue a esteira e não usa.
    /// </summary>
    [Column("status_levado_ao_erp"), MaxLength(16)]
    public string? StatusLevadoAoErp { get; set; }

    [Column("created_at")]
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    [Column("updated_at")]
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// #1520 (ADR-0060) — carimbo do relógio do SERVIDOR, gravado em toda inserção e alteração
    /// pelo <c>AuditTimestampsInterceptor</c>. Nunca vem do aparelho. É o filtro e o cursor do
    /// pull e a base da detecção de conflito; <see cref="UpdatedAt"/> traz a hora do aparelho.
    /// </summary>
    [Column("server_updated_at")]
    public DateTime ServerUpdatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>Aparelho que gravou por último; ou <see cref="AlteradoPeloConsole"/>; ou <see cref="ReenvioDe"/>.</summary>
    [Column("last_device_id"), MaxLength(64)]
    public string? LastDeviceId { get; set; }

    [Column("last_operator_name"), MaxLength(64)]
    public string? LastOperatorName { get; set; }

    /// <summary>
    /// JSON com array de eventos de auditoria: [{ at, op, action, change }].
    /// Mantido como string crua no domain — tipo concreto é problema da API.
    /// </summary>
    [Column("history", TypeName = "jsonb")]
    public string? HistoryJson { get; set; }

    /// <summary>Operador que conferiu o pedido na transição para 'entregue'.</summary>
    [Column("confirmed_by"), MaxLength(64)]
    public string? ConfirmedBy { get; set; }

    /// <summary>Momento da conferência (quando o operador clicou "Confere e finalizar").</summary>
    [Column("confirmed_at")]
    public DateTime? ConfirmedAt { get; set; }

    /// <summary>
    /// Momento em que o pedido aconteceu de fato. Pode ser anterior a CreatedAt
    /// (pedido retroativo cadastrado depois). NULL = igual a CreatedAt (caso normal).
    /// </summary>
    [Column("fact_at")]
    public DateTime? FactAt { get; set; }

    /// <summary>
    /// Data/hora agendada para entrega. NULL = pedido pra agora (caso padrão).
    /// Pedidos agendados aparecem ordenados por esta data e ganham badge no PWA/KDS.
    /// </summary>
    [Column("scheduled_delivery_at")]
    public DateTime? ScheduledDeliveryAt { get; set; }

    /// <summary>#3886: troca a data da entrega e zera os carimbos dos lembretes; a mesma data não faz nada. Quem chama é o console (#3892, #3895); o sync do aparelho não reagenda pedido existente.</summary>
    public void Reagendar(DateTime entrega)
    {
        if (ScheduledDeliveryAt == entrega) return;
        ScheduledDeliveryAt = entrega;
        AgendamentoNotificadoDiaEm = null;
        AgendamentoNotificado1hEm = null;
        AgendamentoNotificado10minEm = null;
    }

    /// <summary>#3892: tira o agendamento e zera os carimbos dos lembretes; sem data não faz nada.</summary>
    public void Desagendar()
    {
        if (ScheduledDeliveryAt is null) return;
        ScheduledDeliveryAt = null;
        AgendamentoNotificadoDiaEm = null;
        AgendamentoNotificado1hEm = null;
        AgendamentoNotificado10minEm = null;
    }

    /// <summary>#3892: autor gravado em <see cref="LastDeviceId"/> quando o console muda a data; nenhum aparelho tem esse id.</summary>
    public const string AlteradoPeloConsole = "console";

    /// <summary>
    /// #3901: autor do reenvio que trouxe a data velha. O pull devolve o pedido ao próprio aparelho (não é o id dele) e o
    /// envio seguinte dele não vira conflito (é reconhecido como dele). Cortado no tamanho da coluna.
    /// </summary>
    public static string ReenvioDe(string deviceId)
    {
        var autor = "~" + deviceId;
        return autor.Length <= 64 ? autor : autor[..64];
    }

    /// <summary>
    /// #3892: o console mudou a data do pedido ligado. Mesma data não faz nada; senão reagenda ou desagenda e põe
    /// <see cref="AlteradoPeloConsole"/> em <see cref="LastDeviceId"/>: o pull devolve a data nova também ao aparelho de origem
    /// e o push velho de qualquer aparelho continua caindo no conflito. <see cref="LastOperatorName"/> não muda: continua o do aparelho, que o OrderLinker usa como autor.
    /// </summary>
    public void AplicarAgendamentoDoConsole(DateTime? data)
    {
        if (ScheduledDeliveryAt == data) return;
        if (data is { } entrega) Reagendar(entrega); else Desagendar();
        LastDeviceId = AlteradoPeloConsole;
    }

    /// <summary>
    /// #1493 — forma de pagamento informada no PWA ao entregar
    /// ("pix" | "dinheiro" | "credito" | "debito" | "transferencia" | "outro").
    /// NULL = aparelho antigo que nao pergunta; o pagamento automatico cai em "dinheiro".
    /// </summary>
    [Column("metodo"), MaxLength(20)]
    public string? Metodo { get; set; }

    /// <summary>
    /// #409: por onde o pedido chegou, marcado no PWA ("balcao" | "whatsapp" | "ifood" | "telefone").
    /// NULL = não informado ou aparelho antigo.
    /// </summary>
    [Column("channel"), MaxLength(20)]
    public string? Channel { get; set; }

    /// <summary>
    /// Idempotência das notificações de agendamento (AgendamentoNotificacaoService).
    /// NULL = ainda nao enviada; preenchido = enviada naquele momento. So pedidos com
    /// ScheduledDeliveryAt != null sao candidatos. Zeram quando a entrega muda de data (Reagendar), para a nova data receber os avisos.
    /// </summary>
    [Column("agendamento_notificado_dia_em")]
    public DateTime? AgendamentoNotificadoDiaEm { get; set; }

    [Column("agendamento_notificado_1h_em")]
    public DateTime? AgendamentoNotificado1hEm { get; set; }

    [Column("agendamento_notificado_10min_em")]
    public DateTime? AgendamentoNotificado10minEm { get; set; }

    /// <summary>Multi-tenant (Onda 1). Resolvido via device autenticado.</summary>
    [Column("empresa_id")]
    public Guid? EmpresaId { get; set; }

    [Column("loja_id")]
    public Guid? LojaId { get; set; }

    /// <summary>
    /// Onda 3 — link pra <c>Venda</c> ERP criada quando este pedido foi
    /// entregue. NULL = ainda não entregou OU produtos não estavam linkados
    /// ao ERP (não há como criar Venda). Garante idempotência no re-envio.
    /// </summary>
    [Column("erp_venda_id")]
    public Guid? ErpVendaId { get; set; }

    /// <summary>
    /// Onda P2 — link pra <see cref="EasyStock.Domain.Entities.Pedido"/>
    /// no ERP (camada PRÉ-Venda, em curso). NULL = pedido vive só no app
    /// ainda. Quando linkado, gestor pode editar pelo painel /pedidos.
    /// </summary>
    [Column("erp_pedido_id")]
    public Guid? ErpPedidoId { get; set; }

    public List<OrderItem> Items { get; set; } = new();
}

[Table("mobile_order_items")]
public class OrderItem
{
    [Key]
    public long Id { get; set; }

    [Required, MaxLength(64), Column("order_id")]
    public string OrderId { get; set; } = default!;

    [Required, MaxLength(64), Column("product_id")]
    public string ProductId { get; set; } = default!;

    /// <summary>Snapshot do nome do produto no momento do pedido.</summary>
    [Required, MaxLength(120)]
    public string Name { get; set; } = default!;

    [MaxLength(16)]
    public string? Emoji { get; set; }

    [MaxLength(32)]
    public string? Unit { get; set; }

    public int Qty { get; set; }

    [Column("unit_price", TypeName = "numeric(10,2)")]
    public decimal UnitPrice { get; set; }

    [ForeignKey(nameof(OrderId))]
    public Order? Order { get; set; }
}
