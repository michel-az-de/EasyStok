using EasyStock.Domain.Sales;
using EasyStock.Domain.ValueObjects;

namespace EasyStock.Domain.Entities
{
    /// <summary>
    /// Pedido (encomenda em curso) do ERP — Onda P2. Representa a fase
    /// PRÉ-<see cref="Venda"/>: status Aguardando → Preparando → Pronto →
    /// Entregue. Quando entregue + cobrado, pode gerar uma Venda no ERP
    /// (Onda 3 do mobile cuida desse pipeline).
    ///
    /// Estrutura **expansível** semelhante a <see cref="Cliente"/> e
    /// <see cref="Produto"/>: campos primários na raiz + tabelas auxiliares
    /// 1:N (itens, eventos de status, pagamentos).
    ///
    /// <para>
    /// Snapshot do cliente: <see cref="ClienteNome"/>, <see cref="ClienteApt"/>,
    /// <see cref="ClienteTelefone"/> são copiados do <see cref="Cliente"/>
    /// no momento da criação. Se o cliente editar dados depois, o pedido
    /// preserva como era na hora — importante pra histórico/audit.
    /// </para>
    ///
    /// <para>
    /// Status: <see cref="Status"/> (string) é o formato legado preservado
    /// pra compat com DB, PWA, mobile e MAUI. Use <see cref="StatusEnum"/>
    /// pra leitura tipada e <see cref="MudarStatus"/> pra mudanças validadas
    /// pela <see cref="PedidoStateMachine"/>.
    /// </para>
    /// </summary>
    public class Pedido
    {
        public Guid Id { get; set; }
        public Guid EmpresaId { get; set; }
        public Guid? LojaId { get; set; }

        /// <summary>Cliente vinculado (opcional pra pedidos balcao/anônimos).</summary>
        public Guid? ClienteId { get; set; }
        public Cliente? Cliente { get; set; }

        // ── Snapshot do cliente no momento ────────────────────────────
        public string? ClienteNome { get; set; }
        public string? ClienteApt { get; set; }
        public string? ClienteTelefone { get; set; }

        public string? EnderecoEntrega { get; set; }
        public string? BairroEntrega { get; set; }
        public string? CepEntrega { get; set; }
        public double? EntregaLat { get; set; }
        public double? EntregaLng { get; set; }
        public DateTime? EnderecoConfirmadoEm { get; set; }

        /// <summary>
        /// Status legado em string lowercase: "aguardando" | "preparando" |
        /// "pronto" | "entregue" | "cancelado". Mantido público e mutable
        /// pra compat com Sync mobile, EF, testes existentes e SeedData.
        ///
        /// Pra mudanças seguras com validação de transição use
        /// <see cref="MudarStatus"/>. Pra leitura tipada use
        /// <see cref="StatusEnum"/>.
        /// </summary>
        public string Status { get; set; } = StatusPedidoMapper.Aguardando;

        /// <summary>
        /// Leitura tipada do <see cref="Status"/>. Lança
        /// <see cref="ArgumentException"/> se a string atual não for um
        /// status conhecido (sinaliza dado corrompido em DB ou bug de
        /// caller que escreveu valor inválido).
        /// </summary>
        public StatusPedido StatusEnum => StatusPedidoMapper.Parse(Status);

        /// <summary>
        /// Total agregado do pedido (soma dos <see cref="PedidoItem.Subtotal"/>).
        /// Tipado como <see cref="Dinheiro"/> (value object, BRL, 2 decimais,
        /// imutável, não-negativo). Persistido em DB como <c>numeric(14,2)</c>
        /// via EF value converter — schema inalterado.
        ///
        /// <para>
        /// Implicit operator <c>Dinheiro → decimal</c> garante compat com logs
        /// e DTOs que esperam decimal. Atribuição <c>pedido.Total = 100m</c>
        /// não funciona mais — use <c>Dinheiro.FromDecimal(100m)</c> ou
        /// <see cref="RecalcularTotal"/>.
        /// </para>
        /// </summary>
        public Dinheiro Total { get; set; } = Dinheiro.Zero;

        /// <summary>
        /// #3545: desconto do pedido em reais (padrão 0). Fica fixo: não recalcula quando os pratos mudam, só tem teto nas
        /// linhas que não são frete (<see cref="TotalLiquidoDe"/>).
        /// </summary>
        public decimal Desconto { get; private set; }

