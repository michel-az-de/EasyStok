using EasyStock.Application.Ports.Output.Integration;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.UseCases.CriarSugestaoCompra;
using Microsoft.Extensions.Logging;

namespace EasyStock.Application.Tests.UseCases.CriarSugestaoCompra;

public class CriarSugestaoCompraUseCaseTests
{
    private readonly IPedidoFornecedorRepository _pedidoRepo = Substitute.For<IPedidoFornecedorRepository>();
    private readonly IFornecedorRepository _fornecedorRepo = Substitute.For<IFornecedorRepository>();
    private readonly IProdutoRepository _produtoRepo = Substitute.For<IProdutoRepository>();
    private readonly IPublicadorEventoIntegracao _publicador = Substitute.For<IPublicadorEventoIntegracao>();
    private readonly IUnitOfWork _uow = Substitute.For<IUnitOfWork>();
    private readonly ILogger<CriarSugestaoCompraUseCase> _logger = Substitute.For<ILogger<CriarSugestaoCompraUseCase>>();

    public CriarSugestaoCompraUseCaseTests()
    {
        // Por padrao o insumo existe na empresa do request; o teste cross-tenant sobrescreve com null.
        _produtoRepo.GetByIdAsync(Arg.Any<Guid>(), Arg.Any<Guid>())
            .Returns(ci => new Produto { Id = ci.ArgAt<Guid>(1), EmpresaId = ci.ArgAt<Guid>(0), Nome = "Insumo" });
    }

    private CriarSugestaoCompraUseCase Build()
    {
        _uow.ExecuteInTransactionSemRetryAsync(Arg.Any<Func<CancellationToken, Task<IReadOnlyList<PedidoCriadoResult>>>>(), Arg.Any<CancellationToken>())
            .Returns(callInfo =>
            {
                var action = callInfo.Arg<Func<CancellationToken, Task<IReadOnlyList<PedidoCriadoResult>>>>();
                return action(CancellationToken.None);
            });
        return new CriarSugestaoCompraUseCase(_pedidoRepo, _fornecedorRepo, _produtoRepo, _publicador, _uow, _logger);
    }

    private CriarSugestaoCompraCommand BuildCommand(Guid empresaId, Guid fornecedorId, string idempotencyKey = "test-key")
        => new(
            empresaId, null,
            [new FornecedorGrupoInput(fornecedorId,
                [new ItemFaltanteInput(Guid.NewGuid(), "Farinha", 2m, UnidadeMedida.Kg, 5m, null)])],
            "calculadora", null, idempotencyKey);

    [Fact]
    public async Task Idempotency_key_vazio_lanca()
    {
        var uc = Build();
        var ex = await Assert.ThrowsAsync<UseCaseValidationException>(() => uc.ExecuteAsync(
            new CriarSugestaoCompraCommand(Guid.NewGuid(), null, [], null, null, "")));
        ex.Code.Should().Be("INVALID_IDEMPOTENCY_KEY");
    }

    [Fact]
    public async Task Lista_fornecedores_vazia_lanca_EMPTY_REQUEST()
    {
        var uc = Build();
        var ex = await Assert.ThrowsAsync<UseCaseValidationException>(() => uc.ExecuteAsync(
            new CriarSugestaoCompraCommand(Guid.NewGuid(), null, [], null, null, "uuid-123")));
        ex.Code.Should().Be("EMPTY_REQUEST");
    }

