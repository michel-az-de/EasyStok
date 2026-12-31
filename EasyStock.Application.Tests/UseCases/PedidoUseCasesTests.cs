using EasyStock.Application.Tests.Helpers;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Pagamentos;
using EasyStock.Application.Ports.Output.Integration;
using EasyStock.Application.Ports.Output.Atendimento;
using EasyStock.Application.Tests.Services.Pedidos;
using EasyStock.Domain.Entities.Pagamentos;
using EasyStock.Domain.Enums.Pagamentos;
using EasyStock.Application.Services;
using EasyStock.Application.UseCases.AdicionarItemPedido;
using EasyStock.Application.UseCases.CancelarPedido;
using EasyStock.Application.UseCases.CriarPedido;
using EasyStock.Application.UseCases.RegistrarPagamentoPedido;
using EasyStock.Application.UseCases.Pedidos;
using EasyStock.Application.UseCases.RemoverItemPedido;
using EasyStock.Domain.ValueObjects;
using Microsoft.Extensions.Logging;

namespace EasyStock.Application.Tests.UseCases;

/// <summary>
/// Cobertura para o ciclo de pedidos (Onda P2): CriarPedido,
/// CancelarPedido, RegistrarPagamentoPedido. Fluxo critico cliente→venda
/// com auditoria via PedidoEvento.
/// </summary>
public class PedidoUseCasesTests
{
    private readonly IPedidoRepository _pedidoRepo = Substitute.For<IPedidoRepository>();
    private readonly IClienteRepository _clienteRepo = Substitute.For<IClienteRepository>();
    private readonly IProdutoRepository _produtoRepo = Substitute.For<IProdutoRepository>();
    private readonly IItemEstoqueRepository _itemEstoqueRepo = Substitute.For<IItemEstoqueRepository>();
    private readonly IMovimentacaoEstoqueRepository _movRepo = Substitute.For<IMovimentacaoEstoqueRepository>();
    private readonly IUnitOfWork _uow = Substitute.For<IUnitOfWork>();
    private readonly IContaReceberRepository _contaReceberRepo = Substitute.For<IContaReceberRepository>();
    private readonly ICobrancaPedidoRepository _cobrancaRepo = Substitute.For<ICobrancaPedidoRepository>();
    private readonly IPublicadorEventoIntegracao _publicador = Substitute.For<IPublicadorEventoIntegracao>();
    private readonly IOperacaoEventPublisher _operacaoEventos = Substitute.For<IOperacaoEventPublisher>();
    private readonly EasyStock.Application.Ports.Output.Persistence.Storefront.IVagaOcupadaRepository _vagaRepo =
        Substitute.For<EasyStock.Application.Ports.Output.Persistence.Storefront.IVagaOcupadaRepository>();

    public PedidoUseCasesTests()
    {
        // issue 951: RegistrarPagamentoPedidoUseCase passou a rodar dentro de
        // uow.ExecuteInTransactionSemRetryAsync (flush isolado da abertura automática de
        // caixa). NSubstitute não invoca o lambda de um método genérico não configurado —
        // sem isto o corpo da transação nunca roda e os asserts de TotalPago/evento ficam
        // falso-negativos (mesmo pitfall documentado em EasyStock.TestHelpers.FakeUnitOfWork).
        _uow.ExecuteInTransactionSemRetryAsync(Arg.Any<Func<CancellationToken, Task<PedidoResult>>>(), Arg.Any<CancellationToken>())
            .Returns(ci => ci.Arg<Func<CancellationToken, Task<PedidoResult>>>()(ci.Arg<CancellationToken>()));
    }

    // Service real com repos de estoque mockados (sealed -> não mockável direto);
    // permite asserir movimentações de estoque emitidas pelos use cases (#939).
    private PedidoEstoqueIntegrationService EstoqueSvc() => new(
        _itemEstoqueRepo, _movRepo,
        Substitute.For<EasyStock.Application.Ports.Output.Integration.IPublicadorEventoIntegracao>(),
        Microsoft.Extensions.Options.Options.Create(new PedidoEstoqueOptions()),
        Substitute.For<ILogger<PedidoEstoqueIntegrationService>>());

    private CriarPedidoUseCase CriarPedidoUC() => new(_pedidoRepo, _clienteRepo, _produtoRepo, _uow,
        Substitute.For<ILogger<CriarPedidoUseCase>>(), new EasyStock.Application.Services.Pedidos.CalculadoraInicioPrevistoPedido(Substitute.For<EasyStock.Application.Ports.Output.Persistence.IPrazoPreparoPedidoQueries>()), EnderecoEntregaPedidoTeste.Criar(),
        Substitute.For<EasyStock.Application.Ports.Output.Persistence.ILojaRepository>());
    private CancelarPedidoUseCase CancelarUC() => new(_pedidoRepo, EstoqueSvc(),
        new EasyStock.Application.Services.Pedidos.EfeitosCancelamentoPedido(_contaReceberRepo, _vagaRepo,
            Substitute.For<ILogger<EasyStock.Application.Services.Pedidos.EfeitosCancelamentoPedido>>(), SaldoComBaixaDaConta.SemEstorno(contas: _contaReceberRepo)),
        _uow, Substitute.For<ILogger<CancelarPedidoUseCase>>(), _cobrancaRepo, _publicador, _operacaoEventos, SaldoComBaixaDaConta.SemEstorno(_pedidoRepo));
    private RegistrarPagamentoPedidoUseCase PagamentoUC() => new(_pedidoRepo, _uow,
        Substitute.For<ILogger<RegistrarPagamentoPedidoUseCase>>(), new EasyStock.Application.Services.Pedidos.CalculadoraInicioPrevistoPedido(Substitute.For<EasyStock.Application.Ports.Output.Persistence.IPrazoPreparoPedidoQueries>()), QuitacaoPedidoTeste.Criar(_pedidoRepo), SaldoComBaixaDaConta.SemEstorno(_pedidoRepo),
        Substitute.For<ICaixaRepository>());
    private AdicionarItemPedidoUseCase AdicionarItemUC() => new(_pedidoRepo, _produtoRepo, EstoqueSvc(), _uow,
        Substitute.For<ILogger<AdicionarItemPedidoUseCase>>());
    private RemoverItemPedidoUseCase RemoverItemUC() => new(_pedidoRepo, EstoqueSvc(), _uow,
        Substitute.For<ILogger<RemoverItemPedidoUseCase>>(), SaldoComBaixaDaConta.SemEstorno(_pedidoRepo));

