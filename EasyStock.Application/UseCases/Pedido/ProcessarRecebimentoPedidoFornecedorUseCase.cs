using EasyStock.Application.Ports.Output.Events;
using EasyStock.Application.UseCases.Financeiro.Integracao;
using EasyStock.Application.UseCases.RegistrarEntradaEstoque;
using EasyStock.Domain.Events;

namespace EasyStock.Application.UseCases.Pedido;

/// <param name="ExigirAberto">Recusa pedido já recebido, mesmo em parte, em vez de completar o que falta.</param>
public sealed record ProcessarRecebimentoPedidoFornecedorCommand(
    Guid PedidoId,
    Guid EmpresaId,
    DateTime? DataRecebimento,
    IDictionary<Guid, decimal> ItensRecebidos,
    string? Tracking = null,
    bool ExigirAberto = false);

public sealed record ProcessarRecebimentoPedidoFornecedorResult(
    string Mensagem,
    int ItensProcessados);

public class ProcessarRecebimentoPedidoFornecedorUseCase(
    IPedidoFornecedorRepository pedidoRepository,
    RegistrarEntradaEstoqueUseCase entradaUseCase,
    IMovimentacaoEstoqueRepository movimentacaoRepository,
    IUnitOfWork unitOfWork,
    ILogger<ProcessarRecebimentoPedidoFornecedorUseCase> logger,
    IPublicadorEventos? publicadorEventos = null,
    GerarContaPagarDePedidoFornecedorUseCase? gerarContaPagarUseCase = null)
{
    // #306: o publicador e opcional na assinatura (DI o registra), mas se um evento
    // precisa ser publicado e ele esta null, falhamos explicito em vez de descartar
    // o evento em silencio. Retorna nao-null para o null-analysis do compilador.
    private IPublicadorEventos PublicadorObrigatorio() =>
        publicadorEventos ?? throw new InvalidOperationException(
            "IPublicadorEventos nao injetado: eventos de ProcessarRecebimentoPedidoFornecedor seriam perdidos silenciosamente (#306).");

    public async Task<ProcessarRecebimentoPedidoFornecedorResult> ExecuteAsync(
        ProcessarRecebimentoPedidoFornecedorCommand command,
        CancellationToken ct = default)
    {
        logger.LogInformation(
            "Processando recebimento do pedido {PedidoId} da empresa {EmpresaId}",
            command.PedidoId,
            command.EmpresaId);

        // #1019: transacao explicita garante atomicidade. RegistrarEntradaEstoqueUseCase
        // chama CommitAsync (= SaveChanges) internamente; dentro de uma transacao aberta
        // isso e apenas flush — o commit real e feito aqui no fim. Se qualquer item falhar,
        // rollback reverte entradas de estoque ja salvas + atualizacoes de QuantidadeRecebida.
        var resultado = await unitOfWork.ExecuteInTransactionSemRetryAsync(
            token => ExecutarDentroDaTransacaoAsync(command, token), ct);

        await GerarContaPagarSeRecebidoAsync(command, ct);
        return resultado;
    }

    // #1784: so o PATCH receber (que nao da entrada no estoque) gerava a conta a pagar automatica;
    // o recebimento com estoque fechava o pedido sem ela. Fora da transacao e best-effort, como no
    // PATCH: falha aqui nao desfaz o recebimento e o OrigemRefId torna a chamada idempotente.
    private async Task GerarContaPagarSeRecebidoAsync(ProcessarRecebimentoPedidoFornecedorCommand command, CancellationToken ct)
    {
        if (gerarContaPagarUseCase is null) return;
        try
        {
            var pedido = await pedidoRepository.GetByIdAsync(command.PedidoId);
            if (pedido is null || pedido.Status != Domain.Enums.StatusPedidoFornecedor.Recebido) return;
            await gerarContaPagarUseCase.ExecuteAsync(
                new GerarContaPagarDePedidoFornecedorCommand(pedido.EmpresaId, pedido), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex,
                "Falha ao gerar ContaPagar automatica pra PedidoFornecedor {PedidoId} — recebimento mantido.",
                command.PedidoId);
        }
    }

    private async Task<ProcessarRecebimentoPedidoFornecedorResult> ExecutarDentroDaTransacaoAsync(
        ProcessarRecebimentoPedidoFornecedorCommand command,
        CancellationToken ct)
    {
        // 1. VALIDAÇÕES + CARREGAR AGREGADO
        UseCaseGuards.EnsureNotEmpty(command.PedidoId, nameof(command.PedidoId));
        UseCaseGuards.EnsureEmpresaId(command.EmpresaId);

        // #4145: trava o pedido antes de ler; a ordem é sempre pedido de compra, depois estoque.
        await pedidoRepository.TravarAsync(command.EmpresaId, command.PedidoId, ct);

        var pedido = await pedidoRepository.GetByIdWithItensAsync(command.PedidoId, ct)
            ?? throw new UseCaseValidationException("Pedido não encontrado.");

        if (pedido.EmpresaId != command.EmpresaId)
            throw new UseCaseValidationException("Pedido não pertence à empresa.");

        if (command.ExigirAberto)
            ReceberPedidoFornecedorUseCase.RecusarSeNaoPodeReceber(pedido);

        if (pedido.Status == Domain.Enums.StatusPedidoFornecedor.Cancelado)
            throw new RegraDeDominioVioladaException("Pedido cancelado não pode ser recebido.");

        if (pedido.Status == Domain.Enums.StatusPedidoFornecedor.Recebido)
        {
            logger.LogWarning("Pedido {PedidoId} já foi totalmente recebido (idempotência)", command.PedidoId);
            return new ProcessarRecebimentoPedidoFornecedorResult("Pedido já recebido", 0);
        }

        var itens = pedido.Itens.ToList();
        if (!itens.Any())
            throw new UseCaseValidationException("Pedido sem itens.");

        // 2. PROCESSAR ITENS
        var dataRecebimento = command.DataRecebimento ?? DateTime.UtcNow;
        var itensFinal = 0;
        var houveMudanca = false;

        foreach (var item in itens)
        {
            // command.ItensRecebidos[itemId] e o NOVO TOTAL absoluto recebido
            // (nao o delta). Permite multiplos recebimentos: cliente envia
            // sucessivamente 3, 7, 10 ate fechar quantidade pedida.
            if (!command.ItensRecebidos.TryGetValue(item.Id, out var novoTotalRecebido))
                novoTotalRecebido = item.QuantidadeRecebida;

            if (novoTotalRecebido < item.QuantidadeRecebida)
            {
                logger.LogWarning(
                    "Item {ItemId} novoTotal ({Novo}) menor que ja recebido ({Anterior}); estorno nao suportado, pulando.",
                    item.Id, novoTotalRecebido, item.QuantidadeRecebida);
                continue;
            }

            var delta = novoTotalRecebido - item.QuantidadeRecebida;
            if (delta <= 0)
            {
                logger.LogDebug("Item {ItemId} sem delta a aplicar, pulando.", item.Id);
                continue;
            }

            // Sem teto, um digito a mais (1000 em vez de 10) virava +1000 no estoque e Recebido.
            // So vale para entrada nova: item antigo ja sobre-recebido nao pode travar os outros.
            if (novoTotalRecebido > item.Quantidade)
                throw new UseCaseValidationException(
                    $"Item {item.Id}: recebido ({novoTotalRecebido}) passa do pedido ({item.Quantidade}).");

            // Validar produto (obrigatório para criar entrada)
            if (!item.ProdutoId.HasValue)
            {
                logger.LogWarning("Item {ItemId} sem ProdutoId, pula entrada estoque", item.Id);
                item.QuantidadeRecebida = novoTotalRecebido;
                houveMudanca = true;
                continue;
            }

            // IDEMPOTENCIA (#790): refDoc inclui novoTotalRecebido, entao cada delta e
            // uma chave unica. Se uma execucao anterior falhou DEPOIS de commitar esta
            // entrada mas ANTES de persistir QuantidadeRecebida, o retry chegaria aqui
            // com a MESMA refDoc — checamos e NAO recriamos a entrada (senao dobra o
            // estoque). So garantimos o total recebido persistido e seguimos. O indice
            // unico parcial ux_mov_estoque_referencia e o backstop contra retries concorrentes.
            var refDoc = $"{command.PedidoId}:{item.Id}:r{novoTotalRecebido}";
            if (await movimentacaoRepository.ExisteReferenciaAsync(
                    command.EmpresaId, item.ProdutoId.Value, refDoc, NaturezaMovimentacaoEstoque.Compra, ct))
            {
                logger.LogInformation(
                    "Item {ItemId} (ref {Ref}) ja aplicado — idempotencia, pulando entrada e persistindo total.",
                    item.Id, refDoc);
                item.QuantidadeRecebida = novoTotalRecebido;
                houveMudanca = true;
                continue;
            }

            // Cria entrada de estoque (REUTILIZA RegistrarEntradaEstoqueUseCase)
            var entradaCmd = new RegistrarEntradaEstoqueCommand(
                EmpresaId: command.EmpresaId,
                ProdutoId: item.ProdutoId.Value,
                ProdutoVariacaoId: null,
                Quantidade: delta,
                CustoUnitario: item.CustoUnitario,
                PrecoVendaSugerido: null,
                DataEntrada: dataRecebimento,
                Natureza: NaturezaMovimentacaoEstoque.Compra,
                CodigoInterno: null,
                CodigoLote: null,
                CodigoMarketplace: null,
                VariacaoDescricao: null,
                Cor: null,
                Tamanho: null,
                FornecedorNome: pedido.Fornecedor?.Nome ?? "Desconhecido",
                Validade: null,
                Observacoes: item.Observacao,
                DescricaoAnuncio: null,
                // Mesma refDoc do check de idempotencia acima (#790).
                DocumentoReferencia: refDoc,
                DimensoesReais: null,
                InstrucoesGeracaoDescricao: null,
                LojaId: pedido.LojaId);

            var resultadoEntrada = await entradaUseCase.ExecuteAsync(entradaCmd);

            // Atualiza quantidade recebida no item — total absoluto agora.
            item.QuantidadeRecebida = novoTotalRecebido;
            houveMudanca = true;

            // Publica evento item recebido — QuantidadeRecebida no evento
            // e o DELTA aplicado nesta chamada (compativel com listeners
            // existentes que esperam "qty desta entrada", nao total).
            var eventoItem = new PedidoFornecedorItemRecebido(
                EventoId: Guid.NewGuid(),
                OcorridoEm: dataRecebimento,
                PedidoFornecedorId: command.PedidoId,
                ItemId: item.Id,
                ProdutoId: item.ProdutoId.Value,
                EmpresaId: command.EmpresaId,
                QuantidadeRecebida: delta,
                DataRecebimento: dataRecebimento);

            await PublicadorObrigatorio().PublicarAsync(eventoItem);

            itensFinal++;
        }

        // Nenhum item mudou: nao ha o que gravar. Sem isto o pedido Aberto virava RecebidoParcial
        // (com DataRecebimento) sem entrar nada no estoque, e o receber simples passava a recusa-lo.
        if (!houveMudanca)
        {
            logger.LogInformation("Pedido {PedidoId} sem nenhum item novo a receber; status mantido ({Status}).",
                command.PedidoId, pedido.Status);
            return new ProcessarRecebimentoPedidoFornecedorResult("Nenhum item novo a receber", 0);
        }

        // 3. ATUALIZAR PEDIDO — total absoluto vs pedido determina parcial/total.
        var totalPedido = itens.Sum(i => i.Quantidade);
        var totalRecebidoApos = itens.Sum(i => i.QuantidadeRecebida);
        // Por item: soma global deixaria um item sobre-recebido mascarar outro nao recebido.
        pedido.Status = itens.All(i => i.QuantidadeRecebida >= i.Quantidade)
            ? Domain.Enums.StatusPedidoFornecedor.Recebido
            : Domain.Enums.StatusPedidoFornecedor.RecebidoParcial;
        pedido.DataRecebimento = dataRecebimento;
        if (!string.IsNullOrWhiteSpace(command.Tracking))
            pedido.Tracking = command.Tracking;
        pedido.AlteradoEm = DateTime.UtcNow;
        await pedidoRepository.UpdateAsync(pedido);
        await unitOfWork.CommitAsync();

        logger.LogInformation(
            "Pedido {PedidoId} status apos recebimento: {Status} (recebido {Recebido} de {Pedido})",
            command.PedidoId, pedido.Status, totalRecebidoApos, totalPedido);

        // 4. PUBLICAR EVENTO PEDIDO RECEBIDO (apos persistencia bem-sucedida).
        var eventoPedido = new PedidoFornecedorRecebido(
            EventoId: Guid.NewGuid(),
            OcorridoEm: dataRecebimento,
            PedidoId: command.PedidoId,
            EmpresaId: command.EmpresaId,
            FornecedorId: pedido.FornecedorId,
            TotalItensRecebidos: itensFinal,
            DataRecebimento: dataRecebimento);

        await PublicadorObrigatorio().PublicarAsync(eventoPedido);

        logger.LogInformation(
            "Pedido {PedidoId} recebido com sucesso ({ItensRecebidos} itens)",
            command.PedidoId,
            itensFinal);

        return new ProcessarRecebimentoPedidoFornecedorResult(
            $"Pedido recebido: {itensFinal} itens processados",
            itensFinal);
    }
}