        /// <summary>
        /// #3545: hash do telefone que usou o desconto de primeiro pedido. Nula = pedido sem esse desconto. O índice único
        /// parcial (empresa, chave) onde o pedido não está cancelado garante uma vez por número.
        /// </summary>
        public string? DescontoPrimeiroPedidoChave { get; private set; }

        public string? Observacoes { get; set; }

        /// <summary>A <see cref="Origem"/> do pedido criado no aparelho (PWA).</summary>
        public const string OrigemDoAparelho = "mobile";

        /// <summary>"web" | "mobile" | "api". Útil pra filtrar origem.</summary>
        public string? Origem { get; set; }

        /// <summary>
        /// #409: por onde a cliente pediu, marcado por quem lançou o pedido. Não é a <see cref="Origem"/>,
        /// que diz qual sistema gravou. NULL = não informado.
        /// </summary>
        public string? Canal { get; set; }

        /// <summary>#3466 (S88, E2-01 da #2944): entrega ou retirada na loja. Pedido anterior à coluna lê <see cref="ModalidadeDoPedido.Entrega"/>.</summary>
        public ModalidadeDoPedido Modalidade { get; set; }

        /// <summary>#2928: anúncio que valia quando o pedido nasceu; não muda depois. Nula sem anúncio.</summary>
        public OrigemAnuncio? OrigemAnuncio { get; private set; }

        /// <summary>
        /// ID do pedido no app mobile (mobile_orders.id) quando o pedido foi
        /// originado lá. Permite linkar reverso e evitar duplicação na sync.
        /// </summary>
        public string? MobileOrderId { get; set; }

        /// <summary>
        /// ID da <see cref="Venda"/> gerada quando o pedido foi
        /// entregue+cobrado. Null = ainda não consolidado.
        /// </summary>
        public Guid? VendaId { get; set; }
        public Venda? Venda { get; set; }

        public DateTime CriadoEm { get; set; }
        public DateTime AlteradoEm { get; set; }
        public DateTime? EntreguEm { get; set; }
        public DateTime? CanceladoEm { get; set; }

        /// <summary>
        /// Quando o background service enviou o link de avaliação WhatsApp (+24h após entrega).
        /// Null = notificação ainda não enviada. Atua como flag anti-duplicata do agendador.
        /// </summary>
        public DateTime? AvaliacaoSolicitadaEm { get; set; }

        /// <summary>
        /// #2813: data original da entrega no aparelho antigo (nunca a de hoje) em que o import quitou o pedido entregue, sem pagamento nem
        /// movimento de caixa. Só o import grava (setter privado, sem DTO, request ou mutação de sync). Null = pedido
        /// comum, que segue a conta normal de recebimento.
        /// </summary>
        public DateTime? QuitadoHistoricoEm { get; private set; }

        /// <summary>
        /// Data/hora agendada para entrega. NULL = pedido pra agora (caso padrão).
        /// Espelha <see cref="Mobile.Order.ScheduledDeliveryAt"/> para sync com app.
        /// MVP: sem alertas/recorrência — só ordenação visual no PWA/KDS/grid web.
        /// </summary>
        public DateTime? AgendadoParaEm { get; set; }

        // ── Resolução Storefront pela Baba (TASK-EZ-APROVAR-001) ───────

        /// <summary>
        /// Timestamp da aprovação pela Baba. Preenchido pelo
        /// <c>AprovarPedidoStorefrontUseCase</c> na transição
        /// <see cref="StatusPedido.AguardandoAprovacaoBaba"/> → <see cref="StatusPedido.AprovadoBaba"/>.
        /// </summary>
        public DateTime? AprovadoEm { get; set; }

        /// <summary>Usuário Baba/staff que clicou "Aprovar" no painel ERP.</summary>
        public Guid? AprovadoPorUsuarioId { get; set; }

        /// <summary>Timestamp da recusa pela Baba. Espelha <see cref="CanceladoEm"/> no caso de recusa.</summary>
        public DateTime? RecusadoEm { get; set; }

        /// <summary>Usuário Baba/staff que clicou "Recusar" no painel ERP.</summary>
        public Guid? RecusadoPorUsuarioId { get; set; }

        /// <summary>
        /// Motivo canônico da recusa: <c>"estoque_insuficiente"</c>, <c>"operacional"</c>, <c>"outro"</c>.
        /// Persistido como <c>varchar(40)</c>. Use <see cref="Sales.MotivoRecusa"/> via mapper na Application.
        /// </summary>
        public string? MotivoRecusa { get; set; }