    private static Produto ProdutoComStatus(Guid empresaId, Guid id, StatusProduto status) => new()
    {
        Id = id, EmpresaId = empresaId, Nome = "Produto X", CategoriaId = Guid.NewGuid(),
        Status = status, CriadoEm = DateTime.UtcNow, AlteradoEm = DateTime.UtcNow
    };

    // ════════════════════════════════════════════════════════════════════
    // BUG-03 (QA v1.10 #674, refs #561): produto inativo / preco zero em pedido
    // ════════════════════════════════════════════════════════════════════

    [Fact] // Characterization: R$0 JA era bloqueado em master fresco -> achado do QA era dado stale.
    public async Task AdicionarItem_DeveBloquear_QuandoPrecoZero()
    {
        var empresaId = Guid.NewGuid();
        var cmd = new AdicionarItemPedidoCommand(empresaId, Guid.NewGuid(), "ADEFV", 1, 0m);
        var act = () => AdicionarItemUC().ExecuteAsync(cmd);
        await act.Should().ThrowAsync<UseCaseValidationException>().WithMessage("*maior que zero*");
    }

    [Fact] // Guarda nova: produto inativo nao entra no pedido pela via de adicao de item.
    public async Task AdicionarItem_DeveBloquear_QuandoProdutoInativo()
    {
        var empresaId = Guid.NewGuid();
        var produtoId = Guid.NewGuid();
        _produtoRepo.GetByIdAsync(empresaId, produtoId)
            .Returns(ProdutoComStatus(empresaId, produtoId, StatusProduto.Inativo));

        var cmd = new AdicionarItemPedidoCommand(empresaId, Guid.NewGuid(), "ADEFV", 1, 10m, ProdutoId: produtoId);
        var act = () => AdicionarItemUC().ExecuteAsync(cmd);

        await act.Should().ThrowAsync<UseCaseValidationException>().WithMessage("*inativo*");
    }

    [Fact] // Produto ativo segue permitido (nao quebra o caminho feliz).
    public async Task AdicionarItem_DevePermitir_QuandoProdutoAtivo_PassaDaGuardaDeStatus()
    {
        var empresaId = Guid.NewGuid();
        var produtoId = Guid.NewGuid();
        _produtoRepo.GetByIdAsync(empresaId, produtoId)
            .Returns(ProdutoComStatus(empresaId, produtoId, StatusProduto.Ativo));
        // Pedido inexistente -> use case retorna null (sem lancar). Prova que a guarda de status
        // NAO barrou um produto ativo (a barreira aqui passa a ser o pedido, nao o status).
        _pedidoRepo.GetByIdWithDetailsAsync(empresaId, Arg.Any<Guid>()).Returns((Pedido?)null);

        var cmd = new AdicionarItemPedidoCommand(empresaId, Guid.NewGuid(), "Item ativo", 1, 10m, ProdutoId: produtoId);
        var result = await AdicionarItemUC().ExecuteAsync(cmd);

        result.Should().BeNull();
    }

    // ════════════════════════════════════════════════════════════════════
    // #939: mutação de itens em pedido já com estoque descontado ('pronto')
    // ════════════════════════════════════════════════════════════════════

    [Fact] // Adicionar item a pedido 'pronto' (estoque já descontado) deve baixar o item novo.
    public async Task AdicionarItem_EmPedidoPronto_BaixaEstoqueDoItemNovo()
    {
        var empresaId = Guid.NewGuid();
        var lojaId = Guid.NewGuid();
        var produtoId = Guid.NewGuid();
        _produtoRepo.GetByIdAsync(empresaId, produtoId)
            .Returns(ProdutoComStatus(empresaId, produtoId, StatusProduto.Ativo));

        var pedido = Pedido.Criar(empresaId, cliente: null, lojaId, "web");
        pedido.Status = "pronto";
        _pedidoRepo.GetByIdWithDetailsAsync(empresaId, pedido.Id).Returns(pedido);
        _itemEstoqueRepo.GetByProdutoAsync(empresaId, produtoId).Returns(new[]
        {
            new ItemEstoque { Id = Guid.NewGuid(), EmpresaId = empresaId, LojaId = lojaId,
                ProdutoId = produtoId, QuantidadeAtual = Quantidade.From(10) }
        });

        var cmd = new AdicionarItemPedidoCommand(empresaId, pedido.Id, "Novo", 3, 10m, ProdutoId: produtoId);
        await AdicionarItemUC().ExecuteAsync(cmd);

        await _movRepo.Received(1).InsertAsync(Arg.Is<MovimentacaoEstoque>(
            m => m.Natureza == NaturezaMovimentacaoEstoque.Venda && m.ProdutoId == produtoId));
        await _uow.Received(1).CommitAsync();
    }

