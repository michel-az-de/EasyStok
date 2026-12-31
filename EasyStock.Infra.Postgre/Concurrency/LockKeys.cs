namespace EasyStock.Infra.Postgre.Concurrency;

/// <summary>
/// Chaves estaveis para advisory locks do PostgreSQL (pg_try_advisory_lock).
///
/// Cada chave e um long (64 bits) escolhido para ser mnemonico em hex ASCII e nao colidir
/// entre si. Quem adicionar uma chave nova: garantir que nao colide com nenhuma listada
/// abaixo (grep).
/// </summary>
public static class LockKeys
{
    /// <summary>
    /// Cobranca de assinaturas (mensalidade SaaS).
    /// CobrancaAssinaturaJob serializa entre replicas pra nao cobrar 2x.
    /// </summary>
    public const long CobrancaAssinatura = 0x4B69_6C6C_4561_7379L;

    /// <summary>
    /// Geracao de faturas a partir do vencimento.
    /// </summary>
    public const long FaturaVencimento = 0x4661_7475_5665_6E63L;

    /// <summary>
    /// Reconciliacao Pix/boleto x faturas.
    /// </summary>
    public const long FaturaReconciliacao = 0x4661_7475_5265_636FL;

    /// <summary>
    /// SLA monitor (Helpdesk) — varredura de tickets fora de SLA.
    /// </summary>
    public const long SlaMonitor = 0x534C_4148_0000_0001L;

    /// <summary>
    /// Base do dispatcher de notificacoes — soma com shardKey por canal.
    /// Reservado: 0x4E4F_5449_0000_0000 ate 0x4E4F_5449_FFFF_FFFF.
    /// </summary>
    public const long NotificacoesDispatcherBase = 0x4E4F_5449_0000_0000L;

    /// <summary>
    /// Migrations + Seeds no startup da API.
    /// Serializa boot multi-replica pra evitar race em DDL/seed que zere dados (R6).
    /// Quando outra replica detem o lock, esta replica pula migrations/seeds —
    /// confia que a primeira concluiu antes do health check passar.
    /// </summary>
    public const long StartupMigrationsAndSeed = 0x426F_6F74_5365_6564L;

    /// <summary>
    /// Varredura diária de caixas esquecidos abertos (CaixaEsquecidoJob).
    /// Serializa entre réplicas pra não notificar 2x. "CaixEsq" em hex ASCII.
    /// </summary>
    public const long CaixaEsquecidoMonitor = 0x4361_6978_4573_7100L;

    /// <summary>
    /// Avaliador dos lembretes da dona (S43), a cada minuto. Serializa entre réplicas para não
    /// avaliar e avisar em dobro. "Lembret" em hex ASCII.
    /// </summary>
    public const long AvaliadorLembretes = 0x4C65_6D62_7265_7400L;

    /// <summary>
    /// Encerramento noturno das conversas vencidas (janela de 24 h). Uma réplica só encerra. "EncNotur" em hex ASCII.
    /// </summary>
    public const long EncerramentoNoturno = 0x456E_634E_6F74_7572L;

    /// <summary>
    /// Job das campanhas (S30), a cada minuto. Serializa entre réplicas para não disparar onda nem
    /// lembrete em dobro. "Campanh" em hex ASCII.
    /// </summary>
    public const long CampanhaJob = 0x4361_6D70_616E_6800L;

    /// <summary>
    /// Vigia das integrações (F16, #1246), a cada 15 min. Serializa entre réplicas para não testar
    /// nem lembrar em dobro. "Integra" em hex ASCII.
    /// </summary>
    public const long VigiaIntegracoes = 0x496E_7465_6772_6100L;

    /// <summary>
    /// Retenção de <c>entity_alteracoes</c> (EntityAlteracaoRetentionService), 1x/dia. API e Worker registram
    /// o serviço (#1575): uma rodada por vez. "AudRete" em hex ASCII.
    /// </summary>
    public const long RetencaoAuditoria = 0x4175_6452_6574_6500L;

    /// <summary>
    /// Expurgo da marca de entrega da ponte WPPConnect em <c>webhook_recebidos</c>
    /// (MarcaEntregaWppConnectRetentionService, #3138), 1x/dia. API e Worker registram o serviço: uma rodada por vez.
    /// "WppMarc" em hex ASCII.
    /// </summary>
    public const long RetencaoMarcaEntregaWppConnect = 0x5770_704D_6172_6300L;

    /// <summary>
    /// Expurgo de 1 ano do documento e do JSON bruto de <c>pedido_canal</c> (PedidoCanalRetentionService, #3970, D20),
    /// 1x/dia. API e Worker registram o serviço: uma rodada por vez. "PedCanl" em hex ASCII.
    /// </summary>
    public const long RetencaoPedidoCanal = 0x5065_6443_616E_6C00L;

    /// <summary>
    /// Alerta de aparelho sem sinal (MobileAlertService), a cada 30 min. API e Worker registram o serviço
    /// (#1575): uma rodada por vez. "MobAler" em hex ASCII.
    /// </summary>
    public const long MobileAlerta = 0x4D6F_6241_6C65_7200L;

    /// <summary>
    /// Cancelamento de pedido abandonado (CancelarPedidosAbandonadosBackgroundService), a cada 5 min. API e
    /// Worker registram o serviço (#1575): uma rodada por vez, para não cancelar o mesmo pedido em dobro.
    /// "PedAban" em hex ASCII.
    /// </summary>
    public const long PedidosAbandonados = 0x5065_6441_6261_6E00L;

    /// <summary>
    /// Alertas de estoque para o sino (AnalisadorEstoqueBackgroundService), de hora em hora. Serializa entre
    /// réplicas para não gerar o mesmo alerta em dobro (#2016). "AlertEst" em hex ASCII.
    /// </summary>
    public const long AlertasEstoque = 0x416C_6572_7445_7374L;

    /// <summary>
    /// Recálculo da velocidade de saída dos lotes (RecalcularVelocidadesJob), a cada 6 h. Serializa entre réplicas
    /// (#2016). "RecVelo" em hex ASCII.
    /// </summary>
    public const long RecalcularVelocidades = 0x5265_6356_656C_6F00L;

    /// <summary>
    /// Polling de eventos do iFood (IfoodEventosPollingService), a cada 30 s. Serializa entre réplicas do Worker: dois
    /// pollings juntos gastariam o limite de ack e os strikes do app (#3859). "IfoodEvt" em hex ASCII.
    /// </summary>
    public const long IfoodEventos = 0x4966_6F6F_6445_7674L;

    /// <summary>Backfill de vendas do app móvel (#4146): uma chamada por empresa. "BackVend" em hex ASCII, misturado ao Id.</summary>
    public static long BackfillVendasMobile(Guid empresaId) =>
        BitConverter.ToInt64(empresaId.ToByteArray(), 8) ^ 0x4261_636B_5665_6E64L;
}