        /// <summary>
        /// Mensagem livre (max 280 chars) que vai no WhatsApp ao cliente quando a Baba recusa.
        /// Não é audit trail interno (use <see cref="Observacoes"/> para esse fim).
        /// </summary>
        public string? MensagemRecusaCliente { get; set; }

        // ── Aprovação manual só na exceção (S12, #1119) ───────────────

        /// <summary>Tamanho máximo persistido de <see cref="MotivoRequerAprovacao"/>.</summary>
        public const int MotivoRequerAprovacaoMaxLength = 200;

        /// <summary>
        /// Pedido que precisa da aprovação da dona antes de entrar na fila (ex.: aceito fora
        /// de área). Default false: pagamento confirmado vai direto para
        /// <see cref="StatusPedido.Aguardando"/>.
        /// </summary>
        public bool RequerAprovacao { get; private set; }

        /// <summary>Por que o pedido requer aprovação. Preenchido por <see cref="MarcarRequerAprovacao"/>.</summary>
        public string? MotivoRequerAprovacao { get; private set; }

        /// <summary>
        /// Marca o pedido como exceção que exige aprovação manual. Motivo obrigatório,
        /// cortado em <see cref="MotivoRequerAprovacaoMaxLength"/>.
        /// </summary>
        public void MarcarRequerAprovacao(string motivo)
        {
            if (string.IsNullOrWhiteSpace(motivo))
                throw new ArgumentException("Motivo obrigatório para exigir aprovação.", nameof(motivo));

            var limpo = motivo.Trim();
            RequerAprovacao = true;
            MotivoRequerAprovacao = limpo.Length > MotivoRequerAprovacaoMaxLength
                ? limpo[..MotivoRequerAprovacaoMaxLength]
                : limpo;
            AlteradoEm = DateTime.UtcNow;
        }

        // ── Início previsto e atraso (S21) ─────────────────────────────

        /// <summary>
        /// Instante (UTC) em que o preparo precisa começar para cumprir a janela prometida: início da
        /// janela (ou <see cref="AgendadoParaEm"/>) menos o prazo mínimo dos itens. Nulo = sem janela.
        /// </summary>
        public DateTime? InicioPrevistoEm { get; private set; }

        /// <summary>Quando o atraso foi publicado (<c>pedido.atrasado</c>). Nulo = ainda não. Trava de uma vez só.</summary>
        public DateTime? AtrasoNotificadoEm { get; private set; }

        /// <summary>
        /// Grava o início previsto e zera a notificação de atraso: prazo novo, aviso novo. Mesmo valor é
        /// no-op, para um segundo pagamento ou reagendamento para o mesmo horário não repetir o aviso.
        /// </summary>
        public void DefinirInicioPrevisto(DateTime? inicioPrevistoEm)
        {
            if (InicioPrevistoEm == inicioPrevistoEm) return;
            InicioPrevistoEm = inicioPrevistoEm;
            AtrasoNotificadoEm = null;
            AlteradoEm = DateTime.UtcNow;
        }

        /// <summary>#2928: grava a origem do anúncio uma vez só; a primeira que chega vale.</summary>
        public void DefinirOrigemAnuncio(OrigemAnuncio? origem)
        {
            OrigemAnuncio ??= origem?.Copia(); // #3972: cópia, a instância pode ser owned da conversa
        }

        /// <summary>Atrasado = ainda aguardando e o início previsto já passou (US-037, UC-04 E2).</summary>
        public bool EstaAtrasado(DateTime agoraUtc) =>
            StatusEnum == StatusPedido.Aguardando && InicioPrevistoEm is { } inicio && agoraUtc > inicio;

        /// <summary>
        /// Marca o atraso como notificado. Devolve <c>false</c> (sem mudar nada) se o pedido não está
        /// atrasado ou já foi notificado desde o último início previsto.
        /// </summary>
        public bool MarcarAtrasoNotificado(DateTime agoraUtc)
        {
            if (AtrasoNotificadoEm is not null || !EstaAtrasado(agoraUtc)) return false;
            AtrasoNotificadoEm = agoraUtc;
            AlteradoEm = DateTime.UtcNow;
            return true;
        }

        // ── Confirmação da encomenda pelo cliente (#2096) ───────────────

        /// <summary>Quando a equipe registrou que o cliente confirmou a encomenda. Nulo = ainda não.</summary>
        public DateTime? ConfirmadoPeloClienteEm { get; private set; }