    [Fact] // Adicionar item a pedido 'aguardando' (estoque ainda não descontado) NÃO baixa estoque.
    public async Task AdicionarItem_EmPedidoAguardando_NaoBaixaEstoque()
    {
        var empresaId = Guid.NewGuid();
        var produtoId = Guid.NewGuid();
        _produtoRepo.GetByIdAsync(empresaId, produtoId)
            .Returns(ProdutoComStatus(empresaId, produtoId, StatusProduto.Ativo));

        var pedido = Pedido.Criar(empresaId, cliente: null, Guid.NewGuid(), "web"); // 'aguardando'
        _pedidoRepo.GetByIdWithDetailsAsync(empresaId, pedido.Id).Returns(pedido);

        var cmd = new AdicionarItemPedidoCommand(empresaId, pedido.Id, "Novo", 3, 10m, ProdutoId: produtoId);
        await AdicionarItemUC().ExecuteAsync(cmd);

        await _movRepo.DidNotReceive().InsertAsync(Arg.Any<MovimentacaoEstoque>());
    }

    [Fact] // Remover item de pedido 'pronto' (estoque já descontado) deve estornar o item removido.
    public async Task RemoverItem_EmPedidoPronto_EstornaEstoqueDoItem()
    {
        var empresaId = Guid.NewGuid();
        var lojaId = Guid.NewGuid();
        var produtoId = Guid.NewGuid();

        var pedido = Pedido.Criar(empresaId, cliente: null, lojaId, "web");
        pedido.Status = "pronto";
        var item = new PedidoItem { Id = Guid.NewGuid(), PedidoId = pedido.Id, ProdutoId = produtoId,
            Nome = "X", Quantidade = 2, PrecoUnitario = 10m };
        pedido.Itens.Add(item);
        _pedidoRepo.GetByIdWithDetailsAsync(empresaId, pedido.Id).Returns(pedido);

        // Houve saída (Venda) anterior por este pedido+item (desconto na entrada em 'pronto').
        _movRepo.ExisteReferenciaAsync(empresaId, produtoId, $"{pedido.Id}:{item.Id}",
            NaturezaMovimentacaoEstoque.Venda, Arg.Any<CancellationToken>()).Returns(true);
        _itemEstoqueRepo.GetByProdutoAsync(empresaId, produtoId).Returns(new[]
        {
            new ItemEstoque { Id = Guid.NewGuid(), EmpresaId = empresaId, LojaId = lojaId,
                ProdutoId = produtoId, QuantidadeAtual = Quantidade.From(0) }
        });

        await RemoverItemUC().ExecuteAsync(new RemoverItemPedidoCommand(empresaId, pedido.Id, item.Id));

        await _movRepo.Received(1).InsertAsync(Arg.Is<MovimentacaoEstoque>(
            m => m.Natureza == NaturezaMovimentacaoEstoque.Estorno && m.ProdutoId == produtoId));
        pedido.Itens.Should().NotContain(item);
        await _uow.Received(1).CommitAsync();
    }

    [Fact] // Remover item de pedido 'aguardando' (estoque não descontado) NÃO estorna.
    public async Task RemoverItem_EmPedidoAguardando_NaoEstornaEstoque()
    {
        var empresaId = Guid.NewGuid();
        var produtoId = Guid.NewGuid();
        var pedido = Pedido.Criar(empresaId, cliente: null, Guid.NewGuid(), "web"); // 'aguardando'
        var item = new PedidoItem { Id = Guid.NewGuid(), PedidoId = pedido.Id, ProdutoId = produtoId,
            Nome = "X", Quantidade = 2, PrecoUnitario = 10m };
        pedido.Itens.Add(item);
        _pedidoRepo.GetByIdWithDetailsAsync(empresaId, pedido.Id).Returns(pedido);

        await RemoverItemUC().ExecuteAsync(new RemoverItemPedidoCommand(empresaId, pedido.Id, item.Id));

        await _movRepo.DidNotReceive().InsertAsync(Arg.Any<MovimentacaoEstoque>());
        pedido.Itens.Should().NotContain(item);
    }

    [Fact] // Guarda nova: criacao de pedido com item de produto inativo e bloqueada.
    public async Task CriarPedido_DeveBloquear_QuandoProdutoInativo()
    {
        var empresaId = Guid.NewGuid();
        var produtoId = Guid.NewGuid();
        _produtoRepo.GetByIdAsync(empresaId, produtoId)
            .Returns(ProdutoComStatus(empresaId, produtoId, StatusProduto.Inativo));

        var act = () => CriarPedidoUC().ExecuteAsync(new CriarPedidoCommand(empresaId,
            Itens: new[] { new CriarPedidoItemInput("ADEFV", 1, 10, ProdutoId: produtoId) }));

        await act.Should().ThrowAsync<UseCaseValidationException>().WithMessage("*inativo*");
        await _pedidoRepo.DidNotReceive().AddAsync(Arg.Any<Pedido>());
    }

