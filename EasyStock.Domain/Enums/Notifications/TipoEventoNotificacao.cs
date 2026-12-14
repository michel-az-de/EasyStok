namespace EasyStock.Domain.Enums.Notifications;

public enum TipoEventoNotificacao
{
    ProdutoVencendo = 1,
    ProdutoVencido = 2,
    TarefaPendente = 3,
    ResetSenha = 4,
    AssinaturaExpirando = 5,
    AssinaturaExpirada = 6,
    BroadcastSuperAdmin = 7,
    ConfirmacaoEmail = 8,
    AlertaEstoqueCritico = 9,
    TicketCriado = 10,
    TicketRespondidoCliente = 11,
    TicketRespondidoAdmin = 12,
    TicketStatusAlterado = 13,
    TicketAtribuido = 14,
    TicketEncaminhadoNivel = 15,
    SlaProximoVencer = 16,
    SlaViolado = 17,
    BugFixCriado = 18,

    // Modulo Financeiro (F5)
    FaturaCriada = 19,
    FaturaVencendo = 20,
    FaturaPaga = 21,
    FaturaVencida = 22,
    PagamentoConfirmado = 23,
    PagamentoFalhou = 24,

    // Modulo Helpdesk — convite CSAT pos fechamento
    ConviteCsat = 25,

    // Pedido agendado (mobile) — lembretes disparados pelo AgendamentoNotificacaoService.
    PedidoAgendadoHoje = 26,
    PedidoAgendadoEm1Hora = 27,
    PedidoAgendadoEm10Minutos = 28,

    // Módulo de Relatórios (PR-C0)
    RelatorioPronto = 29,
    RelatorioFalhou = 30,
    RelatorioExpirado = 31,

    // Contas a Pagar / Contas a Receber (CAP/CAR)
    ContaPagarVencendo = 32,
    ContaPagarVencida = 33,
    ContaReceberVencendo = 34,
    ContaReceberVencida = 35,
    ParcelaRecebida = 36,

    // Caixa esquecido aberto de um dia anterior (CaixaEsquecidoJob — só notifica, não fecha).
    CaixaAbertoEsquecido = 37,

    // Avisos de status do pedido ao cliente pelo WhatsApp (S13). 42-45 seguem reservados pelo plano
    // (docs/plan/atendimento-whatsapp: avaliacao, reembolso, campanhas).
    // #3745: 38 a 42, 83, 84 e 90 não têm mais quem os emita; ficam só para ler as linhas já gravadas.
    PedidoPagoConfirmado = 38,
    PedidoEmPreparo = 39,
    PedidoSaiuParaEntrega = 40,
    PedidoEntregue = 41,

    // Ocorrencia (S27): reembolso confirmado pelo gateway; avisa o cliente.
    ReembolsoEfetuado = 43,
    // Campanhas (S30): a mensagem da onda e o lembrete do encerramento ao cliente, pelo WhatsApp.
    CampanhaMarketing = 44,
    CampanhaLembreteEncerramento = 45,

    // Atendimento por WhatsApp (S07): a conversa foi escalada para a dona.
    ConversaEscalada = 46,

    // Avaliacao de um toque (S26): pedido de avaliacao ao cliente 30 min apos a entrega.
    AvaliacaoSolicitada = 42,

    // Lembretes da dona (S43): lembrete venceu (manual) ou nasceu do avaliador (pagamento sem baixa,
    // cliente sem resposta). Push para quem e o lembrete, ou para a empresa toda.
    LembreteVencido = 47,

    // Catalogo de plataforma (N13): faixa 48 a 63 reservada pela S0. A N4 e a N8 usam a faixa livre a partir de 80.
    ConviteAcesso = 48,
    IncidenteSistema = 49,
    PrazoEstourado = 50,
    ResumoDiario = 51,

    // Contato do usuario trocado (N4): aviso ao endereco antigo ou ao e-mail atual. Faixa livre da S0, a partir de 80.
    ContatoAlterado = 80,

    // Senha trocada (N8): aviso por todos os canais verificados depois de um reset concluido. Faixa livre da S0.
    SenhaAlterada = 81,

    // Loja fechada na mao dentro do horario de funcionamento (#1443): aviso aos donos com quem fechou e a justificativa.
    LojaFechadaNoHorario = 82,
    PedidoReagendado = 83,
    ComandaAtualizada = 84,

    // Avisos do Balcão no aparelho (#1807): Web Push para a equipe com o console fechado. Internos: nada sai para o cliente.
    ContatoNovoNoBalcao = 85,
    PedidoPagoNoBalcao = 86,
    PedidoMudouEtapaNoBalcao = 87,

    // #1889 (decisão do Felipe, 21/10): link vencido na última tentativa deixa o pedido aguardando a equipe; vira aviso no sino.
    CobrancaAguardandoEquipe = 88,

    // #1724-12: o cliente abriu disputa (in_mediation) de um pagamento do Mercado Pago; aviso no sino, pedido intacto.
    PagamentoEmMediacao = 89,

    // #2004: a automática de "pagamento confirmado" não teve resposta do canal e pode não ter chegado ao cliente; o aviso
    // S13 não sai para não duplicar. Aviso no sino para a equipe conferir a conversa.
    PagamentoSemAvisoAoCliente = 90,

    /// <summary>#2096: aviso da operação para dona e gerente (encomenda, estoque, IA do atendimento). Interno.</summary>
    AlertaOperacao = 91,

    // #2211: avisos da equipe sobre o atendimento, pelo WhatsApp da loja, para quem a dona inscreveu. Internos.
    /// <summary>Conversa que pede uma pessoa da equipe: ajuda pedida, cliente bloqueado, desistência ou ocorrência.</summary>
    AvisoEquipeAtencaoAtendimento = 92,

    /// <summary>Pedido pago com o canhoto de produção anexado (modelo de anexo <c>canhoto</c>).</summary>
    AvisoEquipePedidoComCanhoto = 93,

    /// <summary>Pagamento do pedido recusado, expirado, estornado ou estorno automático que falhou.</summary>
    AvisoEquipeProblemaPagamento = 94
}