        /// <summary>
        /// Marca a encomenda como confirmada pelo cliente. Só pedido com data marcada e em aberto; confirmar de novo é
        /// no-op (devolve <c>false</c>) para guardar o primeiro instante.
        /// </summary>
        public bool ConfirmarPeloCliente(DateTime agoraUtc)
        {
            if (AgendadoParaEm is null)
                throw new RegraDeDominioVioladaException("Só encomenda com data marcada pode ser confirmada pelo cliente.");
            if (EstaFinalizado)
                throw new RegraDeDominioVioladaException("Pedido finalizado não muda a confirmação do cliente.");
            if (ConfirmadoPeloClienteEm is not null) return false;
            ConfirmadoPeloClienteEm = agoraUtc;
            AlteradoEm = DateTime.UtcNow;
            return true;
        }

        /// <summary>Desfaz a confirmação marcada por engano. Sem confirmação é no-op.</summary>
        public bool DesfazerConfirmacaoDoCliente()
        {
            if (ConfirmadoPeloClienteEm is null) return false;
            if (EstaFinalizado)
                throw new RegraDeDominioVioladaException("Pedido finalizado não muda a confirmação do cliente.");
            ConfirmadoPeloClienteEm = null;
            AlteradoEm = DateTime.UtcNow;
            return true;
        }

        // ── Número do dia (S53) ─────────────────────────────────────────

        /// <summary>
        /// Sequência do pedido no dia de produção (<see cref="DataNumero"/>), para falar na cozinha ("042").
        /// Nulo até o pedido entrar na fila ou ser pago. Único por <c>(EmpresaId, DataNumero, NumeroDoDia)</c>.
        /// </summary>
        public int? NumeroDoDia { get; private set; }

        /// <summary>Dia de produção (data civil de Brasília) a que <see cref="NumeroDoDia"/> pertence.</summary>
        public DateOnly? DataNumero { get; private set; }

        /// <summary>Já numerado para o <paramref name="dia"/>: um novo número só faz sentido se o dia mudou.</summary>
        public bool TemNumeroDoDia(DateOnly dia) => NumeroDoDia is not null && DataNumero == dia;

        /// <summary>
        /// Grava o número do dia tirado do contador da empresa. Mesmo dia e mesmo número é no-op; dia novo
        /// (reagendamento) troca os dois.
        /// </summary>
        public void DefinirNumeroDoDia(DateOnly dia, int numero)
        {
            if (numero <= 0)
                throw new RegraDeDominioVioladaException($"Número do dia deve ser positivo (recebido: {numero}).");
            if (NumeroDoDia == numero && DataNumero == dia) return;
            NumeroDoDia = numero;
            DataNumero = dia;
            AlteradoEm = DateTime.UtcNow;
        }

        public Empresa? Empresa { get; set; }
        public Loja? Loja { get; set; }

        // ── Coleções 1:N ─────────────────────────────────────────────
        public ICollection<PedidoItem> Itens { get; set; } = new List<PedidoItem>();
        public ICollection<PedidoEvento> Eventos { get; set; } = new List<PedidoEvento>();
        public ICollection<PedidoPagamento> Pagamentos { get; set; } = new List<PedidoPagamento>();

        public static Pedido Criar(
            Guid empresaId, Cliente? cliente = null, Guid? lojaId = null, string? origem = "web",
            StatusPedido statusInicial = StatusPedido.Aguardando)
        {
            if (!PedidoStateMachine.Entradas.Contains(statusInicial))
                throw new RegraDeDominioVioladaException($"Pedido não pode nascer em {statusInicial}.");
            if (statusInicial == StatusPedido.AguardandoAceiteCanal
                && (origem is null || !PedidoStateMachine.OrigensDeCanal.Contains(origem)))
                throw new RegraDeDominioVioladaException($"Só pedido de canal nasce em {statusInicial}.");

            var agora = DateTime.UtcNow;
            return new Pedido
            {
                Id = Guid.NewGuid(),
                EmpresaId = empresaId,
                LojaId = lojaId,
                ClienteId = cliente?.Id,
                ClienteNome = cliente?.Nome,
                ClienteApt = cliente?.Apt,
                ClienteTelefone = cliente?.Telefone,
                Status = StatusPedidoMapper.Format(statusInicial),
                Total = Dinheiro.Zero,
                Origem = origem,
                CriadoEm = agora,
                AlteradoEm = agora
            };
        }

        public void RecalcularTotal()
        {
            Total = TotalLiquidoDe(Itens.Where(i => !i.EhLinhaDeFrete).Sum(i => i.Subtotal), Frete, Desconto);
            AlteradoEm = DateTime.UtcNow;
        }

