using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Application.Services.Atendimento;
using EasyStock.Application.Services.Campanhas;
using EasyStock.Application.Services.Pedidos;
using EasyStock.Application.Services.Storefront;
using EasyStock.Application.UseCases.Atendimento.Endereco;
using EasyStock.Application.UseCases.CriarPedido;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Sales;
using EasyStock.Domain.Entities.Storefront;

namespace EasyStock.Application.UseCases.Atendimento;

/// <summary>
/// Pedido fechado na conversa (S10): endereço do cliente, janela e data vêm da comanda do console. <see cref="ClienteId"/> nulo é o
/// pedido do visitante do site em conferência (#3651): sem cliente, com nome, telefone e endereço da própria conversa.
/// </summary>
public sealed record CriarPedidoAtendimentoInput(
    Guid EmpresaId,
    Guid ConversaId,
    Guid? ClienteId,
    IReadOnlyList<ItemPedidoCheckout> Itens,
    Guid JanelaId,
    DateOnly DataEntrega,
    Guid? EnderecoId,
    string? Observacoes = null, decimal? FreteCombinado = null,
    long? VinculoRevisaoEsperada = null,
    decimal? SubtotalItensVisto = null,
    decimal? FreteVisto = null,
    int TetoPorItem = CheckoutCoreService.QuantidadeMaximaPorItem,
    TimeOnly? HorarioRetirada = null,
    LancamentoDaEquipe? LancadoPelaEquipe = null)
{
    /// <summary>Retirada na loja (#3449): com horário, o pedido sai sem endereço, frete, janela de entrega e vaga.</summary>
    public bool Retirada => HorarioRetirada is not null;
}

/// <summary>#4072: quem da equipe lançou o pedido na conversa. Sem isto, foi o cliente.</summary>
public sealed record LancamentoDaEquipe(Guid? UsuarioId, string UsuarioNome);

public sealed class ContextoPedidoAtendimentoAlteradoException(string message) : RegraDeDominioVioladaException(message);

