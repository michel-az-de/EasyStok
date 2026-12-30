using EasyStock.Domain.Enums.Storefront;
using System.Diagnostics;
using System.Text.RegularExpressions;
using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Application.Services.Pedidos;
using EasyStock.Application.UseCases.Storefront.Frete;
using EasyStock.Domain.Entities.Storefront;
using EasyStock.Domain.Exceptions.Storefront;
using EasyStock.Domain.Sales;
using EasyStock.Domain.ValueObjects;
using DomainPedido = EasyStock.Domain.Entities.Pedido;
using DomainPedidoItem = EasyStock.Domain.Entities.PedidoItem;
using StorefrontEntity = EasyStock.Domain.Entities.Storefront.Storefront;

namespace EasyStock.Application.Services.Storefront;

/// <summary>Item pedido no checkout: cardápio, quantidade e observação do item (RN-20).</summary>
/// <param name="VariacaoId">M1.4b (#1531): a porção pedida. Null em prato com porções = a padrão.</param>
public sealed record ItemPedidoCheckout(Guid CardapioItemId, int Qtd, string? Observacao = null, Guid? VariacaoId = null);

/// <summary>
/// Entrada do núcleo do checkout (S10). A loja vem do <see cref="Slug"/> (site) ou da
/// <see cref="EmpresaId"/> (atendimento); um dos dois é obrigatório. <see cref="Numero"/> do endereço
/// melhora o geocode do frete por raio (opcional, como na cotação).
/// </summary>
public sealed record CheckoutCoreInput(
    Guid? ClienteId,
    IReadOnlyList<ItemPedidoCheckout> Itens,
    Guid JanelaId,
    DateOnly DataEntrega,
    string Cep,
    string Origem,
    string? Slug = null,
    Guid? EmpresaId = null,
    string? Observacoes = null,
    PrazoPreparoCheckout? Prazo = null,
    string? Numero = null,
    DadosEnderecoEntrega? EnderecoEntrega = null, decimal? FreteCombinado = null,
    CampanhaInput? Campanha = null, OrigemAnuncio? OrigemDaConversa = null,
    decimal? SubtotalItensVisto = null,
    int TetoPorItem = CheckoutCoreService.QuantidadeMaximaPorItem,
    string? DescontoPrimeiroPedidoChave = null, decimal? DescontoVisto = null,
    TimeOnly? HorarioRetirada = null,
    decimal? FreteVisto = null)
{
    /// <summary>Retirada na loja (#3449): sem janela de entrega, sem vaga, sem frete e sem endereço; o horário agenda o preparo.</summary>
    public bool Retirada => HorarioRetirada is not null;
}

/// <summary>
/// Parâmetros do prazo mínimo (S16, RN-21): com eles o núcleo recusa a janela cujo início seja antes de
/// agora + <c>CalculadoraPrazoPedido.PrazoMinimo</c> dos itens. Nulo (site) vale 0: só corta a janela que já começou (#1874).
/// </summary>
public sealed record PrazoPreparoCheckout(int TempoPreparoPadraoMinutos, int RespiroMinutos);

/// <summary>Resultado de <see cref="CheckoutCoreService.SimularAsync"/> (#1884): o que o pedido custaria, sem criá-lo.</summary>
/// <param name="Frete">Em reais; nulo quando <paramref name="FreteACombinar"/>.</param>
public sealed record SimulacaoCheckout(decimal Itens, decimal? Frete, bool FreteACombinar, DateTime AgendadoParaEm);

/// <summary>
/// Pedido em <c>AguardandoPagamento</c> com a vaga ocupada. <see cref="Itens"/> são os itens do
/// cardápio na ordem da entrada; o frete vem à parte em <see cref="ItemFrete"/>. <see cref="Total"/> é
/// o somatório sem arredondamento, o mesmo que a cobrança usa. <see cref="Janela"/> é a janela reservada,
/// para o resumo ao cliente mostrar o horário (#1474).
/// </summary>
public sealed record PedidoReservado(
    DomainPedido Pedido,
    StorefrontEntity Storefront,
    IReadOnlyList<DomainPedidoItem> Itens,
    DomainPedidoItem ItemFrete,
    decimal Total,
    JanelaEntrega? Janela = null)
{
    /// <summary>#3478: só vira verdadeiro quando o cancelamento por cobrança que falhou ficou gravado.</summary>
    public bool ReservaDesfeita { get; set; }
}