        /// <summary>
        /// #3545: valor do desconto de primeiro pedido: <paramref name="subtotalDosPratos"/> (sem frete) x
        /// <paramref name="percentual"/> / 100, em centavos, meio centavo para cima.
        /// </summary>
        public static decimal DescontoDe(decimal subtotalDosPratos, decimal percentual)
        {
            if (percentual <= 0m || percentual > 100m)
                throw new RegraDeDominioVioladaException($"Percentual do desconto deve estar entre 0 (exclusivo) e 100 (recebido: {percentual}).");
            if (subtotalDosPratos < 0m)
                throw new RegraDeDominioVioladaException($"Subtotal dos pratos não pode ser negativo (recebido: {subtotalDosPratos}).");
            return Math.Round(subtotalDosPratos * percentual / 100m, 2, MidpointRounding.AwayFromZero);
        }

        /// <summary>
        /// #3545: aplica o desconto de primeiro pedido. O subtotal vem por parâmetro porque no checkout os itens não estão em
        /// <see cref="Itens"/>. Só grava <see cref="Desconto"/> e <see cref="DescontoPrimeiroPedidoChave"/>; o total é do chamador.
        /// </summary>
        public void AplicarDescontoPrimeiroPedido(decimal subtotalDosPratos, decimal percentual, string chave)
        {
            if (string.IsNullOrWhiteSpace(chave))
                throw new RegraDeDominioVioladaException("A chave do desconto de primeiro pedido é obrigatória.");
            if (DescontoPrimeiroPedidoChave is not null)
                throw new RegraDeDominioVioladaException("O pedido já tem o desconto de primeiro pedido.");

            Desconto = DescontoDe(subtotalDosPratos, percentual);
            DescontoPrimeiroPedidoChave = chave;
            AlteradoEm = DateTime.UtcNow;
        }

        /// <summary>
        /// F1.4 (#3860): desconto que o canal deu no pedido. Nunca passa do subtotal dos pratos e não soma ao de primeiro pedido.
        /// Só grava <see cref="Desconto"/>; o total é do chamador. Devolve quanto do <paramref name="valor"/> foi cortado por passar
        /// do subtotal (0 se coube), para o chamador rejeitar ou alertar em vez de perder a diferença em silêncio (C1-8).
        /// </summary>
        public decimal AplicarDescontoDoCanal(decimal subtotalDosPratos, decimal valor)
        {
            if (valor < 0m)
                throw new RegraDeDominioVioladaException($"O desconto do canal não pode ser negativo (recebido: {valor}).");
            if (Desconto > 0m || DescontoPrimeiroPedidoChave is not null)
                throw new RegraDeDominioVioladaException("O pedido já tem desconto.");

            Desconto = Math.Min(valor, Math.Max(0m, subtotalDosPratos));
            AlteradoEm = DateTime.UtcNow;
            return valor - Desconto;
        }

        /// <summary>
        /// #3545: a fórmula do total líquido: tudo o que não é frete mais o frete, menos o desconto, que nunca passa do que
        /// não é frete (o total não cai abaixo do frete). Com desconto 0 é a soma bruta de <see cref="TotalDe"/>.
        /// </summary>
        public static Dinheiro TotalLiquidoDe(decimal subtotalSemFrete, decimal frete, decimal desconto) =>
            Dinheiro.FromDecimal(Liquido(subtotalSemFrete, frete, desconto));

        private static decimal Liquido(decimal subtotalSemFrete, decimal frete, decimal desconto) =>
            subtotalSemFrete + frete - Math.Min(desconto, Math.Max(0m, subtotalSemFrete));

        /// <summary>
        /// #2018: a ÚNICA fórmula do total do pedido: a soma dos subtotais de TODAS as linhas, frete incluído. O checkout, a
        /// simulação, a comanda do cliente e o aceite da alteração chamam isto em vez de somar de novo.
        /// Subtotais teoricamente nunca são negativos (Quantidade*PrecoUnitario de itens válidos). Se vier soma &lt; 0 por bug em
        /// PedidoItem, <see cref="Dinheiro.FromDecimal"/> lança ArgumentOutOfRangeException: sinaliza dado corrompido em vez de
        /// propagar silenciosamente.
        /// </summary>
        public static Dinheiro TotalDe(IEnumerable<decimal> subtotaisDasLinhas)
        {
            ArgumentNullException.ThrowIfNull(subtotaisDasLinhas);
            return Dinheiro.FromDecimal(subtotaisDasLinhas.Sum());
        }

