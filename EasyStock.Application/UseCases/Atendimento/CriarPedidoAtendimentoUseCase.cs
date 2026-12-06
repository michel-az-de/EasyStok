using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Services.Atendimento;
using EasyStock.Application.Services.Campanhas;
using EasyStock.Application.Services.Storefront;
using EasyStock.Application.UseCases.CriarPedido;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Domain.Sales;

namespace EasyStock.Application.UseCases.Atendimento;

/// <summary>
/// Pedido fechado na conversa (S10): endereço do cliente, janela e data vêm do agente.
/// </summary>
public sealed record CriarPedidoAtendimentoInput(
    Guid EmpresaId,
    Guid ConversaId,
    Guid ClienteId,
    IReadOnlyList<ItemPedidoCheckout> Itens,
    Guid JanelaId,
    DateOnly DataEntrega,
    Guid? EnderecoId,
    string? Observacoes = null, decimal? FreteCombinado = null,
    long? VinculoRevisaoEsperada = null, SituacaoConversa? SituacaoEsperada = null,
    decimal? SubtotalItensVisto = null,
    int TetoPorItem = CheckoutCoreService.QuantidadeMaximaPorItem,
    TimeOnly? HorarioRetirada = null)
{
    /// <summary>Retirada na loja (#3449): com horário, o pedido sai sem endereço, frete, janela de entrega e vaga.</summary>
    public bool Retirada => HorarioRetirada is not null;
}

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
/// rodam numa transação com a linha da conversa travada (<c>FOR UPDATE</c>). Clique duplo no console, ou
/// console e ferramenta do agente ao mesmo tempo, esperam um pelo outro e o segundo é recusado. Lock em vez
/// de <c>xmin</c>: a conversa é atualizada o tempo todo pelo webhook e pelo agente, e um token de
/// concorrência na entidade inteira daria 409 espúrio no fluxo de mensagens.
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

        if (conversa.ClienteId != input.ClienteId)
        {
            if (input.VinculoRevisaoEsperada.HasValue)
                throw new ContextoPedidoAtendimentoAlteradoException("A identidade mudou. Confira a pessoa antes de criar o pedido.");
            throw new RegraDeDominioVioladaException("O cliente escolhido não é o cliente desta conversa.");
        }

        var cliente = await clienteRepository.GetByIdWithDetailsAsync(input.EmpresaId, input.ClienteId)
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
            if (conversa.EmpresaId != input.EmpresaId || conversa.ClienteId != input.ClienteId || conversa.VinculoEmRevisao
                || conversa.VinculoRevisao != revisaoVinculo)
                throw new ContextoPedidoAtendimentoAlteradoException("A identidade mudou. Confira a pessoa antes de criar o pedido.");
            if (input.SituacaoEsperada is { } situacao && conversa.Situacao != situacao)
                throw new ContextoPedidoAtendimentoAlteradoException("A situação da conversa mudou. Atualize antes de criar o pedido.");
            await GarantirSemPedidoEmAndamentoAsync(input.EmpresaId, emAndamento);
            return await ReservarAsync(input, conversa, cliente, endereco, configuracao, token);
        }, ct);
    }

    private async Task GarantirSemPedidoEmAndamentoAsync(Guid empresaId, Guid? pedidoEmAndamentoId)
    {
        if (pedidoEmAndamentoId is not { } pedidoId) return;
        var anterior = await pedidoRepository.GetByIdWithDetailsAsync(empresaId, pedidoId);
        if (anterior is not null && !PedidoStateMachine.EstaFinalizado(anterior.StatusEnum))
            throw new PedidoEmAndamentoException();
    }

    private async Task<PedidoReservado> ReservarAsync(
        CriarPedidoAtendimentoInput input,
        Conversa conversa,
        EasyStock.Domain.Entities.Cliente cliente,
        EasyStock.Domain.Entities.ClienteEndereco? endereco,
        ConfiguracaoAtendimento configuracao,
        CancellationToken ct)
    {
        var reservado = await checkoutCore.CriarPedidoComReservaAsync(
            new CheckoutCoreInput(
                ClienteId: cliente.Id,
                Itens: input.Itens,
                JanelaId: input.JanelaId,
                DataEntrega: input.DataEntrega,
                Cep: endereco?.Cep ?? string.Empty,
                Origem: OrigemPedido.DoCanal(conversa.Canal),
                EmpresaId: input.EmpresaId,
                Observacoes: input.Observacoes,
                Prazo: new PrazoPreparoCheckout(configuracao.TempoPreparoPadraoMinutos, configuracao.RespiroMinutos),
                Numero: endereco?.Numero,
                EnderecoEntrega: endereco is null ? null : EasyStock.Application.Services.Pedidos.DadosEnderecoEntrega.De(endereco), FreteCombinado: input.FreteCombinado,
                OrigemDaConversa: conversa.OrigemAnuncio, // #2928: o pedido leva o anúncio que valia na conversa
                SubtotalItensVisto: input.SubtotalItensVisto,
                TetoPorItem: input.TetoPorItem,
                HorarioRetirada: input.HorarioRetirada),
            ct);

        // Retrato do cliente, como o Pedido.Criar e o checkout guest gravam: sem ele o KDS e as Entregas
        // mostram "Cliente sem nome" (#1474).
        reservado.Pedido.ClienteNome = cliente.Nome;
        reservado.Pedido.ClienteTelefone = cliente.Telefone;
        reservado.Pedido.ClienteApt = cliente.Apt;

        // S14: a dona liberou o lead fora de área; pago, o pedido espera por ela (S12/S13), não vai para a cozinha.
        if (ContextoConversaJson.Ler<bool>(conversa, ContextoConversaJson.ForaDeAreaLiberado))
            reservado.Pedido.MarcarRequerAprovacao(MotivoForaDeArea);

        conversa.DefinirPedidoEmAndamento(reservado.Pedido.Id);
        // #1686-1: comanda aberta da conversa ficaria órfã (o cliente editaria e receberia 409 a cada salvar). Vence na
        // mesma transação do pedido; a comanda que está criando este pedido já foi consumida e não entra.
        await links.ExpirarPendentesAsync(input.EmpresaId, conversa.Id, relogio.GetUtcNow().UtcDateTime, ct);
        // S30: pedido de quem recebeu campanha na semana conta como conversão dela.
        await atribuicaoCampanha.AtribuirAsync(input.EmpresaId, cliente.Id, reservado.Pedido.Id, ct);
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