    private static Cliente CriarCliente(Guid empresaId, string nome = "Maria") => new()
    {
        Id = Guid.NewGuid(), EmpresaId = empresaId, Nome = nome,
        Telefone = "11999990000", Apt = "12B",
        Ativo = true, CriadoEm = DateTime.UtcNow
    };

    // ════════════════════════════════════════════════════════════════════
    // CriarPedido
    // ════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task CriarPedido_DeveLancarValidation_QuandoEmpresaIdVazio()
    {
        var act = () => CriarPedidoUC().ExecuteAsync(new CriarPedidoCommand(Guid.Empty));
        await act.Should().ThrowAsync<UseCaseValidationException>();
    }

    [Theory]
    [InlineData(0, "Pão", 5)]      // qty 0
    [InlineData(-1, "Pão", 5)]     // qty negativa
    public async Task CriarPedido_DeveLancarValidation_QuandoItemTemQuantidadeMenorOuIgualZero(
        decimal qty, string nome, decimal preco)
    {
        var empresaId = Guid.NewGuid();
        var act = () => CriarPedidoUC().ExecuteAsync(new CriarPedidoCommand(empresaId,
            Itens: new[] { new CriarPedidoItemInput(nome, qty, preco) }));

        await act.Should().ThrowAsync<UseCaseValidationException>();
        await _pedidoRepo.DidNotReceive().AddAsync(Arg.Any<Pedido>());
    }

    [Fact]
    public async Task CriarPedido_DeveLancarValidation_QuandoItemSemNome()
    {
        var act = () => CriarPedidoUC().ExecuteAsync(new CriarPedidoCommand(Guid.NewGuid(),
            Itens: new[] { new CriarPedidoItemInput("  ", 1, 10) }));

        await act.Should().ThrowAsync<UseCaseValidationException>();
    }

    [Fact]
    public async Task CriarPedido_DeveLancarValidation_QuandoItemTemPrecoNegativo()
    {
        var act = () => CriarPedidoUC().ExecuteAsync(new CriarPedidoCommand(Guid.NewGuid(),
            Itens: new[] { new CriarPedidoItemInput("Item", 1, -5) }));

        await act.Should().ThrowAsync<UseCaseValidationException>();
    }

    [Fact]
    public async Task CriarPedido_DeveLancarValidation_QuandoClienteNaoEncontrado()
    {
        var empresaId = Guid.NewGuid();
        var clienteId = Guid.NewGuid();
        _clienteRepo.GetByIdAsync(empresaId, clienteId).Returns((Cliente?)null);

        var act = () => CriarPedidoUC().ExecuteAsync(new CriarPedidoCommand(empresaId,
            ClienteId: clienteId));

        await act.Should().ThrowAsync<UseCaseValidationException>()
            .WithMessage("*não encontrado nesta empresa*");
    }

    [Fact]
    public async Task CriarPedido_DeveBloquearProdutoCrossTenant()
    {
        var empresaId = Guid.NewGuid();
        var produtoId = Guid.NewGuid();
        // Produto de outra empresa: GetByIdAsync(empresaId, produtoId) retorna null
        _produtoRepo.GetByIdAsync(empresaId, produtoId).Returns((Produto?)null);

        var act = () => CriarPedidoUC().ExecuteAsync(new CriarPedidoCommand(empresaId,
            Itens: new[] { new CriarPedidoItemInput("Item alheio", 1, 10, ProdutoId: produtoId) }));

        await act.Should().ThrowAsync<UseCaseValidationException>()
            .WithMessage("*não pertence a esta empresa*");
        await _pedidoRepo.DidNotReceive().AddAsync(Arg.Any<Pedido>());
    }

    [Fact]
    public async Task CriarPedido_DeveCriarPedidoComSnapshotDoCliente_EAtualizarMetricas()
    {
        var empresaId = Guid.NewGuid();
        var cliente = CriarCliente(empresaId, "Joao");
        cliente.OrderCount = 2;
        var ordemAnterior = cliente.OrderCount;
        _clienteRepo.GetByIdAsync(empresaId, cliente.Id).Returns(cliente);

        Pedido? capturado = null;
        await _pedidoRepo.AddAsync(Arg.Do<Pedido>(p => capturado = p));

        var result = await CriarPedidoUC().ExecuteAsync(new CriarPedidoCommand(empresaId,
            ClienteId: cliente.Id,
            Itens: new[]
            {
                new CriarPedidoItemInput("Pão", 2, 5),
                new CriarPedidoItemInput("Bolo", 1, 30)
            },
            CriadoPorUserId: Guid.NewGuid(), CriadoPorNome: "Operador"));

        capturado.Should().NotBeNull();
        capturado!.ClienteId.Should().Be(cliente.Id);
        capturado.ClienteNome.Should().Be("Joao");
        capturado.ClienteTelefone.Should().Be(cliente.Telefone);
        capturado.ClienteApt.Should().Be(cliente.Apt);
        capturado.Itens.Should().HaveCount(2);
        capturado.Total.Should().Be(Dinheiro.FromDecimal(40m)); // 2*5 + 1*30
        capturado.Status.Should().Be("aguardando");
        capturado.Eventos.Should().ContainSingle(e => e.Tipo == "criado");

        // Metricas do cliente atualizadas
        cliente.OrderCount.Should().Be(ordemAnterior + 1);
        cliente.LastOrderAt.Should().NotBeNull();
        await _clienteRepo.Received(1).UpdateAsync(cliente);
        await _uow.Received(1).CommitAsync();
        result.Total.Should().Be(40m);
    }

