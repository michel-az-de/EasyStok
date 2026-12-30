using System.Diagnostics;
using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Application.Services.Campanhas;
using EasyStock.Application.Services.Storefront;
using EasyStock.Application.UseCases.CriarPedido;
using EasyStock.Application.UseCases.Pedidos.Cobranca;
using EasyStock.Domain.Exceptions.Storefront;
using EasyStock.Domain.Entities.Storefront;
using EasyStock.Domain.Sales;
using EasyStock.Domain.ValueObjects;
using DomainCliente = EasyStock.Domain.Entities.Cliente;
using DomainPedido = EasyStock.Domain.Entities.Pedido;

namespace EasyStock.Application.UseCases.Storefront.Checkout;

/// <summary>
/// Checkout GUEST do storefront — cliente nao autenticado (issue #680), cobrado pelo Mercado Pago (#1254).
///
/// <para>
/// Mesmo caminho do <see cref="IniciarCheckoutUseCase"/> e do pedido da conversa: o
/// <see cref="CheckoutCoreService"/> (S10) valida CEP na area de entrega, janela e bloqueios, cria o
/// pedido, reserva a vaga e deixa o pedido em <c>AguardandoPagamento</c>; o
/// <see cref="GerarCobrancaPedidoUseCase"/> (S11) cria a preferencia de 30 min e grava a
/// <c>CobrancaPedido</c>. O webhook (S32) confirma; o job expira e cancela sem pagamento.
/// </para>
///
/// <para>
/// O que e so do guest: cadastro guest isolado, sem tratar telefone informado como identidade verificada,
/// snapshot de nome e telefone no pedido, endereco (CEP e numero) nas observacoes e token de
/// acompanhamento sem login (#681). CEP fora da area (zona ou raio) e recusado como no logado: sem
/// frete cotado nao ha o que cobrar. Cliente bloqueado e recusado antes da vaga (#1291).
/// </para>
///
/// <para>
/// <strong>Ponte (#1306), temporaria:</strong> o site ainda nao manda janela. Sem <c>JanelaId</c> e
/// <c>DataEntrega</c>, o guest segue o modo antigo (#680): pedido em <c>aguardando_aprovacao_baba</c>, sem
/// vaga, sem frete e sem cobranca; a dona agenda e cobra pelo WhatsApp. So um dos dois e recusado. Sai
/// quando o site publicar o passo de janela.
/// </para>
/// </summary>
public sealed class IniciarCheckoutGuestUseCase(
    IStorefrontRepository storefrontRepository,
    CheckoutCoreService checkoutCore,
    GerarCobrancaPedidoUseCase gerarCobranca,
    IClienteStorefrontRepository clienteRepository,
    IPedidoStorefrontRepository pedidoRepository,
    IUnitOfWork unitOfWork,
    AcompanhamentoTokenService tokenService,
    AtribuicaoPedidoCampanha atribuicaoCampanha,
    ITenantContextAccessor tenantContext,
    TimeProvider timeProvider,
    ILogger<IniciarCheckoutGuestUseCase> logger,
    EasyStock.Application.Services.Pedidos.EnderecoEntregaPedido enderecoEntrega)
{
    /// <summary>Validade do link, em segundos (a mesma do checkout logado).</summary>
    private static readonly int ExpiresInSeconds = (int)GerarCobrancaPedidoUseCase.Validade.TotalSeconds;

    /// <summary>Tamanho de <c>pedidos.ClienteNome</c>; acima disso o banco recusava com erro interno (#1719).</summary>
    private const int NomeMaximo = 150;

    public async Task<IniciarCheckoutGuestResult> ExecuteAsync(
        IniciarCheckoutGuestInput input,
        CancellationToken ct = default,
        Func<Guid, CancellationToken, Task>? pedidoCriado = null,
        Func<CancellationToken, Task>? antesCriarPedido = null)
    {
        ArgumentNullException.ThrowIfNull(input);

        // #3545: o desconto exige número confirmado; o convidado não o prova. Nada é criado.
        if (input.DescontoPrimeiroPedido)
            throw new DescontoPrimeiroPedidoIndisponivelException();

        var sw = Stopwatch.StartNew();

        // ── Validacoes iniciais ──────────────────────────────────────────
        var nome = (input.Nome ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(nome) || nome.Length < 2)
            throw new RegraDeDominioVioladaException("Nome e obrigatorio (min 2 caracteres).");
        if (nome.Length > NomeMaximo)
            throw new RegraDeDominioVioladaException($"O nome vai até {NomeMaximo} caracteres.");

        var telefoneE164 = TelefoneE164.From(input.Telefone).Value;

        var cep = CheckoutCoreService.ValidarEntrada(
            input.Cep, input.Items?.Select(i => (i.CardapioItemId, i.Qtd)).ToList());

        if (input.JanelaId.HasValue != input.DataEntrega.HasValue)
            throw new RegraDeDominioVioladaException(
                "Informe a janela e a data de entrega juntas, ou nenhuma das duas.");

        // ── Resolver storefront ──────────────────────────────────────────
        var storefront = await storefrontRepository.GetBySlugAsync(input.Slug, ct);
        if (storefront is null || !storefront.Ativo)
            throw new StorefrontNaoEncontradoException(input.Slug);

        // #1784: sem janela o pedido não passa pelo core, que é onde a pausa manual recusa; checar antes
        // do cadastro guest para não criar cliente nem pedido com a loja fechada na mão.
        if (input.JanelaId is null)
            await checkoutCore.GarantirLojaAbertaAsync(storefront.EmpresaId, ct);

        async Task<(PedidoReservado? Reservado, IniciarCheckoutGuestResult? Legado)> CriarAsync(CancellationToken token)
        {
            if (antesCriarPedido is not null) await antesCriarPedido(token);
            // ── Cadastro guest isolado; telefone informado não equivale a OTP ──
            var (cliente, clienteNovo) = await ResolverClienteAsync(storefront.EmpresaId, nome, telefoneE164, cep, input.EnderecoEntrega, ct);

            // #1291: o bloqueio vale em todos os canais (S24); nada de vaga ocupada nem pedido.
            if (cliente.Bloqueado)
                throw new ClienteBloqueadoException(cliente.Id);

            if (input.JanelaId is not { } janelaId || input.DataEntrega is not { } dataEntrega)
                return (Reservado: (PedidoReservado?)null, Legado: (IniciarCheckoutGuestResult?)await CriarSemJanelaAsync(storefront.Id, storefront.EmpresaId, cliente, clienteNovo, nome, telefoneE164,
                    cep, input, sw, ct, pedidoCriado));

            // ── Fases 1 e 2: pedido, frete cotado e vaga (S10) ───────────────
            var reservaNova = await checkoutCore.CriarPedidoComReservaAsync(
                new CheckoutCoreInput(
                    ClienteId: cliente.Id,
                    Itens: input.Items!.Select(i => new ItemPedidoCheckout(i.CardapioItemId, i.Qtd)).ToList(),
                    JanelaId: janelaId,
                    DataEntrega: dataEntrega,
                    Cep: cep,
                    Origem: OrigemPedido.StorefrontGuest,
                    Slug: input.Slug,
                    Observacoes: MontarObservacoes(input.Observacoes, cep, input.Numero),
                    Numero: input.Numero,
                    EnderecoEntrega: input.EnderecoEntrega,
                    Campanha: input.Campanha, OrigemDaConversa: input.OrigemDaConversa,
                    SubtotalItensVisto: input.SubtotalItensVisto, FreteVisto: input.FreteVisto),
                ct);

            var pedidoNovo = reservaNova.Pedido;
            pedidoNovo.ClienteNome = nome;          // snapshot do nome fornecido AGORA
            pedidoNovo.ClienteTelefone = telefoneE164;
            await pedidoRepository.UpdateAsync(pedidoNovo, ct);

            // #1226: mesma conversão da campanha que o pedido da conversa (S30); requisição anônima, o tenant
            // da loja liga o filtro e a RLS. Commit antes da fase 3, que pode falhar com o pedido já criado
            // (mesma ordem do checkout logado).
            tenantContext.SetCurrentTenant(storefront.EmpresaId);
            await atribuicaoCampanha.AtribuirAsync(storefront.EmpresaId, cliente.Id, pedidoNovo.Id, ct);
            await unitOfWork.CommitAsync();

            if (pedidoCriado is not null) await pedidoCriado(pedidoNovo.Id, token);
            return (Reservado: (PedidoReservado?)reservaNova, Legado: (IniciarCheckoutGuestResult?)null);
        }
        var criacao = antesCriarPedido is null ? await CriarAsync(ct)
            : await unitOfWork.ExecuteInTransactionSemRetryAsync(CriarAsync, ct);
        if (criacao.Legado is not null) return criacao.Legado;
        var reservado = criacao.Reservado!;
        var pedido = reservado.Pedido;

        // ── Fase 3: cobranca do Mercado Pago (S11) ─────────────────────────
        var cobranca = await gerarCobranca.ExecuteAsync(reservado, conversaId: input.ConversaId);

        var token = tokenService.Gerar(pedido.Id);
        var numeroCurto = CodigoCurto.De(pedido.Id);
        var frete = reservado.ItemFrete.PrecoUnitario;

        logger.LogInformation(
            "Checkout guest ok pedidoId={PedidoId} numeroCurto={Numero} storefrontId={StorefrontId} clienteNovo={Novo} frete={Frete} elapsedMs={Ms}",
            pedido.Id, numeroCurto, storefront.Id, true, frete, sw.ElapsedMilliseconds);

        return new IniciarCheckoutGuestResult(
            pedido.Id, numeroCurto, token, frete, cobranca.LinkPagamento, ExpiresInSeconds, pedido.Desconto);
    }

    /// <summary>
    /// Ponte #1306: modo antigo do guest (#680), sem vaga nem cobranca. O pedido vai para a aprovacao da dona,
    /// que agenda e cobra pelo WhatsApp; o site monta a mensagem com o numero curto.
    /// </summary>
    private async Task<IniciarCheckoutGuestResult> CriarSemJanelaAsync(
        Guid storefrontId, Guid empresaId, DomainCliente cliente, bool clienteNovo, string nome, string telefoneE164,
        string cep, IniciarCheckoutGuestInput input, Stopwatch sw, CancellationToken ct,
        Func<Guid, CancellationToken, Task>? pedidoCriado)
    {
        var itensPedidos = input.Items!.Select(i => new ItemPedidoCheckout(i.CardapioItemId, i.Qtd)).ToList();
        var cardapioItens = await checkoutCore.CarregarItensCardapioAsync(
            storefrontId, itensPedidos.Select(i => i.CardapioItemId), ct);
        CheckoutCoreService.ValidarItens(itensPedidos, cardapioItens);
        CheckoutCoreService.ExigirSubtotalVisto(input.SubtotalItensVisto, itensPedidos, cardapioItens);

        var pedido = DomainPedido.Criar(
            empresaId: empresaId, cliente: cliente, origem: OrigemPedido.StorefrontGuest,
            statusInicial: StatusPedido.AguardandoAprovacaoBaba);
        pedido.DefinirOrigemAnuncio(checkoutCore.OrigemDoPedido(input.Campanha, input.OrigemDaConversa));
        await enderecoEntrega.RegistrarAsync(pedido,
            input.EnderecoEntrega ?? new EasyStock.Application.Services.Pedidos.DadosEnderecoEntrega(null, input.Numero, null, null, null, null, input.Cep), ct);
        pedido.ClienteNome = nome;
        pedido.ClienteTelefone = telefoneE164;
        pedido.Observacoes = MontarObservacoes(input.Observacoes, cep, input.Numero);
        await pedidoRepository.AddAsync(pedido, ct);

        // PEDIDO-03: o fixup do EF ja insere cada item em pedido.Itens (pedido rastreado); sem a guarda a
        // mesma instancia entrava 2x e RecalcularTotal dobrava o Total (mesma classe do #595).
        foreach (var item in await checkoutCore.AdicionarItensAsync(pedido, itensPedidos, cardapioItens, ct))
            if (!pedido.Itens.Contains(item))
                pedido.Itens.Add(item);
        pedido.RecalcularTotal();
        pedido.AlteradoEm = timeProvider.GetUtcNow().UtcDateTime;
        await pedidoRepository.UpdateAsync(pedido, ct);

        tenantContext.SetCurrentTenant(empresaId);
        await atribuicaoCampanha.AtribuirAsync(empresaId, cliente.Id, pedido.Id, ct);
        await unitOfWork.CommitAsync();

        var numeroCurto = CodigoCurto.De(pedido.Id);
        logger.LogInformation(
            "Checkout guest sem janela (ponte #1306) pedidoId={PedidoId} numeroCurto={Numero} storefrontId={StorefrontId} clienteNovo={Novo} elapsedMs={Ms}",
            pedido.Id, numeroCurto, storefrontId, clienteNovo, sw.ElapsedMilliseconds);

        if (pedidoCriado is not null) await pedidoCriado(pedido.Id, ct);
        return new IniciarCheckoutGuestResult(pedido.Id, numeroCurto, tokenService.Gerar(pedido.Id), FreteEstimado: null);
    }

    private async Task<(DomainCliente Cliente, bool Novo)> ResolverClienteAsync(
        Guid empresaId, string nome, string telefoneE164, string cep,
        EasyStock.Application.Services.Pedidos.DadosEnderecoEntrega? endereco, CancellationToken ct)
    {
        // O bloqueio comercial continua valendo; consultar não concede identidade nem altera cadastro.
        var declarado = await clienteRepository.GetByTelefoneHashAsync(empresaId, ClienteOtp.CalcularTelefoneHash(telefoneE164), ct);
        if (declarado is { Bloqueado: true }) throw new ClienteBloqueadoException(declarado.Id);
        // PEDIDO-06: o bloqueio feito pelo WhatsApp, pelo console ou num pedido guest anterior vive em outro
        // cadastro (outro hash); o telefone é o que liga os canais.
        var bloqueadoPorTelefone = await clienteRepository.GetBloqueadoPorTelefoneAsync(empresaId, telefoneE164, ct);
        if (bloqueadoPorTelefone is not null) throw new ClienteBloqueadoException(bloqueadoPorTelefone.Id);
        // O telefone informado não prova posse: o pedido usa um cadastro guest separado.
        var cliente = DomainCliente.CriarParaStorefront(empresaId,
            ClienteOtp.CalcularTelefoneHash($"guest:{Guid.NewGuid():N}"), timeProvider);
        cliente.Nome = nome;
        cliente.Telefone = telefoneE164;
        cliente.Cep = cep;
        // O cadastro guest é só deste pedido: guardar o endereço digitado não toca cadastro alheio (#1704).
        if (endereco is { Logradouro.Length: > 0 })
        {
            cliente.Endereco = string.Join(", ", new[] { endereco.Logradouro, endereco.Numero }.Where(s => !string.IsNullOrWhiteSpace(s)));
            cliente.Complemento = endereco.Complemento;
            cliente.Bairro = endereco.Bairro;
            cliente.Cidade = endereco.Cidade;
        }
        await clienteRepository.AddAsync(cliente, ct);
        return (cliente, true);
    }

    // ── Helpers ──────────────────────────────────────────────────────────

    private static string MontarObservacoes(string? obsCliente, string cepNormalizado, string? numero)
    {
        var partes = new List<string>(3);
        if (!string.IsNullOrWhiteSpace(obsCliente))
            partes.Add(obsCliente.Trim());
        var cepFmt = cepNormalizado.Length == 8
            ? $"{cepNormalizado[..5]}-{cepNormalizado[5..]}"
            : cepNormalizado;
        var enderecoInfo = string.IsNullOrWhiteSpace(numero)
            ? $"[Guest] CEP {cepFmt}"
            : $"[Guest] CEP {cepFmt}, numero {numero!.Trim()}";
        partes.Add(enderecoInfo);
        return string.Join(" | ", partes);
    }
}