        /// <summary>#2018: o frete do pedido: a soma das linhas de frete (<see cref="PedidoItem.EhLinhaDeFrete"/>).</summary>
        public decimal Frete => Itens.Where(i => i.EhLinhaDeFrete).Sum(i => i.Subtotal);

        /// <summary>
        /// #2018 (comanda-12): o que o pedido tem além dos pratos do cardápio: o frete e a linha que a casa lançou à mão (PWA,
        /// ERP). A alteração da comanda troca só os pratos; o resto continua no pedido.
        /// </summary>
        public decimal ValorForaDoCardapio => Itens.Where(i => i.CardapioItemId is null).Sum(i => i.Subtotal);

        /// <summary>#2018: o total do pedido se os pratos do cardápio passassem a valer <paramref name="valorDosPratos"/>.</summary>
        public decimal TotalComPratos(decimal valorDosPratos) =>
            Liquido(valorDosPratos + ValorForaDoCardapio - Frete, Frete, Desconto);

        public bool EstaFinalizado => PedidoStateMachine.EstaFinalizado(StatusEnum);

        /// <summary>
        /// Aplica transição de status validada pela
        /// <see cref="PedidoStateMachine"/>. Idempotente: se já estiver no
        /// status alvo, é no-op silenciosa.
        ///
        /// <para>
        /// Side effects automáticos: <see cref="EntreguEm"/> setado em
        /// transição para Entregue, <see cref="CanceladoEm"/> em transição
        /// para Cancelado. <see cref="AlteradoEm"/> sempre atualiza.
        /// </para>
        ///
        /// <exception cref="TransicaoInvalidaException">
        /// Se a transição do status atual pra <paramref name="novo"/> não
        /// for permitida pela máquina de estados.
        /// </exception>
        /// </summary>
        public void MudarStatus(StatusPedido novo)
        {
            var atual = StatusEnum;
            if (atual == novo) return; // idempotência

            PedidoStateMachine.EnsureTransicaoValida(atual, novo);

            var agora = DateTime.UtcNow;
            Status = StatusPedidoMapper.Format(novo);
            AlteradoEm = agora;

            if (novo == StatusPedido.Entregue) EntreguEm = agora;
            else if (novo == StatusPedido.Cancelado) CanceladoEm = agora;
        }

        /// <summary>Retorno físico confirmado, sem cancelar venda, estornar pagamento ou devolver estoque.</summary>
        public void RegistrarRetornoEntrega()
        {
            if (StatusEnum != StatusPedido.SaiuParaEntrega)
                throw new RegraDeDominioVioladaException("Só pedido em entrega pode retornar à fila de entregas.");
            Status = StatusPedidoMapper.Pronto;
            AlteradoEm = DateTime.UtcNow;
        }

        public void RetomarPreparoPorAlteracao()
        {
            if (StatusEnum != StatusPedido.Pronto) throw new RegraDeDominioVioladaException("Só pedido pronto pode retomar o preparo por alteração.");
            Status = StatusPedidoMapper.Preparando;
            AlteradoEm = DateTime.UtcNow;
        }

        public void Cancelar() => MudarStatus(StatusPedido.Cancelado);

        /// <summary>
        /// Desfaz o "marcar como pago" por engano (S11): o pedido sem preparo iniciado volta a esperar o
        /// pagamento online. Compensação fora da matriz de transições (<see cref="PedidoStateMachine.PodeDesfazerPagamento"/>).
        /// </summary>
        public void VoltarParaAguardandoPagamento()
        {
            var atual = StatusEnum;
            if (atual == StatusPedido.AguardandoPagamento) return;
            if (!PedidoStateMachine.PodeDesfazerPagamento(atual))
                throw new TransicaoInvalidaException(atual, StatusPedido.AguardandoPagamento);

            Status = StatusPedidoMapper.AguardandoPagamento;
            AlteradoEm = DateTime.UtcNow;
        }

        public decimal TotalPago
        {
            get
            {
                decimal s = 0m;
                foreach (var p in Pagamentos) s += p.Valor;
                return s;
            }
        }

        /// <summary>
        /// F1.6 (#3862): o que o iFood recebeu do cliente, BRUTO (sem descontar devolução). Quem devolve é o iFood, nunca a loja.
        /// Contrato: a devolução do iFood gravada como estorno entra em <see cref="TotalDevolvivelPelaLoja"/>.
        /// </summary>
        public decimal RecebidoPeloIfood => Pagamentos.Where(p => EasyStock.Domain.Financeiro.MetodosPagamentoCaixa.EhIfood(p.Metodo)).Sum(p => p.Valor);

