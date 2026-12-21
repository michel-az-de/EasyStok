using EasyStock.Application.Ports.Output.Events;
using EasyStock.Domain.Events;
using EasyStock.Domain.Services;
using EasyStock.Domain.Specifications;
using EasyStock.Domain.ValueObjects;

namespace EasyStock.Application.UseCases.RegistrarSaidaEstoque
{
    // Record NAO-posicional de proposito (#507 / QA EZ-STK-001): o System.Text.Json so
    // desserializa um tipo com 1 construtor OU com um construtor marcado [JsonConstructor].
    // Aqui ha 3 construtores (o canonico de 6 args + 2 atalhos usados em call-sites de
    // producao e testes), entao o canonico leva [JsonConstructor] explicito. Sem isso o
    // STJ lancava NotSupportedException ao desserializar o body, antes do use case, e
    // TODA saida via HTTP retornava 500. As 3 assinaturas sao mantidas identicas — call-sites
    // inalterados. Regressao em RegistrarSaidaEstoqueCommandSerializationTests.
    public sealed record RegistrarSaidaEstoqueItemCommand
    {
        public Guid? ItemEstoqueId { get; init; }
        [Required] public Guid ProdutoId { get; init; }
        public Guid? ProdutoVariacaoId { get; init; }
        [Range(typeof(decimal), "0.001", "999999999999")] public decimal Quantidade { get; init; }
        [Range(0, double.MaxValue)] public decimal ValorVendaUnitario { get; init; }
        public string? Descricao { get; init; }

        [System.Text.Json.Serialization.JsonConstructor]
        public RegistrarSaidaEstoqueItemCommand(
            Guid? itemEstoqueId,
            Guid produtoId,
            Guid? produtoVariacaoId,
            decimal quantidade,
            decimal valorVendaUnitario,
            string? descricao)
        {
            ItemEstoqueId = itemEstoqueId;
            ProdutoId = produtoId;
            ProdutoVariacaoId = produtoVariacaoId;
            Quantidade = quantidade;
            ValorVendaUnitario = valorVendaUnitario;
            Descricao = descricao;
        }

        public RegistrarSaidaEstoqueItemCommand(
            Guid itemEstoqueId,
            decimal quantidade,
            decimal valorVendaUnitario,
            string? descricao)
            : this(itemEstoqueId, Guid.Empty, null, quantidade, valorVendaUnitario, descricao)
        {
        }

        public RegistrarSaidaEstoqueItemCommand(
            Guid produtoId,
            Guid? produtoVariacaoId,
            decimal quantidade,
            decimal valorVendaUnitario,
            string? descricao)
            : this(null, produtoId, produtoVariacaoId, quantidade, valorVendaUnitario, descricao)
        {
        }
    }

    public sealed record RegistrarSaidaEstoqueCommand(
        [property: Required] Guid EmpresaId,
        [property: Required][property: MinLength(1)] IReadOnlyCollection<RegistrarSaidaEstoqueItemCommand> Itens,
        DateTime DataVenda,
        DateTime DataSaida,
        DateTime? DataEnvio,
        string? NotaFiscal,
        NaturezaMovimentacaoEstoque Natureza,
        CanalVenda Canal,
        string? Observacoes,
        Guid? VendedorId = null,
        string? FormaPagamentoPrincipal = null,
        // #540: quando true, a saida nao trava por estoque insuficiente — a falta vira
        // descoberto auditavel no lote (sem entrada-fantasma). Usado pelo QuickSaida do
        // Estoque (operacao nao trava). Fluxos de venda cliente (mobile/storefront) deixam
        // false e seguem bloqueando oversell.
        bool PermitirDescoberto = false,
        // #2003 (estoque-07): a loja do movimento, que decide FEFO ou FIFO puro (ConfiguracaoLoja.FifoAtivo).
        // Sem ela vale a loja única da empresa.
        Guid? LojaId = null,
        // #2003 (estoque-21): documento do movimento (ex.: "producao:{lote}"); sem ele vale a NotaFiscal.
        // Fora do JSON: quem chama por HTTP não escolhe a origem da saída.
        [property: System.Text.Json.Serialization.JsonIgnore] string? DocumentoReferencia = null);