/// <summary>
/// Cria o pedido da conversa pelo mesmo núcleo do site (<see cref="CheckoutCoreService"/>): itens com
/// snapshot do cardápio e observação por item, frete pelo CEP do endereço escolhido, vaga ocupada e
/// pedido em <c>AguardandoPagamento</c> com a origem do canal da conversa (<see cref="OrigemPedido.DoCanal"/>). Grava
/// <c>Conversa.PedidoEmAndamentoId</c>. A cobrança fica com a S11, que recebe o
/// <see cref="PedidoReservado"/> devolvido aqui. O núcleo revalida o prazo mínimo (S16, RN-21) com o preparo
/// padrão e o respiro de <c>ConfiguracaoAtendimento</c>.
///
/// <para>
/// Um pedido por vez na conversa (#1238): a checagem de "sem pedido em andamento" e a gravação do novo
/// rodam numa transação com a linha da conversa travada (<c>FOR UPDATE</c>). Clique duplo no console, ou dois pedidos da mesma conversa ao mesmo tempo, esperam um pelo outro e o segundo é recusado. Lock em vez
/// de <c>xmin</c>: a conversa é atualizada o tempo todo pelo webhook, e um token de
/// concorrência na entidade inteira daria 409 espúrio no fluxo de mensagens.
/// </para>
///
/// <para>
/// #3651: na conferência do site (<see cref="Conversa.ConferenciaDeVisitanteDoSite"/>) o pedido sai sem cliente. O cadastro
/// existente nunca é lido nem alterado: só a flag de bloqueio do telefone (S24). Nome e telefone vêm do contato da conversa e
/// o endereço, do que o visitante confirmou nela (<see cref="ContextoConversaJson.EnderecoConfirmadoSite"/>).
/// </para>
/// </summary>
public sealed class CriarPedidoAtendimentoUseCase(
    CheckoutCoreService checkoutCore,
    IConversaRepository conversaRepository,
    IClienteRepository clienteRepository,
    IPedidoRepository pedidoRepository,
    IConfiguracaoAtendimentoRepository configuracaoRepository,
    IUnitOfWork unitOfWork,
    AtribuicaoPedidoCampanha atribuicaoCampanha,
    ILinkCardapioConversaRepository links,
    IClienteStorefrontRepository clientesSite,
    TimeProvider relogio)
{
    /// <summary>Motivo gravado em <c>Pedido.MotivoRequerAprovacao</c> quando a dona liberou o lead fora de área (S14).</summary>
    public const string MotivoForaDeArea = "fora_de_area";

    public const string PedidoEmAndamento = "Esta conversa já tem um pedido em andamento.";

    public async Task<PedidoReservado> ExecuteAsync(
        CriarPedidoAtendimentoInput input,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(input);

        var conversa = await conversaRepository.ObterPorIdAsync(input.EmpresaId, input.ConversaId, ct)
            ?? throw new RegraDeDominioVioladaException("Conversa não encontrada. Atualize a tela e tente de novo.");
        var revisaoVinculo = input.VinculoRevisaoEsperada ?? conversa.VinculoRevisao;

        if (input.ClienteId is not { } clienteId)
            return await ExecutarConferenciaAsync(input, conversa, revisaoVinculo, ct);

        if (conversa.ClienteId != clienteId)
        {
            if (input.VinculoRevisaoEsperada.HasValue)
                throw new ContextoPedidoAtendimentoAlteradoException("A identidade mudou. Confira a pessoa antes de criar o pedido.");
            throw new RegraDeDominioVioladaException("O cliente escolhido não é o cliente desta conversa.");
        }

        var cliente = await clienteRepository.GetByIdWithDetailsAsync(input.EmpresaId, clienteId)
            ?? throw new RegraDeDominioVioladaException("Cliente não encontrado. Atualize a tela e tente de novo.");

        // S24: bloqueio vale em todos os canais; nada de vaga ocupada nem pedido.
        if (cliente.Bloqueado)
            throw new ClienteBloqueadoException(cliente.Id);

        // Retirada na loja (#3449) não tem endereço; entrega sem endereço do cliente é recusada.
        var endereco = input.Retirada ? null
            : cliente.Enderecos.FirstOrDefault(e => e.Id == input.EnderecoId)
                ?? throw new RegraDeDominioVioladaException("O endereço escolhido não é deste cliente. Escolha um endereço do cadastro dele.");

        var configuracao = await configuracaoRepository.GetOrDefaultAsync(input.EmpresaId);

        // Sem retry: o bloco cria Guids novos e não pode ser reexecutado numa falha transitória.
        return await unitOfWork.ExecuteInTransactionSemRetryAsync(async token =>
        {
            var emAndamento = await conversaRepository.TravarParaPedidoAsync(input.EmpresaId, conversa.Id, token);
            // A identidade pode ter sido corrigida enquanto esta requisição aguardava a trava.
            conversa = await conversaRepository.ObterPorIdComLockAsync(input.EmpresaId, conversa.Id, token)
                ?? throw new RegraDeDominioVioladaException("Conversa não encontrada.");
            if (conversa.EmpresaId != input.EmpresaId || conversa.ClienteId != clienteId || conversa.VinculoEmRevisao
                || conversa.VinculoRevisao != revisaoVinculo)
                throw new ContextoPedidoAtendimentoAlteradoException("A identidade mudou. Confira a pessoa antes de criar o pedido.");
            await GarantirSemPedidoEmAndamentoAsync(input.EmpresaId, emAndamento);
            return await ReservarAsync(input, conversa, new DestinoPedido(cliente.Id, cliente.Nome, cliente.Telefone, cliente.Apt,
                endereco?.Cep ?? string.Empty, endereco?.Numero, endereco is null ? null : DadosEnderecoEntrega.De(endereco)),
                configuracao, token);
        }, ct);
    }

    /// <summary>#3651: pedido sem cliente da conferência do site. Qualquer outro caso (WhatsApp, cliente retirado) segue recusado.</summary>
    private async Task<PedidoReservado> ExecutarConferenciaAsync(
        CriarPedidoAtendimentoInput input, Conversa conversa, long revisaoVinculo, CancellationToken ct)
    {
        if (!conversa.ConferenciaDeVisitanteDoSite)
            throw input.VinculoRevisaoEsperada.HasValue
                ? new ContextoPedidoAtendimentoAlteradoException("A identidade mudou. Confira a pessoa antes de criar o pedido.")
                : new RegraDeDominioVioladaException("O cliente escolhido não é o cliente desta conversa.");

        var configuracao = await configuracaoRepository.GetOrDefaultAsync(input.EmpresaId);
        return await unitOfWork.ExecuteInTransactionSemRetryAsync(async token =>
        {
            var emAndamento = await conversaRepository.TravarParaPedidoAsync(input.EmpresaId, conversa.Id, token);
            // A conferência pode ter sido resolvida (cliente ligado ou retirado) enquanto esta requisição aguardava a trava.
            conversa = await conversaRepository.ObterPorIdComLockAsync(input.EmpresaId, conversa.Id, token)
                ?? throw new RegraDeDominioVioladaException("Conversa não encontrada.");
            if (conversa.EmpresaId != input.EmpresaId || !conversa.ConferenciaDeVisitanteDoSite || conversa.VinculoRevisao != revisaoVinculo)
                throw new ContextoPedidoAtendimentoAlteradoException("A identidade mudou. Confira a pessoa antes de criar o pedido.");

            var telefone = conversa.ContatoTelefoneInformado;
            if (string.IsNullOrWhiteSpace(telefone) || string.IsNullOrWhiteSpace(conversa.ContatoNome))
                throw new RegraDeDominioVioladaException("Falta o nome e o telefone do visitante nesta conversa.");
            // S24: o bloqueio vale em todos os canais. Só a flag é consultada; o cadastro não é lido.
            if (await clientesSite.ExisteBloqueadoPorTelefoneAsync(input.EmpresaId, telefone, ClienteOtp.CalcularTelefoneHash(telefone), token))
                throw new ClienteBloqueadoException(Guid.Empty);

            DadosEnderecoEntrega? entrega = null;
            if (!input.Retirada)
            {
                var confirmado = ContextoConversaJson.Ler<EnderecoNormalizado>(conversa, ContextoConversaJson.EnderecoConfirmadoSite);
                if (confirmado is not { Completo: true }
                    || ContextoConversaJson.Ler<EnderecoNormalizado>(conversa, ContextoConversaJson.EnderecoPendente) is not null)
                    throw new RegraDeDominioVioladaException("O endereço de entrega ainda não foi confirmado pelo cliente. Valide e confirme o endereço antes de criar o pedido.");
                entrega = new DadosEnderecoEntrega(confirmado.Logradouro, confirmado.Numero, confirmado.Complemento,
                    confirmado.Bairro, confirmado.Cidade, confirmado.Uf, confirmado.Cep);
            }

            await GarantirSemPedidoEmAndamentoAsync(input.EmpresaId, emAndamento);
            // Sem cliente não há atribuição de campanha. A área de entrega é a do frete cotado pelo CEP, sem frete combinado.
            var reservado = await ReservarAsync(input with { FreteCombinado = null }, conversa,
                new DestinoPedido(null, conversa.ContatoNome, telefone, null, entrega?.Cep ?? string.Empty, entrega?.Numero, entrega),
                configuracao, token);
            ContextoConversaJson.Gravar<EnderecoNormalizado>(conversa, ContextoConversaJson.EnderecoConfirmadoSite, null);
            await unitOfWork.CommitAsync();
            return reservado;
        }, ct);
    }

    private async Task GarantirSemPedidoEmAndamentoAsync(Guid empresaId, Guid? pedidoEmAndamentoId)
    {
        if (pedidoEmAndamentoId is not { } pedidoId) return;
        var anterior = await pedidoRepository.GetByIdWithDetailsAsync(empresaId, pedidoId);
        if (anterior is not null && !PedidoStateMachine.EstaFinalizado(anterior.StatusEnum))
            throw new PedidoEmAndamentoException();
    }

    /// <summary>Quem recebe o pedido: o retrato que vai no pedido. <see cref="ClienteId"/> nulo é a conferência do site (#3651).</summary>
    private sealed record DestinoPedido(
        Guid? ClienteId, string? Nome, string? Telefone, string? Apt, string Cep, string? Numero, DadosEnderecoEntrega? Endereco);

    private async Task<PedidoReservado> ReservarAsync(
        CriarPedidoAtendimentoInput input,
        Conversa conversa,
        DestinoPedido destino,
        ConfiguracaoAtendimento configuracao,
        CancellationToken ct)
    {
        var reservado = await checkoutCore.CriarPedidoComReservaAsync(
            new CheckoutCoreInput(
                ClienteId: destino.ClienteId,
                Itens: input.Itens,
                JanelaId: input.JanelaId,
                DataEntrega: input.DataEntrega,
                Cep: destino.Cep,
                Origem: OrigemPedido.DoCanal(conversa.Canal),
                EmpresaId: input.EmpresaId,
                Observacoes: input.Observacoes,
                Prazo: new PrazoPreparoCheckout(configuracao.TempoPreparoPadraoMinutos, configuracao.RespiroMinutos),
                Numero: destino.Numero,
                EnderecoEntrega: destino.Endereco, FreteCombinado: input.FreteCombinado,
                OrigemDaConversa: conversa.OrigemAnuncio, // #2928: o pedido leva o anúncio que valia na conversa
                SubtotalItensVisto: input.SubtotalItensVisto,
                FreteVisto: input.FreteVisto,
                TetoPorItem: input.TetoPorItem,
                HorarioRetirada: input.HorarioRetirada),
            ct);

        // Retrato do cliente, como o Pedido.Criar e o checkout guest gravam: sem ele o KDS e as Entregas
        // mostram "Cliente sem nome" (#1474).
        reservado.Pedido.ClienteNome = destino.Nome;
        reservado.Pedido.ClienteTelefone = destino.Telefone;
        reservado.Pedido.ClienteApt = destino.Apt;

        // S14: a dona liberou o lead fora de área; pago, o pedido espera por ela (S12/S13), não vai para a cozinha.
        if (destino.ClienteId is not null && ContextoConversaJson.Ler<bool>(conversa, ContextoConversaJson.ForaDeAreaLiberado))
            reservado.Pedido.MarcarRequerAprovacao(MotivoForaDeArea);

        conversa.DefinirPedidoEmAndamento(reservado.Pedido.Id);
        // #1686-1: comanda aberta da conversa ficaria órfã (o cliente editaria e receberia 409 a cada salvar). Vence na
        // mesma transação do pedido; a comanda que está criando este pedido já foi consumida e não entra.
        await links.ExpirarPendentesAsync(input.EmpresaId, conversa.Id, relogio.GetUtcNow().UtcDateTime, ct);
        // S30: pedido de quem recebeu campanha na semana conta como conversão dela.
        if (destino.ClienteId is { } clienteId)
            await atribuicaoCampanha.AtribuirAsync(input.EmpresaId, clienteId, reservado.Pedido.Id, ct);
        // #4072: no chat do site a origem é a mesma do checkout; é este evento que diz que a equipe lançou o pedido.
        if (input.LancadoPelaEquipe is { } equipe)
            await pedidoRepository.AddEventoAsync(new PedidoEvento
            {
                Id = Guid.NewGuid(),
                PedidoId = reservado.Pedido.Id,
                Tipo = PedidoEvento.TipoCriado,
                StatusNovo = reservado.Pedido.Status,
                UsuarioId = equipe.UsuarioId,
                UsuarioNome = equipe.UsuarioNome,
                Origem = "atendimento",
                OcorridoEm = relogio.GetUtcNow().UtcDateTime,
            });
        await unitOfWork.CommitAsync();

        return reservado;
    }

    /// <summary>Endereço padrão do cliente ou, sem padrão, o único cadastrado; senão nulo (é preciso perguntar).</summary>
    public static Guid? EnderecoPadrao(EasyStock.Domain.Entities.Cliente cliente)
    {
        ArgumentNullException.ThrowIfNull(cliente);
        var padrao = cliente.Enderecos.FirstOrDefault(e => e.Padrao);
        if (padrao is not null) return padrao.Id;
        return cliente.Enderecos.Count == 1 ? cliente.Enderecos.First().Id : null;
    }
}