    [Fact]
    public async Task Fornecedor_inativo_lanca_SUPPLIER_INACTIVE_e_nada_e_criado()
    {
        var empresaId = Guid.NewGuid();
        var fornecedorId = Guid.NewGuid();
        var fornecedor = Fornecedor.Criar(empresaId, "Fornecedor X");
        fornecedor.Id = fornecedorId;
        fornecedor.Desativar();

        _fornecedorRepo.GetByIdAsync(empresaId, fornecedorId).Returns(fornecedor);

        var uc = Build();
        var ex = await Assert.ThrowsAsync<UseCaseValidationException>(() => uc.ExecuteAsync(
            BuildCommand(empresaId, fornecedorId)));

        ex.Code.Should().Be("SUPPLIER_INACTIVE");

        // Confirma que nada foi inserido (pre-validacao falhou ANTES de comecar transacao)
        await _pedidoRepo.DidNotReceive().AddAsync(Arg.Any<PedidoFornecedor>());
        await _publicador.DidNotReceive().PublicarAsync(
            Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<object>(),
            Arg.Any<int>(), Arg.Any<string?>(), Arg.Any<Guid?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Fornecedor_inexistente_lanca_SUPPLIER_REQUIRED()
    {
        var empresaId = Guid.NewGuid();
        var fornecedorId = Guid.NewGuid();
        _fornecedorRepo.GetByIdAsync(empresaId, fornecedorId).Returns((Fornecedor?)null);

        var uc = Build();
        var ex = await Assert.ThrowsAsync<UseCaseValidationException>(() => uc.ExecuteAsync(
            BuildCommand(empresaId, fornecedorId)));

        ex.Code.Should().Be("SUPPLIER_REQUIRED");
    }

    [Fact]
    public async Task Sucesso_com_1_fornecedor_cria_1_PF_e_publica_1_outbox()
    {
        var empresaId = Guid.NewGuid();
        var fornecedor = Fornecedor.Criar(empresaId, "Acougue do Joao");
        _fornecedorRepo.GetByIdAsync(empresaId, fornecedor.Id).Returns(fornecedor);

        var uc = Build();
        var result = await uc.ExecuteAsync(BuildCommand(empresaId, fornecedor.Id, "uuid-abc"));

        result.PedidosCriados.Should().HaveCount(1);
        result.PedidosCriados[0].FornecedorNome.Should().Be("Acougue do Joao");

        await _pedidoRepo.Received(1).AddAsync(Arg.Any<PedidoFornecedor>());
        await _pedidoRepo.Received(1).AddItemAsync(Arg.Any<PedidoFornecedorItem>());
        await _publicador.Received(1).PublicarAsync(
            empresaId,
            "pedido_fornecedor.criado_via_calculadora",
            "PedidoFornecedor",
            Arg.Any<Guid>(),
            Arg.Any<object>(),
            Arg.Any<int>(),
            "uuid-abc",
            Arg.Any<Guid?>(),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Cria_os_pedidos_numa_transacao_sem_retry_para_nao_duplicar_apos_falha_transitoria()
    {
        // #3755 estoque-5: o bloco adiciona entidades com Guid novo; a execution strategy reexecutaria o delegate.
        var empresaId = Guid.NewGuid();
        var fornecedor = Fornecedor.Criar(empresaId, "Acougue do Joao");
        _fornecedorRepo.GetByIdAsync(empresaId, fornecedor.Id).Returns(fornecedor);

        await Build().ExecuteAsync(BuildCommand(empresaId, fornecedor.Id));

        await _uow.Received(1).ExecuteInTransactionSemRetryAsync(
            Arg.Any<Func<CancellationToken, Task<IReadOnlyList<PedidoCriadoResult>>>>(), Arg.Any<CancellationToken>());
        await _uow.DidNotReceive().ExecuteInTransactionAsync(Arg.Any<Func<CancellationToken, Task>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Valor_estimado_sai_arredondado_em_centavos()
    {
        var empresaId = Guid.NewGuid();
        var fornecedor = Fornecedor.Criar(empresaId, "Moinho");
        _fornecedorRepo.GetByIdAsync(empresaId, fornecedor.Id).Returns(fornecedor);

        // 0,333 x 10,99 = 3,65967: o banco guarda numeric(18,2) e a resposta precisa bater com ele.
        var result = await Build().ExecuteAsync(new CriarSugestaoCompraCommand(
            empresaId, null,
            [new FornecedorGrupoInput(fornecedor.Id,
                [new ItemFaltanteInput(Guid.NewGuid(), "Fermento", 0.333m, UnidadeMedida.Kg, 10.99m, null)])],
            "lista-compras", null, "chave-arredonda"));

        result.PedidosCriados.Single().ValorEstimado.Should().Be(3.66m);
    }

    [Fact]
    public async Task Insumo_de_outra_empresa_ou_inexistente_lanca_CROSS_TENANT_INSUMO_e_nada_e_criado()
    {
        var empresaId = Guid.NewGuid();
        var fornecedor = Fornecedor.Criar(empresaId, "Moinho");
        _fornecedorRepo.GetByIdAsync(empresaId, fornecedor.Id).Returns(fornecedor);
        _produtoRepo.GetByIdAsync(empresaId, Arg.Any<Guid>()).Returns((Produto?)null);

        var ex = await Assert.ThrowsAsync<UseCaseValidationException>(
            () => Build().ExecuteAsync(BuildCommand(empresaId, fornecedor.Id)));

        ex.Code.Should().Be("CROSS_TENANT_INSUMO");
        await _pedidoRepo.DidNotReceive().AddAsync(Arg.Any<PedidoFornecedor>());
        await _pedidoRepo.DidNotReceive().AddItemAsync(Arg.Any<PedidoFornecedorItem>());
    }
}