    [Fact]
    public async Task CriarPedido_DeveCriarPedidoBalcao_QuandoSemClienteId()
    {
        var empresaId = Guid.NewGuid();
        Pedido? capturado = null;
        await _pedidoRepo.AddAsync(Arg.Do<Pedido>(p => capturado = p));

        await CriarPedidoUC().ExecuteAsync(new CriarPedidoCommand(empresaId,
            ClienteNomeAdHoc: "Walk-in", ClienteTelefoneAdHoc: "11000000000",
            Itens: new[] { new CriarPedidoItemInput("Café", 1, 8) }));

        capturado.Should().NotBeNull();
        capturado!.ClienteId.Should().BeNull();
        capturado.ClienteNome.Should().Be("Walk-in");
        capturado.Total.Should().Be(Dinheiro.FromDecimal(8m));
        // Sem cliente, não toca métrica
        await _clienteRepo.DidNotReceive().UpdateAsync(Arg.Any<Cliente>());
    }

    // ════════════════════════════════════════════════════════════════════
    // CriarPedido — Agendamento (F5)
    // ════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task CriarPedido_DevePersistirSemAgendamento_QuandoAgendadoParaEmNulo()
    {
        var empresaId = Guid.NewGuid();
        Pedido? capturado = null;
        await _pedidoRepo.AddAsync(Arg.Do<Pedido>(p => capturado = p));

        await CriarPedidoUC().ExecuteAsync(new CriarPedidoCommand(empresaId,
            ClienteNomeAdHoc: "Teste",
            Itens: new[] { new CriarPedidoItemInput("Pão", 1, 5) }));

        capturado.Should().NotBeNull();
        capturado!.AgendadoParaEm.Should().BeNull();
    }

    [Fact]
    public async Task CriarPedido_DevePersistirAgendamento_QuandoAgendadoParaEmFuturo()
    {
        var empresaId = Guid.NewGuid();
        var dataFutura = DateTime.UtcNow.AddHours(2);
        Pedido? capturado = null;
        await _pedidoRepo.AddAsync(Arg.Do<Pedido>(p => capturado = p));

        var result = await CriarPedidoUC().ExecuteAsync(new CriarPedidoCommand(empresaId,
            ClienteNomeAdHoc: "Teste",
            Itens: new[] { new CriarPedidoItemInput("Bolo", 1, 30) },
            AgendadoParaEm: dataFutura));

        capturado.Should().NotBeNull();
        capturado!.AgendadoParaEm.Should().Be(dataFutura);
        result.AgendadoParaEm.Should().Be(dataFutura);
    }

    [Fact]
    public async Task CriarPedido_DeveLancarValidation_QuandoAgendadoParaEmNoPassado()
    {
        var empresaId = Guid.NewGuid();
        var dataPassada = DateTime.UtcNow.AddMinutes(-10);

        var act = () => CriarPedidoUC().ExecuteAsync(new CriarPedidoCommand(empresaId,
            ClienteNomeAdHoc: "Teste",
            Itens: new[] { new CriarPedidoItemInput("Café", 1, 8) },
            AgendadoParaEm: dataPassada));

        await act.Should().ThrowAsync<UseCaseValidationException>()
            .WithMessage("*futuro*");
        await _pedidoRepo.DidNotReceive().AddAsync(Arg.Any<Pedido>());
    }

    // ════════════════════════════════════════════════════════════════════
    // CancelarPedido
    // ════════════════════════════════════════════════════════════════════