/// <summary>
/// Núcleo do checkout compartilhado (S10): fases 1 e 2 do ADR-0014, as mesmas para o site
/// (<c>IniciarCheckoutUseCase</c>) e para o atendimento (<c>CriarPedidoAtendimentoUseCase</c>).
///
/// <para>
/// <strong>Fase 1:</strong> cria o <c>Pedido(Rascunho)</c> com itens (snapshot do cardápio e
/// observação por item) e o item de frete. O frete é o do <see cref="CalcularFreteUseCase"/>, a mesma
/// cotação que o cliente viu (raio quando a loja tem config, senão zona; #1291).
/// </para>
///
/// <para>
/// <strong>Fase 2:</strong> <see cref="IVagaOcupadaRepository.OcuparAsync"/> (INSERT atômico com
/// advisory lock). Janela lotada cancela o rascunho e relança <see cref="JanelaSemVagasException"/>
/// com as alternativas; sucesso leva o pedido a <c>AguardandoPagamento</c>.
/// </para>
///
/// <para>
/// A cobrança (fase 3) fica com quem chama. A idempotência do site também: o que ela guarda é a
/// resposta da fase 3 (pedido e link de pagamento). Cobrança que não sai volta por
/// <see cref="DesfazerReservaAsync"/>.
/// </para>
/// </summary>
public sealed class CheckoutCoreService(
    IStorefrontRepository storefrontRepository,
    ICardapioItemRepository cardapioItemRepository,
    IJanelaEntregaRepository janelaEntregaRepository,
    IBloqueioEntregaRepository bloqueioEntregaRepository,
    CalcularFreteUseCase calcularFrete,
    IVagaOcupadaRepository vagaOcupadaRepository,
    IPedidoStorefrontRepository pedidoRepository,
    IExpedienteLojaRepository expedienteLojaRepository,
    ILogger<CheckoutCoreService> logger,
    TimeProvider timeProvider,
    EnderecoEntregaPedido enderecoEntrega)
{
    private static readonly Regex CepDigitosRegex = new(@"^\d{8}$", RegexOptions.Compiled);

    // #1474: as recusas chegam à dona pelo detail do erro; datas no formato dela e sem GUID.
    private static readonly System.Globalization.CultureInfo PtBr = System.Globalization.CultureInfo.GetCultureInfo("pt-BR");

    /// <summary>Motivo da recusa quando a janela começa antes de agora + prazo mínimo (S16).</summary>
    public const string JanelaAbaixoDoPrazo = "janela_abaixo_do_prazo";

    /// <summary>Retirada na loja (#3449): o horário escolhido já passou.</summary>
    public const string RetiradaHorarioPassado = "retirada_horario_passado";

    /// <summary>Retirada na loja (#3449): o horário escolhido começa antes de agora mais o prazo mínimo de preparo.</summary>
    public const string RetiradaAbaixoDoPrazo = "retirada_abaixo_do_prazo";

    /// <summary>Motivo do cancelamento quando a primeira cobrança do pedido não sai (#1301).</summary>
    public const string MotivoMercadoPagoIndisponivel = "mercado_pago_indisponivel";

    /// <summary>Motivo do cancelamento quando o link saiu e a cobrança não pôde ser gravada (#3478).</summary>
    public const string MotivoCobrancaFalhou = "cobranca_falhou";

    /// <summary>Teto das entradas do cliente por prato e porção, somando as linhas (#3478).</summary>
    public const int QuantidadeMaximaPorItem = 99;

    /// <summary>#3499: o pedido lançado pela equipe no console tem só o teto técnico, na linha e na mesma soma.</summary>
    public const int QuantidadeMaximaPorItemDaEquipe = 9_999;

    /// <summary>
    /// Teto de pratos distintos e de linhas por pedido, o mesmo da comanda e das janelas (50). Os pratos são lidos numa
    /// consulta só (#1725-8): sem o teto, uma lista enorme de ids inventados viraria uma consulta enorme.
    /// </summary>
    public const int MaximoPratosDistintos = 50;

    /// <summary>
    /// Valida CEP e carrinho antes de qualquer consulta. Devolve o CEP só com dígitos.
    /// </summary>
    public static string ValidarEntrada(string? cep, IReadOnlyCollection<(Guid CardapioItemId, int Qtd)>? itens,
        int teto = QuantidadeMaximaPorItem, bool exigirCep = true)
    {
        var cepNormalizado = EnderecoBr.NormalizarCep(cep);
        if (exigirCep && !CepDigitosRegex.IsMatch(cepNormalizado))
            throw new CepInvalidoException();

        if (itens is null || itens.Count == 0)
            throw new RegraDeDominioVioladaException("Carrinho vazio — informe ao menos 1 item.");
        if (itens.Count > MaximoPratosDistintos)
            throw new RegraDeDominioVioladaException($"O pedido aceita até {MaximoPratosDistintos} linhas de itens.");

        foreach (var (cardapioItemId, qtd) in itens)
        {
            if (qtd <= 0)
                throw new RegraDeDominioVioladaException(
                    "A quantidade de cada item precisa ser maior que zero.");
            if (qtd > teto)
                throw new RegraDeDominioVioladaException($"A quantidade de cada item vai até {teto}.");
        }

        return cepNormalizado;
    }

    /// <summary>#3545: o desconto gravado no pedido, para a repetição do checkout; o tenant da loja já deve estar definido.
    /// Pedido inexistente ou de outra empresa devolve 0 (o repositório ignora o filtro, então a empresa é checada aqui).</summary>
    public async Task<decimal> DescontoDoPedidoAsync(Guid pedidoId, Guid empresaId, CancellationToken ct)
    {
        var pedido = await pedidoRepository.GetByIdAsync(pedidoId, ct);
        return pedido is not null && pedido.EmpresaId == empresaId ? pedido.Desconto : 0m;
    }

    /// <summary>#2928: a campanha do site, se útil, senão a origem da conversa; o pedido guarda a de quando nasceu.</summary>
    public OrigemAnuncio? OrigemDoPedido(CampanhaInput? campanha, OrigemAnuncio? daConversa) =>
        CampanhaInput.Resolver(campanha, daConversa, OrigemAnuncio.ViaSite, timeProvider.GetUtcNow());

    public async Task<PedidoReservado> CriarPedidoComReservaAsync(
        CheckoutCoreInput input,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(input);

        var sw = Stopwatch.StartNew();

        var cep = ValidarEntrada(input.Cep, input.Itens?.Select(i => (i.CardapioItemId, i.Qtd)).ToList(), input.TetoPorItem,
            exigirCep: !input.Retirada);
        HorizonteAgendamento.Validar(input.DataEntrega, HorarioBrasil.DataOperacional(timeProvider.GetUtcNow().UtcDateTime));

        // ── Resolver storefront ───────────────────────────────────────────
        var storefront = await ResolverStorefrontAsync(input, ct);

        // ── Loja fechada na mão (S40) ─────────────────────────────────────
        // Só a pausa manual recusa: o pedido é agendado (data + janela), então o horário
        // de funcionamento governa o atendimento, não o checkout.
        await GarantirLojaAbertaAsync(storefront.EmpresaId, ct);

        // ── Cobertura e valor do frete: a mesma cotação do site (#1291) ───
        // Fora da área (zona ou raio), o CalcularFrete lança CepSemCoberturaException.
        // Retirada na loja (#3449): sem cobertura nem frete; a linha de frete sai com valor zero e o nome da retirada.
        var frete = input.Retirada
            ? new FreteCalculadoDto(Guid.Empty, 0, 0m.ToString("C", Cultura.PtBr), "Retirada na loja", "Retirada na loja")
            : await CotarFreteAsync(input, storefront, cep, ct);
        var valorFrete = frete.Valor / 100m;
        ExigirFreteVisto(input.FreteVisto, valorFrete);

        // ── Validar janela ────────────────────────────────────────────────
        // Retirada (#3449) não usa janela de entrega: o horário vale no lugar dela (validado com os itens, abaixo).
        var janela = input.Retirada ? null : await ValidarJanelaAsync(storefront, input.JanelaId, input.DataEntrega, ct);

        // ── Validar e carregar itens do cardápio ──────────────────────────
        var cardapioItens = await CarregarItensCardapioAsync(
            storefront.Id, input.Itens!.Select(i => i.CardapioItemId), ct);
        // M1.4b (#1531): porção de outro prato ou esgotada recusa antes de criar o pedido e ocupar a vaga.
        ValidarItens(input.Itens!, cardapioItens, input.TetoPorItem);
        ExigirSubtotalVisto(input.SubtotalItensVisto, input.Itens!, cardapioItens);

        // #3545: o desconto pedido é validado antes de criar o pedido e ocupar a vaga. A loja já está na conexão (RLS).
        var subtotalDosPratos = SubtotalDosItens(input.Itens!, cardapioItens);
        var percentualDesconto = input.DescontoPrimeiroPedidoChave is null ? (decimal?)null
            : await DescontoPrimeiroPedido.ExigirAsync(storefront, HorarioBrasil.DataOperacional(timeProvider.GetUtcNow().UtcDateTime),
                input.DescontoPrimeiroPedidoChave, subtotalDosPratos, input.DescontoVisto, pedidoRepository, ct);

        var inicioDoAtendimento = janela is null
            ? HorarioBrasil.InstanteUtc(input.DataEntrega, input.HorarioRetirada!.Value)
            : HorarioBrasil.InstanteUtc(input.DataEntrega, janela.HoraInicio);
        if (janela is null) ValidarPrazoDaRetirada(inicioDoAtendimento, input.Prazo, cardapioItens);
        else ValidarEncerramentoEPrazo(janela, input.DataEntrega, input.Prazo, cardapioItens);

        logger.LogInformation(
            "Checkout fase-validacao ok storefrontId={StorefrontId} clienteId={ClienteId} elapsed={Ms}ms",
            storefront.Id, input.ClienteId, sw.ElapsedMilliseconds);

        // ═══════════════════════════════════════════════════════════════════
        // FASE 1 — Criar Pedido (Rascunho) em transação separada
        // ═══════════════════════════════════════════════════════════════════

        var swFase1 = Stopwatch.StartNew();

        var pedido = DomainPedido.Criar(
            empresaId: storefront.EmpresaId,
            origem: input.Origem,
            statusInicial: StatusPedido.Rascunho);
        pedido.DefinirOrigemAnuncio(OrigemDoPedido(input.Campanha, input.OrigemDaConversa));

        // Sobrescrever campos com dados do cliente Storefront
        pedido.ClienteId = input.ClienteId;
        pedido.Observacoes = input.Observacoes;
        pedido.AgendadoParaEm = inicioDoAtendimento;
        if (input.Retirada)
        {
            pedido.Modalidade = ModalidadeDoPedido.Retirada;
            pedido.EnderecoEntrega = string.Empty;
        }
        else
        {
            await enderecoEntrega.RegistrarAsync(pedido,
                input.EnderecoEntrega ?? new DadosEnderecoEntrega(null, input.Numero, null, null, null, null, cep), ct);
        }

        // A chave vai no primeiro INSERT: o índice único recusa o segundo pedido do número sem deixar rascunho.
        if (percentualDesconto is { } percentual)
            pedido.AplicarDescontoPrimeiroPedido(subtotalDosPratos, percentual, input.DescontoPrimeiroPedidoChave!);

        await pedidoRepository.AddAsync(pedido, ct);

        var itens = await AdicionarItensAsync(pedido, input.Itens!, cardapioItens, ct);
        var itemFrete = await AdicionarItemFreteAsync(pedido, frete.ZonaLabel, valorFrete, ct);

        // Total agregado (itens + frete) — persistir no Pedido. Os itens são inseridos
        // via AddItemAsync (DbSet) e NÃO em pedido.Itens, então RecalcularTotal() computaria
        // 0 (coleção vazia); por isso atribuímos o Total diretamente. É o mesmo somatório
        // cobrado no MercadoPago (Fase 3), reutilizado aqui.
        // M1.4b (#1531): soma o que foi gravado em cada linha (preço da porção quando há).
        pedido.Total = Pedido.TotalLiquidoDe(itens.Sum(i => i.Subtotal), itemFrete.Subtotal, pedido.Desconto);
        var total = pedido.Total.Valor;
        pedido.AlteradoEm = timeProvider.GetUtcNow().UtcDateTime;
        await pedidoRepository.UpdateAsync(pedido, ct);

        logger.LogInformation(
            "Checkout fase-1 ok pedidoId={PedidoId} storefrontId={StorefrontId} elapsed={Ms}ms",
            pedido.Id, storefront.Id, swFase1.ElapsedMilliseconds);

        // ═══════════════════════════════════════════════════════════════════
        // FASE 2 — Reservar Vaga (INSERT atômico com advisory lock)
        // ═══════════════════════════════════════════════════════════════════

        var swFase2 = Stopwatch.StartNew();

        // Retirada (#3449) não ocupa vaga de entrega.
        if (janela is not null)
        {
            try
            {
                await vagaOcupadaRepository.OcuparAsync(
                    janelaEntregaId: input.JanelaId,
                    dataEntrega: input.DataEntrega,
                    pedidoId: pedido.Id,
                    ct: ct);
            }
            catch (JanelaSemVagasException)
            {
                // Rollback fase 1: cancela pedido (status Rascunho → Cancelado)
                pedido.Cancelar();
                await pedidoRepository.UpdateAsync(pedido, ct);

                // Busca janelas alternativas (best-effort)
                var alternativas = await BuscarJanelasAlternativasAsync(
                    storefront.Id, input.DataEntrega, input.JanelaId, ct);

                logger.LogWarning(
                    "Checkout fase-2 janela-esgotada janelaId={JanelaId} data={Data} pedidoId={PedidoId}",
                    input.JanelaId, input.DataEntrega, pedido.Id);

                throw new JanelaSemVagasException(
                    $"A janela {janela.Label} esgotou para {input.DataEntrega.ToString("dd/MM/yyyy", PtBr)}. " +
                    (alternativas.Count > 0
                        ? $"Ainda tem vaga em: {string.Join(", ", alternativas)}."
                        : "Escolha outro horário."));
            }
        }

        pedido.MudarStatus(StatusPedido.AguardandoPagamento);
        await pedidoRepository.UpdateAsync(pedido, ct);

        logger.LogInformation(
            "Checkout fase-2 ok pedidoId={PedidoId} janelaId={JanelaId} data={Data} elapsed={Ms}ms",
            pedido.Id, input.JanelaId, input.DataEntrega, swFase2.ElapsedMilliseconds);

        return new PedidoReservado(pedido, storefront, itens, itemFrete, total, janela);
    }

    /// <summary>
    /// Desfaz a reserva de <see cref="CriarPedidoComReservaAsync"/> quando a cobrança não sai (#1301): libera a
    /// vaga, cancela o pedido e grava o motivo no histórico. Sem isso o pedido ficava em
    /// <c>AguardandoPagamento</c> sem <c>CobrancaPedido</c>, fora do alcance do <c>CobrancaPedidoJob</c>, e a vaga
    /// da janela presa.
    /// </summary>
    public Task DesfazerReservaAsync(PedidoReservado reservado, string motivo, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(reservado);
        return DesfazerReservaDoPedidoAsync(reservado.Pedido, motivo, ct);
    }

    /// <summary>Mesma compensação para o pedido já relido (a comanda cobra depois do commit, #1961).</summary>
    public async Task DesfazerReservaDoPedidoAsync(DomainPedido pedido, string motivo, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(pedido);
        var statusAntigo = pedido.Status;

        // A liberação só marca a vaga; o SaveChanges do UpdateAsync grava vaga e pedido juntos.
        await vagaOcupadaRepository.LiberarPorPedidoAsync(pedido.EmpresaId, pedido.Id, $"Pedido cancelado: {motivo}", ct);
        pedido.Cancelar();
        await pedidoRepository.UpdateAsync(pedido, ct);
        await pedidoRepository.AddEventoAsync(new PedidoEvento
        {
            Id = Guid.NewGuid(),
            PedidoId = pedido.Id,
            Tipo = "cancelado",
            StatusAntigo = statusAntigo,
            StatusNovo = pedido.Status,
            Detalhes = motivo,
            UsuarioNome = "Sistema",
            Origem = "sistema",
            OcorridoEm = timeProvider.GetUtcNow().UtcDateTime,
        }, ct);

        logger.LogWarning("Checkout reserva desfeita pedidoId={PedidoId} motivo={Motivo}", pedido.Id, motivo);
    }

    /// <summary>
    /// Carrega os itens do cardápio pedidos. Item inexistente, invisível ou esgotado recusa o checkout.
    /// </summary>
    /// <summary>
    /// Pausa manual da loja (S40). Pública para o guest sem janela (ponte #1306), que não passa pelo
    /// <see cref="CriarPedidoComReservaAsync"/> e criava pedido com a loja fechada na mão (#1784).
    /// </summary>
    public async Task GarantirLojaAbertaAsync(Guid empresaId, CancellationToken ct)
    {
        var expediente = await expedienteLojaRepository.GetPublicoAsync(empresaId, ct);
        if (expediente?.ControleManual == Domain.Enums.Storefront.ControleManualLoja.ForcarFechada)
            throw new LojaFechadaException(expediente.MensagemLojaFechada);
    }

    /// <summary>
    /// Frete combinado pela equipe (validado em reais e centavos) ou a cotação do site (#1291). Fora da área,
    /// a cotação lança <see cref="CepSemCoberturaException"/>. Compartilhada pela criação e pela simulação (#1884).
    /// </summary>
    private async Task<FreteCalculadoDto> CotarFreteAsync(
        CheckoutCoreInput input, StorefrontEntity storefront, string cep, CancellationToken ct)
    {
        if (input.FreteCombinado is < 0 or > 100000 || input.FreteCombinado is { } combinado && decimal.Round(combinado, 2) != combinado)
            throw new UseCaseValidationException("Informe um frete válido em reais e centavos.");
        return input.FreteCombinado is { } valorCombinado
            ? new FreteCalculadoDto(Guid.Empty, checked((int)(valorCombinado * 100)), valorCombinado.ToString("C", Cultura.PtBr),
                "Entrega combinada com a Casa", "Frete combinado pela equipe")
            : await calcularFrete.ExecuteAsync(new CalcularFreteInput(storefront.Slug, cep, input.Numero), ct);
    }

    /// <summary>Soma dos itens com o preço de cada linha (o da porção quando há), a conta que grava o pedido.</summary>
    public static decimal SubtotalDosItens(IEnumerable<ItemPedidoCheckout> itens, IReadOnlyDictionary<Guid, CardapioItem> cardapioItens) =>
        itens.Sum(i => SubtotalDaLinha(i.Qtd, PorcaoEPreco(cardapioItens[i.CardapioItemId], i.VariacaoId).Preco));

    /// <summary>#3759: centavos como <c>PedidoItem.RecalcularSubtotal</c>: a linha e o total somam o mesmo valor.</summary>
    private static decimal SubtotalDaLinha(int qtd, decimal precoUnit) =>
        Dinheiro.Arredondar(qtd * precoUnit);

    /// <summary>
    /// #3759: com o frete que o cliente viu, recusa antes de criar o pedido quando a nova cotação passou dele.
    /// Frete igual ou menor segue (o cliente paga o atual); sem o visto (site antigo, atendimento) nada muda.
    /// </summary>
    public static void ExigirFreteVisto(decimal? visto, decimal atual)
    {
        if (visto is { } v && Dinheiro.Arredondar(atual) > Dinheiro.Arredondar(v))
            throw new FreteAlteradoCheckoutException(atual);
    }

    /// <summary>
    /// #3479: com o subtotal que o cliente viu, recusa antes de criar o pedido quando o cardápio já cobra outro.
    /// Sem ele (site antigo, atendimento) nada muda. O frete fica fora da conta.
    /// </summary>
    public static void ExigirSubtotalVisto(
        decimal? visto, IEnumerable<ItemPedidoCheckout> itens, IReadOnlyDictionary<Guid, CardapioItem> cardapioItens)
    {
        if (visto is null) return;
        var atual = SubtotalDosItens(itens, cardapioItens);
        if (Dinheiro.Arredondar(visto.Value) != Dinheiro.Arredondar(atual))
            throw new PrecoAlteradoCheckoutException(atual);
    }

    /// <summary>
    /// Simulação do pedido (#1884): as mesmas validações e a mesma conta de <see cref="CriarPedidoComReservaAsync"/>
    /// (entrada, horizonte, frete, janela, itens, prazo), sem criar pedido, item, vaga nem cobrança. Fora da área o
    /// frete vem "a combinar" em vez de recusar. Não confere a pausa manual da loja: quem cria o pedido confere.
    /// </summary>
    public async Task<SimulacaoCheckout> SimularAsync(CheckoutCoreInput input, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(input);

        var cep = ValidarEntrada(input.Cep, input.Itens?.Select(i => (i.CardapioItemId, i.Qtd)).ToList(), input.TetoPorItem);
        HorizonteAgendamento.Validar(input.DataEntrega, HorarioBrasil.DataOperacional(timeProvider.GetUtcNow().UtcDateTime));
        var storefront = await ResolverStorefrontAsync(input, ct);

        decimal? frete = null;
        var freteACombinar = false;
        try
        {
            frete = (await CotarFreteAsync(input, storefront, cep, ct)).Valor / 100m;
        }
        catch (CepSemCoberturaException)
        {
            freteACombinar = true;
        }

        var janela = await ValidarJanelaAsync(storefront, input.JanelaId, input.DataEntrega, ct);
        var cardapioItens = await CarregarItensCardapioAsync(
            storefront.Id, input.Itens!.Select(i => i.CardapioItemId), ct);
        ValidarItens(input.Itens!, cardapioItens, input.TetoPorItem);
        ValidarEncerramentoEPrazo(janela, input.DataEntrega, input.Prazo, cardapioItens);

        return new SimulacaoCheckout(
            SubtotalDosItens(input.Itens!, cardapioItens), frete, freteACombinar,
            HorarioBrasil.InstanteUtc(input.DataEntrega, janela.HoraInicio));
    }

    /// <summary>
    /// Janela existe, é da loja, atende o dia da semana e não está bloqueada (dia ou janela). Compartilhada pela
    /// criação do pedido e pela simulação (#1884), para as duas recusarem igual. A decisão é de
    /// <see cref="JanelaEntrega.MotivoEstruturalEm"/> (#2018), a mesma da listagem de janelas.
    /// </summary>
    private async Task<JanelaEntrega> ValidarJanelaAsync(
        StorefrontEntity storefront, Guid janelaId, DateOnly dataEntrega, CancellationToken ct)
    {
        var janela = await janelaEntregaRepository.GetByIdAsync(janelaId, ct);
        if (janela is null || janela.StorefrontId != storefront.Id)
            throw new JanelaIndisponivelException(JanelaIndisponivel);

        var bloqueios = await bloqueioEntregaRepository.GetByStorefrontPeriodoAsync(
            storefront.Id, dataEntrega, dataEntrega, ct);

        switch (janela.MotivoEstruturalEm(dataEntrega, bloqueios))
        {
            case DisponibilidadeDaJanela.Inativa:
                throw new JanelaIndisponivelException(JanelaIndisponivel);
            case DisponibilidadeDaJanela.OutroDiaDaSemana:
                throw new JanelaIndisponivelException(
                    $"A janela {janela.Label} não atende o dia {dataEntrega.ToString("dd/MM/yyyy", PtBr)}. Escolha outro horário.");
            case DisponibilidadeDaJanela.DiaBloqueado or DisponibilidadeDaJanela.JanelaBloqueada:
                throw new JanelaIndisponivelException(
                    $"Não há entrega no dia {dataEntrega.ToString("dd/MM/yyyy", PtBr)}. Escolha outra data.");
        }
        return janela;
    }

    private const string JanelaIndisponivel = "A janela de entrega escolhida não está mais disponível. Escolha outro horário.";

    /// <summary>
    /// Janela já encerrada nunca vale (#1506) e, com ou sem prazo mínimo, a janela que já começou também não
    /// (site, #1874). Compartilhada pela criação do pedido e pela simulação (#1884). A decisão é de
    /// <see cref="JanelaEntrega.MotivoDeTempoEm"/> (#2018), a mesma da listagem de janelas.
    /// </summary>
    private void ValidarEncerramentoEPrazo(
        JanelaEntrega janela, DateOnly dataEntrega, PrazoPreparoCheckout? prazoInput,
        IReadOnlyDictionary<Guid, CardapioItem> cardapioItens)
    {
        // ── Prazo mínimo (S16, RN-21) ─────────────────────────────────────
        // Revalida o corte da listagem: a janela pode ter ficado curta entre listar e criar. Sem prazo
        // (site) vale 0, como na listagem (#1874): a janela que já começou não é aceita.
        var prazoMinimo = prazoInput is { } prazo
            ? CalculadoraPrazoPedido.PrazoMinimo(
                cardapioItens.Values.Select(ci => ci.TempoPreparoMinutos),
                prazo.TempoPreparoPadraoMinutos,
                prazo.RespiroMinutos)
            : 0;
        switch (janela.MotivoDeTempoEm(dataEntrega, timeProvider.GetUtcNow().UtcDateTime, prazoMinimo))
        {
            // #1506: janela já encerrada (ou data passada) nunca vale, com ou sem prazo mínimo.
            case DisponibilidadeDaJanela.JaPassou:
                throw new JanelaIndisponivelException(
                    $"A janela {janela.Label} de {dataEntrega.ToString("dd/MM/yyyy", PtBr)} já passou. Escolha outro horário.");
            case DisponibilidadeDaJanela.AbaixoDoPrazo:
                throw new JanelaIndisponivelException(JanelaAbaixoDoPrazo);
        }
    }

    /// <summary>
    /// Retirada na loja (#3449): o horário escolhido nunca é passado nem começa antes de agora mais o prazo mínimo de preparo
    /// dos itens (a mesma conta do corte da janela de entrega, sem prazo no site).
    /// </summary>
    private void ValidarPrazoDaRetirada(
        DateTime retiradaUtc, PrazoPreparoCheckout? prazoInput, IReadOnlyDictionary<Guid, CardapioItem> cardapioItens)
    {
        var agora = timeProvider.GetUtcNow().UtcDateTime;
        var prazoMinimo = prazoInput is { } prazo
            ? CalculadoraPrazoPedido.PrazoMinimo(
                cardapioItens.Values.Select(ci => ci.TempoPreparoMinutos), prazo.TempoPreparoPadraoMinutos, prazo.RespiroMinutos)
            : 0;
        if (retiradaUtc <= agora)
            throw new JanelaIndisponivelException(RetiradaHorarioPassado);
        if (retiradaUtc < agora.AddMinutes(prazoMinimo))
            throw new JanelaIndisponivelException(RetiradaAbaixoDoPrazo);
    }

    public async Task<IReadOnlyDictionary<Guid, CardapioItem>> CarregarItensCardapioAsync(
        Guid storefrontId,
        IEnumerable<Guid> cardapioItemIds,
        CancellationToken ct = default,
        IReadOnlySet<Guid>? jaNoPedido = null)
    {
        var cardapioItens = new Dictionary<Guid, CardapioItem>();
        var ids = cardapioItemIds.Distinct().ToList();
        if (ids.Count > MaximoPratosDistintos)
            throw new RegraDeDominioVioladaException($"O pedido aceita até {MaximoPratosDistintos} pratos diferentes.");
        // #1725-8: os pratos vêm numa consulta só; a checagem segue a ordem do pedido para recusar o mesmo item de antes.
        var lidos = (await cardapioItemRepository.ListarPorIdsAsync(storefrontId, ids, ct)).ToDictionary(c => c.Id);

        foreach (var itemId in ids)
        {
            var ci = lidos.GetValueOrDefault(itemId);
            // M1.2 (#1482): item arquivado não se vende, nem por link antigo. M1.3 (#1483): nem o de categoria escondida.
            // #2002: o prato que o pedido já reservou (alteração sem acrescentar nada dele) só precisa existir.
            if (ci is null || jaNoPedido?.Contains(itemId) != true && !ci.EstaOfertado())
                throw new RegraDeDominioVioladaException(ci?.NomeEfetivo() is { Length: > 0 } nome
                    ? $"{nome} está indisponível no cardápio agora."
                    : "Um item do pedido não está mais no cardápio.");
            cardapioItens[itemId] = ci;
        }

        return cardapioItens;
    }

    /// <summary>
    /// Recusa, antes de criar o pedido e ocupar a vaga, porção de outro prato ou esgotada (M1.4b, #1531),
    /// item sem preço (#1615) e quantidade acima do teto (#3478).
    /// </summary>
    public static void ValidarItens(IEnumerable<ItemPedidoCheckout> itens, IReadOnlyDictionary<Guid, CardapioItem> cardapioItens,
        int teto = QuantidadeMaximaPorItem) =>
        ExigirTetoPorPorcao(itens.Select(i =>
            (i.CardapioItemId, PorcaoEPreco(cardapioItens[i.CardapioItemId], i.VariacaoId).Porcao?.Id, i.Qtd)), teto);

    /// <summary>
    /// #3478: o teto vale para a soma das linhas do mesmo prato e porção. A porção chega resolvida, para "sem porção" e
    /// a porção padrão contarem juntas.
    /// </summary>
    public static void ExigirTetoPorPorcao(IEnumerable<(Guid CardapioItemId, Guid? PorcaoId, int Qtd)> linhas,
        int teto = QuantidadeMaximaPorItem)
    {
        if (linhas.GroupBy(l => (l.CardapioItemId, l.PorcaoId))
            .Any(g => g.Sum(l => (long)l.Qtd) > teto))
            throw new RegraDeDominioVioladaException($"A quantidade de cada item vai até {teto}.");
    }

    /// <summary>
    /// M1.4b (#1531): com porção, o preço é o dela (absoluto, ADR-0035). PED-01 (#656): item a R$ 0 não
    /// vira pedido; a guarda existia só no pedido digitado e no balcão.
    /// </summary>
    private static (CardapioItemVariacao? Porcao, decimal Preco) PorcaoEPreco(CardapioItem ci, Guid? variacaoId, bool mantida = false)
    {
        var porcao = ci.PorcaoParaVenda(variacaoId, exigirDisponivel: !mantida);
        var preco = porcao?.PrecoStorefront ?? ci.PrecoEfetivo();
        if (preco <= 0m)
            throw new RegraDeDominioVioladaException(
                $"{(ci.NomeEfetivo() is { Length: > 0 } nome ? nome : "Um item")} está sem preço no cardápio.");
        return (porcao, preco);
    }

    /// <summary>
    /// Grava um <see cref="DomainPedidoItem"/> por item pedido, com o snapshot do cardápio (nome,
    /// preço efetivo, <c>CardapioItemId</c>) e a observação do item. Devolve na ordem da entrada.
    /// </summary>
    public async Task<IReadOnlyList<DomainPedidoItem>> AdicionarItensAsync(
        DomainPedido pedido,
        IEnumerable<ItemPedidoCheckout> itens,
        IReadOnlyDictionary<Guid, CardapioItem> cardapioItens,
        CancellationToken ct = default,
        IReadOnlySet<(Guid CardapioItemId, Guid? VariacaoId)>? mantidas = null)
    {
        var criados = new List<DomainPedidoItem>();
        foreach (var inputItem in itens)
        {
            var ci = cardapioItens[inputItem.CardapioItemId];
            var (porcao, precoUnit) = PorcaoEPreco(ci, inputItem.VariacaoId,
                mantida: mantidas?.Contains((inputItem.CardapioItemId, inputItem.VariacaoId)) == true);
            var item = new DomainPedidoItem
            {
                Id = Guid.NewGuid(),
                PedidoId = pedido.Id,
                ProdutoId = ci.ProdutoId,
                CardapioItemId = ci.Id,
                CardapioItemVariacaoId = porcao?.Id,
                ProdutoVariacaoId = porcao?.ProdutoVariacaoId,
                VariacaoRotuloSnapshot = porcao?.Rotulo,
                SkuSnapshot = porcao?.Sku?.Value,
                LinhaSnapshot = ci.Linha.ParaContrato(),
                ConservacaoSnapshot = ci.Conservacao.ParaContrato(),
                Nome = ci.NomeEfetivo() ?? $"Item {ci.ProdutoId}",
                Quantidade = inputItem.Qtd,
                PrecoUnitario = precoUnit,
                Subtotal = SubtotalDaLinha(inputItem.Qtd, precoUnit),
                Observacao = string.IsNullOrWhiteSpace(inputItem.Observacao) ? null : inputItem.Observacao.Trim(),
                CriadoEm = timeProvider.GetUtcNow().UtcDateTime,
            };
            await pedidoRepository.AddItemAsync(item, ct);
            criados.Add(item);
        }

        return criados;
    }

    /// <summary>Grava o item de frete cotado (<c>Entrega — rótulo</c>, quantidade 1).</summary>
    public async Task<DomainPedidoItem> AdicionarItemFreteAsync(
        DomainPedido pedido,
        string rotulo,
        decimal valor,
        CancellationToken ct = default)
    {
        var itemFrete = new DomainPedidoItem
        {
            Id = Guid.NewGuid(),
            PedidoId = pedido.Id,
            ProdutoId = null,
            Nome = $"Entrega — {rotulo}",
            Quantidade = 1,
            PrecoUnitario = valor,
            Subtotal = valor,
            CriadoEm = timeProvider.GetUtcNow().UtcDateTime,
        };
        await pedidoRepository.AddItemAsync(itemFrete, ct);
        return itemFrete;
    }


    // ── Helpers ─────────────────────────────────────────────────────────────

    private async Task<StorefrontEntity> ResolverStorefrontAsync(CheckoutCoreInput input, CancellationToken ct)
    {
        StorefrontEntity? storefront;
        string referencia;
        if (input.Slug is not null)
        {
            storefront = await storefrontRepository.GetBySlugAsync(input.Slug, ct);
            referencia = input.Slug;
        }
        else if (input.EmpresaId is { } empresaId)
        {
            storefront = await storefrontRepository.GetByEmpresaAsync(empresaId, ct);
            referencia = empresaId.ToString();
        }
        else
        {
            throw new ArgumentException("Informe o Slug ou a EmpresaId da loja.", nameof(input));
        }

        if (storefront is null || !storefront.Ativo)
            throw new StorefrontNaoEncontradoException(referencia);

        return storefront;
    }

    private async Task<IReadOnlyList<string>> BuscarJanelasAlternativasAsync(
        Guid storefrontId,
        DateOnly dataEntrega,
        Guid janelaExcluidaId,
        CancellationToken ct)
    {
        try
        {
            var janelas = await janelaEntregaRepository.GetAtivasDoStorefrontAsync(storefrontId, ct);
            var janelaIds = janelas
                .Where(j => j.Id != janelaExcluidaId)
                .Select(j => j.Id)
                .ToList();

            if (janelaIds.Count == 0) return Array.Empty<string>();

            var contagens = await vagaOcupadaRepository.ContarPorJanelaPeriodoAsync(
                janelaIds, dataEntrega, dataEntrega, ct);

            return janelas
                .Where(j => j.Id != janelaExcluidaId
                         && j.DiaDaSemana == (int)dataEntrega.DayOfWeek)
                .Select(j =>
                {
                    var ocupadas = contagens.TryGetValue((j.Id, dataEntrega), out var c) ? c : 0;
                    return (Janela: j, Restantes: j.CapacidadeMaxima - ocupadas);
                })
                .Where(x => x.Restantes > 0)
                .OrderBy(x => x.Janela.HoraInicio)
                .Take(5)
                .Select(x => $"{x.Janela.Label} ({x.Restantes} vaga(s))")
                .ToList();
        }
        catch
        {
            return Array.Empty<string>(); // best-effort
        }
    }
}