        /// <summary>
        /// F1.6 (#3862): do disponível (já líquido do que foi devolvido), a parte da loja: desconta o iFood LÍQUIDO,
        /// o <see cref="RecebidoPeloIfood"/> menos <paramref name="devolvidoDoIfood"/> (devolução do iFood gravada como estorno
        /// do pagamento ifood, que o disponível já abateu). C2-1: sem isso a conta descontaria duas vezes.
        /// </summary>
        public decimal TotalDevolvivelPelaLoja(decimal disponivel, decimal devolvidoDoIfood) =>
            Math.Max(0m, disponivel - Math.Max(0m, RecebidoPeloIfood - devolvidoDoIfood));

        /// <summary>#2813: o import do histórico quitou o pedido. Não há pagamento: a marca é a quitação.</summary>
        public bool QuitadoHistorico => QuitadoHistoricoEm is not null;

        /// <summary>
        /// #2813: o que falta receber pelos pagamentos do pedido (total menos o pago, nunca negativo). Zero para o quitado
        /// do histórico: a marca é a quitação. Para quem não consulta o saldo financeiro (estornos e cupons).
        /// </summary>
        public decimal AReceberPelosPagamentos => QuitadoHistorico ? 0m : Math.Max(0m, Total.Valor - TotalPago);

        /// <summary>
        /// #2813: o import do histórico quita o pedido entregue pela marca, sem criar pagamento. Só o
        /// <c>LegacySnapshotImportService</c> chama (teste de arquitetura). Recusa pedido que não esteja entregue ou que
        /// já tenha pagamento: a marca não esconde dinheiro recebido.
        /// </summary>
        public void MarcarQuitadoHistorico(DateTime em)
        {
            if (StatusEnum != StatusPedido.Entregue)
                throw new InvalidOperationException("Só o pedido entregue pode ser quitado pelo histórico.");
            if (Pagamentos.Count > 0)
                throw new InvalidOperationException("Pedido com pagamento não é quitado pelo histórico.");
            QuitadoHistoricoEm = em;
        }
    }

    /// <summary>Item do pedido. Snapshot de nome/preço pra preservar histórico.</summary>
    public class PedidoItem
    {
        /// <summary>Início do nome da linha de frete que o checkout grava: <c>Entrega — {zona}</c>.</summary>
        public const string PrefixoDoFrete = "Entrega — ";

        /// <summary>
        /// #2018: a ÚNICA definição de "linha de frete": sem item de cardápio, produto nem linha de preparo, e com o nome do
        /// checkout (<see cref="PrefixoDoFrete"/>). Aceita os campos soltos para quem lê só uma projeção (sem a entidade).
        /// Linha sem produto e sem cardápio que não é frete (item avulso da casa) NÃO é frete.
        /// </summary>
        public static bool EhFrete(Guid? cardapioItemId, Guid? produtoId, string? linhaSnapshot, string? nome) =>
            cardapioItemId is null && produtoId is null && linhaSnapshot is null
            && nome is not null && nome.StartsWith(PrefixoDoFrete, StringComparison.Ordinal);

        /// <summary>
        /// Linha de frete do checkout ("Entrega — Zona"). Não é prato; cozinha e PWA não a tratam como item (#1474).
        /// Ver <see cref="EhFrete"/>.
        /// </summary>
        public bool EhLinhaDeFrete => EhFrete(CardapioItemId, ProdutoId, LinhaSnapshot, Nome);

        /// <summary>
        /// #2018: linha de produção: prato do cardápio (com linha de preparo congelada) ou produto do ERP. É o que o canhoto e
        /// a comanda impressa agrupam; frete e linha avulsa ficam de fora.
        /// </summary>
        public bool EhProduto => EhDeCanal || !string.IsNullOrWhiteSpace(LinhaSnapshot) || CardapioItemId is not null || ProdutoId is not null;

        /// <summary>
        /// F1.4 (#3860): item que veio de um canal externo (iFood) e pode não ter produto mapeado. Conta como produto: sai na comanda,
        /// no canhoto e na contagem de volumes. Default false: o pedido existente não muda.
        /// </summary>
        public bool EhDeCanal { get; set; }

        public Guid Id { get; set; }
        public Guid PedidoId { get; set; }