    [Theory]
    [InlineData(NivelAcesso.Operador, 0, true)]
    [InlineData(NivelAcesso.Operador, 10, false)]
    [InlineData(NivelAcesso.Operador, 100, false)]
    [InlineData(NivelAcesso.Gerente, 10, true)]
    [InlineData(NivelAcesso.Admin, 100, true)]
    public async Task CancelarPedido_RespeitaDecisaoD304(NivelAcesso nivel, decimal recebido, bool permitido)
    {
        var pedido = Pedido.Criar(Guid.NewGuid());
        pedido.Total = Dinheiro.FromDecimal(100m);
        if (recebido > 0) pedido.Pagamentos.Add(new PedidoPagamento { Valor = recebido, Metodo = "dinheiro" });
        _pedidoRepo.GetByIdWithDetailsAsync(pedido.EmpresaId, pedido.Id).Returns(pedido);
        var comando = new CancelarPedidoCommand(pedido.EmpresaId, pedido.Id, Motivo: "Cliente desistiu", NivelSolicitante: nivel);

        if (permitido)
        {
            var resultado = await CancelarUC().ExecuteAsync(comando);
            resultado!.Status.Should().Be("cancelado");
            pedido.TotalPago.Should().Be(recebido, "cancelamento não simula devolução financeira");
        }
        else
        {
            await FluentActions.Invoking(() => CancelarUC().ExecuteAsync(comando))
                .Should().ThrowAsync<UnauthorizedAccessException>();
            pedido.Status.Should().Be("aguardando");
            await _uow.DidNotReceive().CommitAsync();
            await _vagaRepo.DidNotReceiveWithAnyArgs().LiberarPorPedidoAsync(default, default, default!, default);
        }
        await _pedidoRepo.Received(1).TravarAsync(pedido.EmpresaId, pedido.Id, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CancelarPedido_NaoAlteraPedidoDeOutraEmpresaMesmoSeRepoDevolver()
    {
        var pedido = Pedido.Criar(Guid.NewGuid());
        var empresaSolicitante = Guid.NewGuid();
        _pedidoRepo.GetByIdWithDetailsAsync(empresaSolicitante, pedido.Id).Returns(pedido);

        var resultado = await CancelarUC().ExecuteAsync(new CancelarPedidoCommand(empresaSolicitante, pedido.Id));

        resultado.Should().BeNull();
        pedido.Status.Should().Be("aguardando");
        await _uow.DidNotReceive().CommitAsync();
    }

    [Fact]
    public async Task CancelarPedido_CancelaCobrancaPendenteEPublicaAposCommitUmaVez()
    {
        var pedido = Pedido.Criar(Guid.NewGuid());
        var cobranca = CobrancaPedido.CriarNaEntrega(pedido.EmpresaId, pedido.Id, 10m, DateTime.UtcNow);
        _pedidoRepo.GetByIdWithDetailsAsync(pedido.EmpresaId, pedido.Id).Returns(pedido);
        _cobrancaRepo.ListarDoPedidoAsync(pedido.EmpresaId, pedido.Id, Arg.Any<CancellationToken>()).Returns([cobranca]);
        var ordem = new List<string>();
        _uow.CommitAsync().Returns(_ => { ordem.Add("commit"); return Task.FromResult(1); });
        _operacaoEventos.PublicarAsync(Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<object>(), Arg.Any<CancellationToken>())
            .Returns(_ => { ordem.Add("evento"); return Task.CompletedTask; });
        var comando = new CancelarPedidoCommand(pedido.EmpresaId, pedido.Id, Motivo: "Desistência");

        await CancelarUC().ExecuteAsync(comando);
        await CancelarUC().ExecuteAsync(comando);

        cobranca.Status.Should().Be(StatusCobrancaPedido.Cancelada);
        ordem.Should().Equal("commit", "evento");
        _publicador.ReceivedCalls().Should().ContainSingle();
    }

    [Fact]
    public async Task CancelarPedido_CommitFalhoNaoPublicaAtualizacaoNaTela()
    {
        var pedido = Pedido.Criar(Guid.NewGuid());
        _pedidoRepo.GetByIdWithDetailsAsync(pedido.EmpresaId, pedido.Id).Returns(pedido);
        _uow.CommitAsync().Returns<int>(_ => throw new InvalidOperationException("Banco indisponível"));

        await FluentActions.Invoking(() => CancelarUC().ExecuteAsync(new CancelarPedidoCommand(pedido.EmpresaId, pedido.Id)))
            .Should().ThrowAsync<InvalidOperationException>();

        _operacaoEventos.ReceivedCalls().Should().BeEmpty();
    }

    [Fact]
    public async Task CancelarPedido_DeveRetornarNull_QuandoNaoEncontrado()
    {
        var empresaId = Guid.NewGuid();
        var pedidoId = Guid.NewGuid();
        _pedidoRepo.GetByIdWithDetailsAsync(empresaId, pedidoId).Returns((Pedido?)null);

        var result = await CancelarUC().ExecuteAsync(new CancelarPedidoCommand(empresaId, pedidoId));

        result.Should().BeNull();
        await _uow.DidNotReceive().CommitAsync();
    }

    [Fact]
    public async Task CancelarPedido_LiberaVagaDaJanela()
    {
        // #1506: cancelar pelo console deixava a vaga ocupada e a janela "esgotada" no site.
        var empresaId = Guid.NewGuid();
        var pedido = Pedido.Criar(empresaId);
        _pedidoRepo.GetByIdWithDetailsAsync(empresaId, pedido.Id).Returns(pedido);

        await CancelarUC().ExecuteAsync(new CancelarPedidoCommand(empresaId, pedido.Id, Motivo: "cliente desistiu"));

        await _vagaRepo.Received(1).LiberarPorPedidoAsync(Arg.Any<Guid>(), pedido.Id,
            Arg.Is<string>(m => m.Contains("cliente desistiu")), Arg.Any<CancellationToken>());
        await _uow.Received(1).CommitAsync();
    }

    [Fact]
    public async Task CancelarPedido_DeveSerIdempotente_QuandoJaCancelado()
    {
        var empresaId = Guid.NewGuid();
        var pedido = Pedido.Criar(empresaId);
        pedido.Cancelar();
        var canceladoEmOriginal = pedido.CanceladoEm;
        _pedidoRepo.GetByIdWithDetailsAsync(empresaId, pedido.Id).Returns(pedido);

        var result = await CancelarUC().ExecuteAsync(
            new CancelarPedidoCommand(empresaId, pedido.Id, Motivo: "tentativa nova"));

        result.Should().NotBeNull();
        pedido.CanceladoEm.Should().Be(canceladoEmOriginal); // não sobrescreve
        await _pedidoRepo.DidNotReceive().AddEventoAsync(Arg.Any<PedidoEvento>());
        await _pedidoRepo.DidNotReceive().UpdateAsync(Arg.Any<Pedido>());
        await _uow.DidNotReceive().CommitAsync();
    }

    [Fact] // S12: SaiuParaEntrega esta em ComEstoqueDescontado, cancelar devolve o estoque.
    public async Task CancelarPedido_EmSaiuParaEntrega_DevolveEstoque()
    {
        var empresaId = Guid.NewGuid();
        var lojaId = Guid.NewGuid();
        var produtoId = Guid.NewGuid();

        var pedido = Pedido.Criar(empresaId, cliente: null, lojaId, "web");
        pedido.Status = "saiu_para_entrega";
        var item = new PedidoItem { Id = Guid.NewGuid(), PedidoId = pedido.Id, ProdutoId = produtoId,
            Nome = "X", Quantidade = 2, PrecoUnitario = 10m };
        pedido.Itens.Add(item);
        _pedidoRepo.GetByIdWithDetailsAsync(empresaId, pedido.Id).Returns(pedido);

        _movRepo.ExisteReferenciaAsync(empresaId, produtoId, $"{pedido.Id}:{item.Id}",
            NaturezaMovimentacaoEstoque.Venda, Arg.Any<CancellationToken>()).Returns(true);
        _itemEstoqueRepo.GetByProdutoAsync(empresaId, produtoId).Returns(new[]
        {
            new ItemEstoque { Id = Guid.NewGuid(), EmpresaId = empresaId, LojaId = lojaId,
                ProdutoId = produtoId, QuantidadeAtual = Quantidade.From(0) }
        });

        await CancelarUC().ExecuteAsync(new CancelarPedidoCommand(empresaId, pedido.Id));

        await _movRepo.Received(1).InsertAsync(Arg.Is<MovimentacaoEstoque>(
            m => m.Natureza == NaturezaMovimentacaoEstoque.Estorno && m.ProdutoId == produtoId));
        pedido.Status.Should().Be("cancelado");
    }

    [Fact]
    public async Task CancelarPedido_DeveRegistrarEventoEAtualizar_QuandoSucesso()
    {
        var empresaId = Guid.NewGuid();
        var pedido = Pedido.Criar(empresaId);
        _pedidoRepo.GetByIdWithDetailsAsync(empresaId, pedido.Id).Returns(pedido);

        PedidoEvento? evento = null;
        await _pedidoRepo.AddEventoAsync(Arg.Do<PedidoEvento>(e => evento = e));

        var result = await CancelarUC().ExecuteAsync(new CancelarPedidoCommand(empresaId, pedido.Id,
            Motivo: "cliente desistiu",
            UsuarioId: Guid.NewGuid(), UsuarioNome: "Op"));

        result.Should().NotBeNull();
        pedido.Status.Should().Be("cancelado");
        pedido.CanceladoEm.Should().NotBeNull();
        evento.Should().NotBeNull();
        evento!.Tipo.Should().Be("cancelado");
        evento.StatusAntigo.Should().Be("aguardando");
        evento.StatusNovo.Should().Be("cancelado");
        evento.Detalhes.Should().Be("cliente desistiu");
        await _pedidoRepo.Received(1).UpdateAsync(pedido);
        await _uow.Received(1).CommitAsync();
    }

    // ════════════════════════════════════════════════════════════════════
    // RegistrarPagamentoPedido
    // ════════════════════════════════════════════════════════════════════

    [Theory]
    [InlineData(0)]
    [InlineData(-50)]
    public async Task RegistrarPagamento_DeveLancarValidation_QuandoValorMenorOuIgualZero(decimal valor)
    {
        var act = () => PagamentoUC().ExecuteAsync(
            new RegistrarPagamentoPedidoCommand(Guid.NewGuid(), Guid.NewGuid(), "pix", valor));

        await act.Should().ThrowAsync<UseCaseValidationException>()
            .WithMessage("*maior que zero*");
    }

    [Theory]
    [InlineData("ouro")]
    [InlineData("")]
    [InlineData("bitcoin")]
    public async Task RegistrarPagamento_DeveLancarValidation_QuandoMetodoInvalido(string metodo)
    {
        var act = () => PagamentoUC().ExecuteAsync(
            new RegistrarPagamentoPedidoCommand(Guid.NewGuid(), Guid.NewGuid(), metodo, 50m));

        await act.Should().ThrowAsync<UseCaseValidationException>()
            .WithMessage("*Método inválido*");
    }

    [Fact]
    public async Task RegistrarPagamento_DeveRetornarNull_QuandoPedidoNaoEncontrado()
    {
        var empresaId = Guid.NewGuid();
        var pedidoId = Guid.NewGuid();
        _pedidoRepo.GetByIdWithDetailsAsync(empresaId, pedidoId).Returns((Pedido?)null);

        var result = await PagamentoUC().ExecuteAsync(
            new RegistrarPagamentoPedidoCommand(empresaId, pedidoId, "pix", 25m));

        result.Should().BeNull();
        await _uow.DidNotReceive().CommitAsync();
    }

    // issue 1029: arranja o repo para pagamento modelando o RELATIONSHIP FIXUP do EF Core. Em
    // producao o agregado vem rastreado (GetByIdWithDetailsAsync nao usa AsNoTracking) e, quando
    // AddPagamentoAsync faz db.Set<PedidoPagamento>().Add(pag), o EF sozinho encaixa pag em
    // pedido.Pagamentos pela FK PedidoId. O substitute nao fazia isso, entao estes testes so
    // passavam com um pedido.Pagamentos.Add(pag) explicito no use case -- que em producao somava
    // em cima do fixup e DOBRAVA o TotalPago (a List<> nao deduplica por referencia). Sem este
    // arranjo, o teste mede um mundo que nao existe.
    private void ArranjarRepoParaPagamento(Guid empresaId, Pedido pedido)
    {
        _pedidoRepo.GetByIdWithDetailsAsync(empresaId, pedido.Id).Returns(pedido);
        _pedidoRepo.When(r => r.AddPagamentoAsync(Arg.Any<PedidoPagamento>()))
                   .Do(ci => pedido.Pagamentos.Add(ci.Arg<PedidoPagamento>()));
    }

    [Fact]
    public async Task RegistrarPagamento_DeveAdicionarPagamentoEEvento_QuandoSucesso()
    {
        var empresaId = Guid.NewGuid();
        var pedido = Pedido.Criar(empresaId);
        pedido.Total = Dinheiro.FromDecimal(100m);
        ArranjarRepoParaPagamento(empresaId, pedido);

        PedidoPagamento? pagCapturado = null;
        await _pedidoRepo.AddPagamentoAsync(Arg.Do<PedidoPagamento>(p => pagCapturado = p));
        PedidoEvento? evento = null;
        await _pedidoRepo.AddEventoAsync(Arg.Do<PedidoEvento>(e => evento = e));

        var result = await PagamentoUC().ExecuteAsync(
            new RegistrarPagamentoPedidoCommand(empresaId, pedido.Id, "PIX", 60m,
                Referencia: "txid-abc", RegistradoPorNome: "Operador"));

        result.Should().NotBeNull();
        pagCapturado.Should().NotBeNull();
        pagCapturado!.Metodo.Should().Be("pix"); // case-insensitive
        pagCapturado.Valor.Should().Be(60m);
        pagCapturado.Referencia.Should().Be("txid-abc");
        pedido.Pagamentos.Should().Contain(pagCapturado);
        pedido.TotalPago.Should().Be(60m);
        evento.Should().NotBeNull();
        evento!.Tipo.Should().Be("pagamento");
        await _uow.Received(1).CommitAsync();
    }

    [Fact]
    public async Task RegistrarPagamento_DevePermitirPagamentoParcialEAcumular()
    {
        var empresaId = Guid.NewGuid();
        var pedido = Pedido.Criar(empresaId);
        pedido.Total = Dinheiro.FromDecimal(100m);
        pedido.Pagamentos.Add(new PedidoPagamento { Valor = 30m, Metodo = "dinheiro" });
        ArranjarRepoParaPagamento(empresaId, pedido);

        await PagamentoUC().ExecuteAsync(
            new RegistrarPagamentoPedidoCommand(empresaId, pedido.Id, "credito", 25m));

        pedido.TotalPago.Should().Be(55m); // 30 + 25
        pedido.Total.Should().Be(Dinheiro.FromDecimal(100m));    // total não muda
    }

    // Guarda de causa-raiz (issue 862): nao se registra pagamento manual num pedido
    // pre-operacional (montagem/pagamento-online/aprovacao do cardapio guest). Fecha o
    // "pagamento-fantasma" em TODAS as superficies (cockpit, Detail, mobile, API), nao so
    // escondendo o botao no front. Espelha PRE_OPERACIONAL do cockpit.
    [Theory]
    [InlineData("rascunho")]
    [InlineData("aguardando_pagamento")]
    [InlineData("aguardando_aprovacao_baba")]
    [InlineData("cancelado")] // #1506: pedido cancelado nao recebe pagamento manual
    public async Task RegistrarPagamento_DeveRejeitar_QuandoStatusPreOperacional(string statusPre)
    {
        var empresaId = Guid.NewGuid();
        var pedido = Pedido.Criar(empresaId);
        pedido.Total = Dinheiro.FromDecimal(100m);
        pedido.Status = statusPre;
        _pedidoRepo.GetByIdWithDetailsAsync(empresaId, pedido.Id).Returns(pedido);

        var act = () => PagamentoUC().ExecuteAsync(
            new RegistrarPagamentoPedidoCommand(empresaId, pedido.Id, "pix", 50m));

        await act.Should().ThrowAsync<UseCaseValidationException>();
        pedido.Pagamentos.Should().BeEmpty();
        await _uow.DidNotReceive().CommitAsync();
    }

    [Theory]
    [InlineData("aguardando")]
    [InlineData("preparando")]
    [InlineData("pronto")]
    [InlineData("entregue")]
    [InlineData("aprovado_baba")]
    public async Task RegistrarPagamento_DevePermitir_QuandoStatusOperacional(string statusOp)
    {
        var empresaId = Guid.NewGuid();
        var pedido = Pedido.Criar(empresaId);
        pedido.Total = Dinheiro.FromDecimal(100m);
        pedido.Status = statusOp;
        ArranjarRepoParaPagamento(empresaId, pedido);

        await PagamentoUC().ExecuteAsync(
            new RegistrarPagamentoPedidoCommand(empresaId, pedido.Id, "pix", 50m));

        pedido.TotalPago.Should().Be(50m);
        await _uow.Received(1).CommitAsync();
    }
}