    public sealed record RegistrarSaidaEstoqueItemResult(
        Guid ItemEstoqueId,
        Guid ProdutoId,
        Guid ItemVendaId,
        Guid MovimentacaoId,
        decimal QuantidadeSaida,
        decimal QuantidadeRestante,
        string? Motivo);

    public sealed record RegistrarSaidaEstoqueResult(
        Guid VendaId,
        IReadOnlyCollection<RegistrarSaidaEstoqueItemResult> Itens,
        decimal ValorTotal);

    public class RegistrarSaidaEstoqueUseCase(
        IProdutoRepository produtoRepository,
        IItemEstoqueRepository itemEstoqueRepository,
        IVendaRepository vendaRepository,
        IItemVendaRepository itemVendaRepository,
        IMovimentacaoEstoqueRepository movimentacaoEstoqueRepository,
        IUnitOfWork unitOfWork,
        ILogger<RegistrarSaidaEstoqueUseCase> logger,
        IPublicadorEventos? publicadorEventos = null,
        EasyStock.Application.Ports.Output.ICurrentUserAccessor? currentUser = null,
        IConfiguracaoLojaRepository? configuracaoLojaRepository = null,
        ILojaRepository? lojaRepository = null,
        IUsuarioEmpresaRepository? usuarioEmpresaRepository = null)
    {
        // #306: publicador opcional na assinatura (DI o registra); se um evento precisa
        // ser publicado e ele esta null, falha explicito em vez de descartar em silencio.
        private IPublicadorEventos PublicadorObrigatorio() =>
            publicadorEventos ?? throw new InvalidOperationException(
                "IPublicadorEventos nao injetado: eventos de RegistrarSaidaEstoque seriam perdidos silenciosamente (#306).");

        private async Task<bool> TemLoteBloqueadoNoEscopoAsync(RegistrarSaidaEstoqueCommand command, RegistrarSaidaEstoqueItemCommand comandoItem)
        {
            var daLoja = EstoqueDaLoja.Pertence(command.LojaId).Compile();
            return (await itemEstoqueRepository.GetByProdutoAsync(command.EmpresaId, comandoItem.ProdutoId))
                .Any(l => l.Status is StatusItemEstoque.Bloqueado or StatusItemEstoque.Descartado
                    && l.QuantidadeAtual.Value > 0m
                    && l.ProdutoVariacaoId == comandoItem.ProdutoVariacaoId
                    && daLoja(l));
        }

        public async Task<RegistrarSaidaEstoqueResult> ExecuteAsync(RegistrarSaidaEstoqueCommand command)
        {
            UseCaseGuards.EnsureEmpresaId(command.EmpresaId);
            if (command.Itens is null || command.Itens.Count == 0) throw new VendaSemItensException(Guid.Empty);
            // #3099: loja e vendedor vêm do corpo; só valem se pertencerem à empresa do JWT.
            if (command.LojaId is { } lojaId)
            {
                var lojas = lojaRepository ?? throw new InvalidOperationException(
                    "ILojaRepository nao injetado: a loja informada nao poderia ser validada contra a empresa (#3099).");
                if (await lojas.GetByIdAsync(command.EmpresaId, lojaId) is null)
                    throw new UseCaseValidationException("A loja informada nao pertence a empresa.");
            }
            if (command.VendedorId is { } vendedorId)
            {
                var vinculos = usuarioEmpresaRepository ?? throw new InvalidOperationException(
                    "IUsuarioEmpresaRepository nao injetado: o vendedor informado nao poderia ser validado contra a empresa (#3099).");
                // Vinculo inativo (vendedor desligado, venda retroativa) continua valendo; so recusa quem nunca teve vinculo.
                if (await vinculos.GetByUsuarioEEmpresaAsync(vendedorId, command.EmpresaId) is null)
                    throw new UseCaseValidationException("O vendedor informado nao pertence a empresa.");
            }

            logger.LogInformation("Iniciando registro de sa�da de estoque. EmpresaId: {EmpresaId}, Itens: {QuantidadeItens}, Natureza: {Natureza}",
                command.EmpresaId, command.Itens.Count, command.Natureza);

            // #2003 (estoque-07): antes passava o id da EMPRESA onde o método espera o da LOJA, nunca achava a
            // configuração e o FIFO puro não tinha efeito. Agora é a loja do movimento (ou a loja única da empresa).
            var configuracao = configuracaoLojaRepository is not null
                ? await configuracaoLojaRepository.GetDaLojaAsync(command.EmpresaId, command.LojaId)
                : null;
            // FifoAtivo=true → FEFO (saída pelo lote mais próximo do vencimento).
            // FifoAtivo=false → FIFO puro (por data de entrada).
            var fefo = configuracao?.FifoAtivo ?? true;
            // #983 (D2): naturezas de baixa/descarte (Perda/Prejuizo/Vencimento) furam o
            // guard de lote vencido; as demais (Venda, Doacao, ...) seguem bloqueando.
            var permitirVencido = command.Natureza.PermiteBaixaDeLoteVencido();

            // issue 952: ERA ExecuteInTransactionAsync (com retry via IExecutionStrategy do
            // Npgsql). O racional antigo — "retry preserva o lock pessimistico (FOR UPDATE)
            // ate o commit" — e verdadeiro mas incompleto: numa falha transitoria DEPOIS do
            // SaveChanges interno (linha ~313) e ANTES do commit externo do wrapper, o retry
            // reexecuta o delegate INTEIRO no MESMO DbContext, sem ChangeTracker.Clear. Duas
            // consequencias: (a) Venda/ItemVenda/MovimentacaoEstoque desta tentativa, criadas
            // com Guid.NewGuid, continuam Added no tracker e sao inseridas de novo junto com
            // as da tentativa seguinte (venda duplicada); (b) GetByIdComLockAsync e
            // GetLotesDisponiveisParaSaidaAsync sao queries TRACKED — o identity map devolve
            // a MESMA instancia de ItemEstoque ja decrementada em memoria pela tentativa
            // anterior, e a nova tentativa decrementa de novo (uma saida de N un baixa 2N).
            // ExecuteInTransactionSemRetryAsync (issue 822, ja usado em FinalizarVendaBalcao
            // pelo mesmo motivo) desarma o retry SEM abrir mao do lock: o FOR UPDATE continua
            // valendo ate o commit, so que agora uma falha transitoria propaga ao caller
            // (rollback automatico) em vez de reexecutar o bloco nao-idempotente.
            return await unitOfWork.ExecuteInTransactionSemRetryAsync(async ct =>
            {

            var agora = DateTime.UtcNow;

            var auditoria = currentUser is null ? null : new AuditoriaContexto(
                UsuarioId: currentUser.UsuarioId == Guid.Empty ? null : currentUser.UsuarioId,
                Ip: currentUser.Ip,
                UserAgent: currentUser.UserAgent,
                DispositivoId: currentUser.DispositivoId);

            var venda = Venda.Criar(
                Guid.NewGuid(),
                command.EmpresaId,
                command.Canal,
                command.Natureza,
                command.DataVenda,
                command.DataEnvio,
                command.NotaFiscal,
                command.Observacoes,
                agora,
                vendedorId: command.VendedorId,
                formaPagamentoPrincipal: command.FormaPagamentoPrincipal);

            var itensVenda = new List<ItemVenda>();
            var movimentacoes = new List<MovimentacaoEstoque>();
            var itensResult = new List<RegistrarSaidaEstoqueItemResult>();

            foreach (var comandoItem in command.Itens)
            {
                if (comandoItem.Quantidade <= 0) throw new QuantidadeInvalidaException(comandoItem.Quantidade);

                // Aceita 0 apenas em saídas não-comerciais (Perda, Ajuste, Doacao);
                // venda real exige preço > 0 para auditoria contábil.
                var ehVendaComercial = command.Natureza == NaturezaMovimentacaoEstoque.Venda;
                if (ehVendaComercial && comandoItem.ValorVendaUnitario <= 0)
                    throw new UseCaseValidationException(
                        "Saída do tipo Venda requer ValorVendaUnitario maior que zero.");

                // Sanidade: valor absurdo (provavelmente erro de digitação) — limite
                // configurável via appsettings, default 100 milhões.
                const decimal valorMaximoSanidade = 100_000_000m;
                if (comandoItem.ValorVendaUnitario > valorMaximoSanidade)
                    throw new UseCaseValidationException(
                        $"ValorVendaUnitario excede o teto de sanidade ({valorMaximoSanidade:C}).");

                var quantidadeSolicitada = Quantidade.From(comandoItem.Quantidade);
                var valorUnitario = Dinheiro.FromDecimal(comandoItem.ValorVendaUnitario);
                var lotes = comandoItem.ItemEstoqueId.HasValue
                    ? [await ObterItemDiretoAsync(command.EmpresaId, comandoItem.ItemEstoqueId.Value)]
                    : (await itemEstoqueRepository.GetLotesDisponiveisParaSaidaAsync(command.EmpresaId, comandoItem.ProdutoId, comandoItem.ProdutoVariacaoId, fefo, permitirVencido, command.LojaId)).ToArray();

                if (lotes.Length == 0 && comandoItem.ItemEstoqueId.HasValue)
                    throw new UseCaseValidationException("Item de estoque nao encontrado ou nao esta disponivel.");

                // Só faz sentido validar "exatamente 1 lote" quando o caller passou
                // ItemEstoqueId (saída direta de um lote específico). No caminho
                // FIFO/FEFO por ProdutoId, esperamos N lotes — SingleOrDefault aqui
                // estouraria com >1 elemento e quebrava a saída automática por lotes.
                ItemEstoque? item = null;
                if (comandoItem.ItemEstoqueId.HasValue)
                {
                    if (lotes.Length != 1)
                        throw new UseCaseValidationException($"Esperado exatamente 1 item, mas encontrado {lotes.Length}.");
                    item = lotes[0];
                }

                var produtoId = comandoItem.ItemEstoqueId.HasValue
                    ? item!.ProdutoId
                    : comandoItem.ProdutoId;

                if (produtoId == Guid.Empty)
                    throw new UseCaseValidationException("ProdutoId é obrigatório para registrar a saída.");

                var produto = await produtoRepository.GetByIdAsync(produtoId)
                    ?? throw new UseCaseValidationException("Produto do item de estoque nao encontrado.");

                if (produto.EmpresaId != command.EmpresaId)
                    throw new UseCaseValidationException("O produto do item de estoque nao pertence a empresa.");

                if (!new ProdutoAtivoSpecification().EhSatisfeitaPor(produto))
                    throw new ProdutoInativoException(produto.Id);

                // #983 (D3): antes do fix, GetLotesDisponiveisParaSaidaAsync trazia vencidos
                // junto com validos e "disponivel" somava os dois, superestimando o que dava
                // pra vender (o vencido ia lancar ItemEstoqueVencidoException no loop mesmo
                // assim). O filtro agora vive no repositorio (D1): quando permitirVencido e
                // false, incluirVencidos=false ja exclui os vencidos ANTES de chegar aqui, e
                // "lotes" so contem o que realmente da pra vender nesse caminho.
                //
                // NAO refiltrar aqui por ValidadeEm: no caminho ItemEstoqueId direto (o
                // caller pediu um lote especifico, sem passar pelo filtro do repositorio),
                // isso faria "disponivel" cair a zero e trocar o ItemEstoqueVencidoException
                // informativo (lancado no loop por GarantirDisponivelParaSaida) por um
                // EstoqueInsuficienteException generico — regressao coberta pelo teste
                // Deve_falhar_quando_item_esta_vencido.
                // #3755: produto que TEM lote, mas so Bloqueado/Descartado (o repositorio os tira da lista), nao pode
                // sumir da venda em silencio com PermitirDescoberto: falha como falta de estoque. Produto sem lote
                // nenhum segue como antes. #3904: so conta o lote do mesmo escopo da consulta de saida (mesma
                // variacao, loja pela regra EstoqueDaLoja e saldo > 0); o de outra loja ou variacao, ou zerado,
                // nao barra a venda com descoberto.
                if (lotes.Length == 0 && !comandoItem.ItemEstoqueId.HasValue && quantidadeSolicitada.Value > 0m
                    && await TemLoteBloqueadoNoEscopoAsync(command, comandoItem))
                    throw new EstoqueInsuficienteException(comandoItem.ProdutoId, quantidadeSolicitada.Value, 0m);

                var disponivel = lotes.Sum(i => i.QuantidadeAtual.Value);
                // #540: com PermitirDescoberto a operacao nao trava — a falta vira descoberto
                // auditavel no ultimo lote (ver loop). Sem o flag, oversell segue barrado.
                if (!command.PermitirDescoberto && disponivel < quantidadeSolicitada.Value)
                    throw new EstoqueInsuficienteException(produto.Id, quantidadeSolicitada.Value, disponivel);

                decimal totalSaidoNoComando = 0m;
                var lotesTocados = new List<ItemEstoque>();

                // #2003 (estoque-17): a escolha dos lotes é a regra única (ConsumoDeLotes), a mesma da esteira do
                // pedido e do PWA. Lote que a linha anterior deste mesmo comando já esvaziou em memória sai da
                // conta (estoque-06): antes entrava com saldo 0 e estourava "estoque insuficiente" havendo saldo
                // em outro lote. Descoberto (#540) só na falta, no último lote que baixou.
                var plano = ConsumoDeLotes.Planejar(
                    lotes, quantidadeSolicitada.Value, command.DataSaida,
                    new RegraDeConsumo(Fefo: fefo, VencidoPorUltimo: !permitirVencido));
                plano.Aplicar(command.DataSaida, agora, permitirVencido);

                // #2373: o resíduo do arredondamento vai para o último lote, para a soma bater com o total.
                var totaisPorLote = Dinheiro.Ratear(valorUnitario.Valor, plano.Consumos.Select(c => c.Quantidade).ToList());
                var indiceLote = 0;
                foreach (var (lote, quantidadeConsumida, _) in plano.Consumos)
                {
                    var quantidadeDoLote = Quantidade.From(quantidadeConsumida);
                    var totalDoLote = totaisPorLote[indiceLote++];

                    var itemVenda = new ItemVenda
                    {
                        Id = Guid.NewGuid(),
                        VendaId = venda.Id,
                        ItemEstoqueId = lote.Id,
                        ProdutoId = lote.ProdutoId,
                        ProdutoVariacaoId = lote.ProdutoVariacaoId,
                        DescricaoSnapshot = comandoItem.Descricao?.Trim() ?? lote.DescricaoAnuncio ?? produto.DescricaoBase,
                        VariacaoSnapshot = lote.VariacaoDescricao,
                        Quantidade = quantidadeDoLote,
                        PrecoUnitario = valorUnitario,
                        PrecoTotal = totalDoLote,
                        CriadoEm = agora,
                        Produto = produto
                    };

                    var movimentacao = MovimentacaoEstoque.CriarSaida(
                        Guid.NewGuid(),
                        lote.EmpresaId,
                        lote,
                        venda.Id,
                        command.Natureza,
                        quantidadeDoLote,
                        valorUnitario,
                        command.DataSaida,
                        itemVenda.DescricaoSnapshot,
                        command.DocumentoReferencia ?? command.NotaFiscal,
                        agora,
                        auditoria);

                    itensVenda.Add(itemVenda);
                    movimentacoes.Add(movimentacao);
                    itensResult.Add(new RegistrarSaidaEstoqueItemResult(
                        lote.Id,
                        lote.ProdutoId,
                        itemVenda.Id,
                        movimentacao.Id,
                        quantidadeConsumida,
                        lote.QuantidadeAtual.Value,
                        command.Observacoes));

                    venda.AdicionarItem(itemVenda);
                    lotesTocados.Add(lote);

                    totalSaidoNoComando += quantidadeConsumida;
                }

                await AtualizarIndicadoresFifoAsync(command.EmpresaId, produto.Id, lotesTocados, totalSaidoNoComando, command.DataSaida);
            }

            if (!new VendaPossuiItensValidosSpecification().EhSatisfeitaPor(venda))
                throw new VendaSemItensException(venda.Id);

            await vendaRepository.InsertAsync(venda);
            await itemVendaRepository.InsertRangeAsync(itensVenda);
            await movimentacaoEstoqueRepository.InsertRangeAsync(movimentacoes);
            await unitOfWork.CommitAsync();

            logger.LogWarning("AUDIT: Saida de estoque registrada. VendaId: {VendaId}, EmpresaId: {EmpresaId}, ValorTotal: {ValorTotal}, Itens: {QuantidadeItens}",
                venda.Id, command.EmpresaId, venda.ValorTotal.Valor, itensResult.Count);

            // Eventos publicam DENTRO da tx — caller (Outbox) ja persiste
            // atomicamente; rollback da tx aborta o evento junto.
            var publicador = PublicadorObrigatorio();
            await publicador.PublicarAsync(new VendaRegistrada(
                Guid.NewGuid(), agora, venda.Id, venda.EmpresaId, venda.ValorTotal.Valor));
            foreach (var r in itensResult)
                await publicador.PublicarAsync(new SaidaEstoqueRegistrada(
                    Guid.NewGuid(), agora, r.ItemEstoqueId, r.ProdutoId, command.EmpresaId, r.QuantidadeSaida, r.Motivo));

            return new RegistrarSaidaEstoqueResult(venda.Id, itensResult, venda.ValorTotal.Valor);
            });
        }

        private async Task<ItemEstoque> ObterItemDiretoAsync(Guid empresaId, Guid itemEstoqueId)
        {
            // FOR UPDATE: dois usuários dando saída do mesmo lote ao mesmo
            // tempo precisam serializar via lock pessimista. Sem isso, ambos
            // leem 5, ambos validam, ambos descontam → saldo negativo.
            var item = await itemEstoqueRepository.GetByIdComLockAsync(empresaId, itemEstoqueId)
                ?? throw new UseCaseValidationException("Item de estoque nao encontrado.");

            // Garantia adicional além do filtro WHERE — repositório já filtra
            // por EmpresaId, mas defensivo aqui.
            if (item.EmpresaId != empresaId)
                throw new UseCaseValidationException("O item de estoque nao pertence a empresa.");

            return item;
        }

        private async Task AtualizarIndicadoresFifoAsync(Guid empresaId, Guid produtoId, IEnumerable<ItemEstoque> lotesTocados, decimal quantidadeSaidaAtual, DateTime dataSaida)
        {
            var inicioJanela = dataSaida.AddDays(-ItemEstoque.JanelaVelocidadeDias);
            var taxaAnterior = await movimentacaoEstoqueRepository.GetTaxaSaidaDiariaAsync(empresaId, produtoId, inicioJanela, dataSaida);
            var velocidadeAtualizada = ItemEstoque.VelocidadeAposSaida(taxaAnterior, quantidadeSaidaAtual);

            // Atualiza velocidade em memória e persiste em batch (1 round-trip)
            // em vez de UpdateAsync individual por lote.
            var lotesList = lotesTocados as IList<ItemEstoque> ?? lotesTocados.ToList();
            if (lotesList.Count == 0) return;

            foreach (var lote in lotesList)
            {
                lote.AtualizarVelocidadeSaida(velocidadeAtualizada, dataSaida);
            }

            await itemEstoqueRepository.UpdateRangeAsync(lotesList);
        }
    }
}