        /// <summary>Pode ser null pra item ad-hoc (não está no catálogo).</summary>
        public Guid? ProdutoId { get; set; }

        /// <summary>Snapshot do nome no momento (preserva mesmo se Produto for renomeado).</summary>
        public string Nome { get; set; } = null!;
        public string? Emoji { get; set; }
        public string? Unidade { get; set; }

        public decimal Quantidade { get; set; }
        public decimal PrecoUnitario { get; set; }
        public decimal Subtotal { get; set; }

        public string? Observacao { get; set; }
        public DateTime CriadoEm { get; set; }

        // ── Rastreabilidade storefront (ADR-0035) — snapshot, SEM FK ──────────
        // As refs do storefront são trace puro (sem FK): a opção é editável/deletável
        // pelo admin; FK quebraria pedidos históricos (23503). Tudo congelado no pedido.
        /// <summary>CardapioItem guarda-chuva escolhido (trace, sem FK).</summary>
        public Guid? CardapioItemId { get; set; }
        /// <summary>Opção (CardapioItemVariacao) escolhida (trace, sem FK).</summary>
        public Guid? CardapioItemVariacaoId { get; set; }
        /// <summary>Variação do ERP quando a opção era vinculada. Copiada p/ ItemVenda na consolidação Pedido→Venda.</summary>
        public Guid? ProdutoVariacaoId { get; set; }
        /// <summary>Rótulo da opção congelado no momento do pedido (ex.: "800g").</summary>
        public string? VariacaoRotuloSnapshot { get; set; }
        /// <summary>SKU da opção congelado no momento do pedido.</summary>
        public string? SkuSnapshot { get; set; }
        /// <summary>Linha do item do cardápio congelada no pedido (S15): "paraServir" | "prepararEmCasa". Null = sem cardápio (frete, ad-hoc).</summary>
        public string? LinhaSnapshot { get; set; }
        /// <summary>Conservação do item do cardápio congelada no pedido (S53): "ambiente" | "refrigerado" | "congelado". Null = sem cardápio.</summary>
        public string? ConservacaoSnapshot { get; set; }

        public Pedido? Pedido { get; set; }
        public Produto? Produto { get; set; }

        public void RecalcularSubtotal()
        {
            // #1506: centavos como a coluna numeric(14,2) grava. Sem arredondar, 0,35 kg x 47,90
            // (16,765) somava 33,53 no Total em memoria e 33,54 depois de recarregar do banco.
            Subtotal = Math.Round(Quantidade * PrecoUnitario, 2, MidpointRounding.AwayFromZero);
        }
    }

    /// <summary>
    /// Evento no ciclo de vida do pedido: criação, mudança de status,
    /// cancelamento, etc. Trail completo pra audit.
    /// </summary>
    public class PedidoEvento
    {
        /// <summary>Criação lançada pela equipe ou pelo sistema. O pedido que o cliente faz não grava este evento (#4072).</summary>
        public const string TipoCriado = "criado";

        public Guid Id { get; set; }
        public Guid PedidoId { get; set; }

        /// <summary>"criado" | "status_changed" | "item_added" | "item_removed" | "pagamento" | "cancelado".</summary>
        public string Tipo { get; set; } = null!;

        /// <summary>Status anterior (em mudanças de status).</summary>
        public string? StatusAntigo { get; set; }
        public string? StatusNovo { get; set; }

        public string? Detalhes { get; set; }
        public Guid? UsuarioId { get; set; }
        public string? UsuarioNome { get; set; }
        public string? Origem { get; set; }
        public DateTime OcorridoEm { get; set; }

        public Pedido? Pedido { get; set; }
    }

    /// <summary>
    /// Pagamento (parcial ou total) do pedido. Casa da Baba às vezes recebe
    /// metade na entrega + metade no PIX depois — múltiplos pagamentos por pedido.
    /// </summary>
    public class PedidoPagamento
    {
        public Guid Id { get; set; }
        public Guid PedidoId { get; set; }

        /// <summary>"pix" | "dinheiro" | "credito" | "debito" | "transferencia" | "outro".</summary>
        public string Metodo { get; set; } = "outro";
        public decimal Valor { get; set; }

        /// <summary>Identificador externo (txid PIX, NSU cartão, etc).</summary>
        public string? Referencia { get; set; }
        public string? Observacao { get; set; }

        public DateTime PagoEm { get; set; }
        public Guid? RegistradoPorUserId { get; set; }
        public string? RegistradoPorNome { get; set; }

        public Pedido? Pedido { get; set; }
    }
}
