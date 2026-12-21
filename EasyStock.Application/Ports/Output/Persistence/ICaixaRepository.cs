namespace EasyStock.Application.Ports.Output.Persistence
{
    public interface ICaixaRepository
    {
        // ── Movimentos ────────────────────────────────────────────
        Task<MovimentoCaixa?> GetMovimentoAsync(Guid empresaId, Guid id);

        /// <summary>#3592: movimento não estornado com esta referência (ex.: <c>mobile:{id}</c>), para promover uma vez só.</summary>
        Task<MovimentoCaixa?> GetMovimentoAtivoPorReferenciaAsync(Guid empresaId, string referencia, CancellationToken ct = default);

        Task<(IEnumerable<MovimentoCaixa> items, int total)> ListMovimentosAsync(
            Guid empresaId,
            int page,
            int pageSize,
            string? tipo = null,
            DateTime? desde = null,
            DateTime? ate = null,
            bool incluirEstornados = false,
            string? sort = "datamovimento",
            string? order = "desc");

        /// <summary>Movimentos não-estornados de um dia específico (resumo do caixa).</summary>
        Task<IEnumerable<MovimentoCaixa>> GetMovimentosDoDiaAsync(Guid empresaId, DateOnly data, Guid? lojaId = null);

        /// <summary>Movimentos não-estornados num intervalo de instante real [iniUtc, fimUtc).
        /// Base cross-day: agrega a sessão de caixa que pode atravessar a meia-noite BRT.</summary>
        Task<IEnumerable<MovimentoCaixa>> GetMovimentosNoIntervaloAsync(Guid empresaId, DateTime iniUtc, DateTime fimUtc, Guid? lojaId = null);

        /// <summary>A3 (#1769): só os movimentos ESTORNADOS lançados em [iniUtc, fimUtc), para a lista do dia mostrar
        /// "Estornado por X". Nunca entram em total; os totais seguem em <see cref="GetMovimentosNoIntervaloAsync"/>.</summary>
        Task<IReadOnlyList<MovimentoCaixa>> GetMovimentosEstornadosNoIntervaloAsync(Guid empresaId, DateTime iniUtc, DateTime fimUtc, Guid? lojaId = null);

        /// <summary>Última abertura sem fechamento posterior (sessão em aberto, possivelmente de um
        /// dia anterior). Null se o último evento abertura/fechamento foi um fechamento. Espelha a
        /// lógica de "último evento" do dashboard (AnalyticsRepository.ResumoDia) — issue #596.</summary>
        Task<MovimentoCaixa?> GetAberturaPendenteAsync(Guid empresaId, Guid? lojaId = null);

        /// <summary>
        /// Aberturas pendentes (sem fechamento posterior na mesma empresa/loja) de TODOS os
        /// tenants cujo instante é anterior a <paramref name="limiteInferiorUtc"/> (00:00 BRT de
        /// hoje em UTC) e cujo dia operacional BRT é anterior a hoje — i.e. caixas esquecidos
        /// abertos de dias anteriores. Usado pelo CaixaEsquecidoJob.
        /// <para>REQUER que o caller ligue <c>UseRowLevelSecurityBypass()</c> ANTES de abrir a
        /// conexão (cross-tenant; ver CaixaEsquecidoCrossTenantRlsTests). NÃO usar em request HTTP.
        /// Agrupa por (empresa, loja) — difere do null-loja loja-agnóstico de
        /// <see cref="GetAberturaPendenteAsync"/> (ADR-0034).</para>
        /// </summary>
        Task<IReadOnlyList<MovimentoCaixa>> GetAberturasEsquecidasAsync(DateTime limiteInferiorUtc, CancellationToken ct = default);

        /// <summary>
        /// Carimba <c>NotificadoEsquecidoEm</c> da abertura (1 aviso por sessão esquecida). A abertura de
        /// <see cref="GetAberturasEsquecidasAsync"/> vem sem rastreio, então é um <c>ExecuteUpdate</c> direto, sem
        /// filtro do EF (cross-tenant, sob o bypass do job). Não passa pela unidade de trabalho.
        /// </summary>
        Task MarcarNotificadoEsquecidoAsync(Guid movimentoId, DateTime em, CancellationToken ct = default);

        /// <summary>
        /// Destinatário de reserva quando quem abriu o caixa não é conhecido: o usuário ativo mais antigo da empresa
        /// (≈ proprietário). Cross-tenant, sob o bypass do job.
        /// </summary>
        Task<Guid?> ResolverResponsavelPadraoAsync(Guid empresaId, CancellationToken ct = default);

        Task AddMovimentoAsync(MovimentoCaixa movimento);
        Task UpdateMovimentoAsync(MovimentoCaixa movimento);

        /// <summary>
        /// #2763: quem leu o movimento antes da trava do Caixa chama atrás dela para ver o estorno que outra tela gravou
        /// enquanto esperava. Só relê do banco quando o banco já tem o estorno; senão preserva a edição ainda não salva.
        /// </summary>
        Task RecarregarMovimentoAsync(MovimentoCaixa movimento, CancellationToken ct = default);

        /// <summary>
        /// Tenta inserir o movimento; se colidir com <c>ix_movimentos_caixa_abertura_unica</c>
        /// (corrida perdida — outra transação já abriu o caixa do dia/loja), retorna
        /// <see langword="false"/> sem lançar, e a entidade é destrackeada. Qualquer OUTRA
        /// falha de persistência propaga normalmente (issue 951: mesmo padrão de
        /// <c>VagaOcupadaRepository.OcuparDentroDeTxAsync</c> para <c>uq_vaga_ativa_por_pedido</c>
        /// — uma constraint única simples não precisa de advisory lock, o próprio índice
        /// serializa; só checagens de threshold/contagem precisam).
        /// <para>Precisa rodar dentro de uma transação explícita já em andamento: o EF Core
        /// cria um savepoint automático antes deste <c>SaveChanges</c> quando há uma transação
        /// ambiente — se este flush falhar, só ele é revertido; mudanças já persistidas antes
        /// na mesma transação (ex.: o pagamento) permanecem íntegras até o commit final.</para>
        /// </summary>
        Task<bool> TryAddMovimentoAsync(MovimentoCaixa movimento, CancellationToken ct = default);

        /// <summary>
        /// Serializa as saídas interativas do caixa de uma empresa/loja até o fim da transação
        /// (<c>pg_advisory_xact_lock</c>): conferência de saldo é checagem de limite, e o índice não
        /// serializa isso sozinho (#1547). Com loja, toma antes a trava do caixa da empresa, que o fechamento sem
        /// loja usa (#2629). Precisa de transação explícita em andamento.
        /// </summary>
        Task TravarSaidasAsync(Guid empresaId, Guid? lojaId, CancellationToken ct = default);

        // ── Fechamentos ───────────────────────────────────────────
        Task<FechamentoCaixa?> GetFechamentoDoDiaAsync(Guid empresaId, DateOnly data, Guid? lojaId = null);

        /// <summary>#2084 (A2): o fechamento mais recente exatamente desta loja (<paramref name="lojaId"/> nulo = o caixa
        /// da empresa sem loja). Cada loja herda a própria gaveta.</summary>
        Task<FechamentoCaixa?> GetUltimoFechamentoDaLojaAsync(Guid empresaId, Guid? lojaId);

        Task<(IEnumerable<FechamentoCaixa> items, int total)> ListFechamentosAsync(
            Guid empresaId, int page, int pageSize,
            DateOnly? desde = null, DateOnly? ate = null);

        Task AddFechamentoAsync(FechamentoCaixa fechamento);

        // ── Agregadores pra ObterCaixaDia ─────────────────────────
        /// <summary>Soma de Vendas do dia (não-canceladas) para a empresa+loja.</summary>
        Task<decimal> GetTotalVendasDoDiaAsync(Guid empresaId, DateOnly data, Guid? lojaId = null);

        /// <summary>Soma de Vendas (não-canceladas) num intervalo de instante real [iniUtc, fimUtc).</summary>
        Task<decimal> GetTotalVendasNoIntervaloAsync(Guid empresaId, DateTime iniUtc, DateTime fimUtc, Guid? lojaId = null);

        /// <summary>Soma de pagamentos de pedidos não-cancelados naquele dia.</summary>
        Task<decimal> GetTotalPagamentosPedidosDoDiaAsync(Guid empresaId, DateOnly data, Guid? lojaId = null);

        /// <summary>Soma de pagamentos de pedidos não-cancelados num intervalo [iniUtc, fimUtc).</summary>
        Task<decimal> GetTotalPagamentosPedidosNoIntervaloAsync(Guid empresaId, DateTime iniUtc, DateTime fimUtc, Guid? lojaId = null);

        /// <summary>F1.6 (#3862): quanto o cliente pagou no iFood (valor bruto, sem taxa nem baixa do repasse) no intervalo [iniUtc, fimUtc): pagamentos "ifood" da
        /// mesma janela do total, sem pedido cancelado nem pagamento estornado. Informativo, nunca entra no saldo.</summary>
        Task<decimal> GetPagoNoIfoodNoIntervaloAsync(Guid empresaId, DateTime iniUtc, DateTime fimUtc, Guid? lojaId = null);

        // ── Linhas para a lista "Movimentos do dia" (BUG-5) ───────────
        /// <summary>Vendas (não-canceladas) de um intervalo [iniUtc, fimUtc) — para listar como
        /// linhas no caixa. Mesma seleção de <see cref="GetTotalVendasNoIntervaloAsync"/>, então a
        /// soma das linhas == total que entra no saldo. #3919: venda de pedido vem pelo total do pedido. #2708/#2714: com recebimento de outro dia
        /// ou de outra forma (sinal) vem com <c>ValorTotal</c> abatido desse recebimento, e a já paga inteira fora dela não vem.</summary>
        Task<IReadOnlyList<Venda>> GetVendasNoIntervaloAsync(Guid empresaId, DateTime iniUtc, DateTime fimUtc, Guid? lojaId = null);

        /// <summary>Pagamentos de pedidos não-cancelados de um intervalo [iniUtc, fimUtc) — para
        /// listar como linhas no caixa. Mesma seleção de
        /// <see cref="GetTotalPagamentosPedidosNoIntervaloAsync"/>.</summary>
        Task<IReadOnlyList<PedidoPagamento>> GetPagamentosPedidosListaNoIntervaloAsync(Guid empresaId, DateTime iniUtc, DateTime fimUtc, Guid? lojaId = null);

        /// <summary>#1630-4: vendas estornadas no intervalo [iniUtc, fimUtc), pelo instante do estorno,
        /// com a forma da venda. Mesma seleção que <see cref="GetTotalVendasNoIntervaloAsync"/> abate
        /// do total, para as linhas por forma descontarem o estorno igual ao total.</summary>
        Task<IReadOnlyList<VendaEstornadaCaixa>> GetVendasEstornadasNoIntervaloAsync(Guid empresaId, DateTime iniUtc, DateTime fimUtc, Guid? lojaId = null);
    }

    /// <summary>Uma venda estornada no caixa: quanto voltou, quando e em que forma a venda foi paga.</summary>
    public sealed record VendaEstornadaCaixa(Guid VendaId, DateTime EstornadaEm, decimal Valor, string? FormaPagamento, bool Cancelada = false);
}
