using EasyStock.Api.UnitTests.Helpers;
using EasyStock.Api.Controllers;
using EasyStock.Api.Http;
using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Services;
using EasyStock.Application.UseCases.AdicionarItemPedido;
using EasyStock.Application.UseCases.AlterarAgendamentoPedido;
using EasyStock.Application.UseCases.AtualizarStatusPedido;
using EasyStock.Application.UseCases.CadastrarProduto;
using EasyStock.Application.UseCases.CancelarPedido;
using EasyStock.Application.UseCases.CriarCliente;
using EasyStock.Application.UseCases.CriarPedido;
using EasyStock.Application.UseCases.FinalizarVendaBalcao;
using EasyStock.Application.UseCases.Financeiro.ContasReceber;
using EasyStock.Application.UseCases.Financeiro.Integracao;
using EasyStock.Application.UseCases.ListarPedidosCliente;
using EasyStock.Application.UseCases.ObterPedidoDetalhes;
using EasyStock.Application.UseCases.RegistrarEntradaEstoque;
using EasyStock.Application.UseCases.RegistrarPagamentoPedido;
using EasyStock.Application.UseCases.RemoverItemPedido;
using EasyStock.Application.UseCases.RemoverPagamentoPedido;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Enums;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace EasyStock.Api.UnitTests.Controllers;

public class PedidosControllerTests
{
    private readonly IPedidoRepository _pedidoRepo = Substitute.For<IPedidoRepository>();
    private readonly IClienteRepository _clienteRepo = Substitute.For<IClienteRepository>();
    private readonly IProdutoRepository _produtoRepo = Substitute.For<IProdutoRepository>();
    private readonly IUnitOfWork _uow = Substitute.For<IUnitOfWork>();
    private readonly ICurrentUserAccessor _currentUser = Substitute.For<ICurrentUserAccessor>();
    private readonly IIdempotencyKeyRepository _idempotencia = Substitute.For<IIdempotencyKeyRepository>();
    private readonly PedidosController _controller;

    private static readonly Guid _empresaId = Guid.NewGuid();

    public PedidosControllerTests()
    {
        _currentUser.Nivel.Returns(NivelAcesso.SuperAdmin);
        _currentUser.UsuarioId.Returns(Guid.Empty);

        var criar = new CriarPedidoUseCase(
            _pedidoRepo, _clienteRepo, _produtoRepo, _uow,
            NullLogger<CriarPedidoUseCase>.Instance, new EasyStock.Application.Services.Pedidos.CalculadoraInicioPrevistoPedido(Substitute.For<EasyStock.Application.Ports.Output.Persistence.IPrazoPreparoPedidoQueries>()),
            new EasyStock.Application.Services.Pedidos.EnderecoEntregaPedido(
                Substitute.For<EasyStock.Application.Ports.Output.Lookup.ICepLookupClient>(),
                Substitute.For<EasyStock.Application.Ports.Output.Lookup.IGeocodingClient>(), TimeProvider.System,
                NullLogger<EasyStock.Application.Services.Pedidos.EnderecoEntregaPedido>.Instance),
            Substitute.For<EasyStock.Application.Ports.Output.Persistence.ILojaRepository>());

        var estoqueIntegration = new PedidoEstoqueIntegrationService(
            Substitute.For<IItemEstoqueRepository>(),
            Substitute.For<IMovimentacaoEstoqueRepository>(),
            Substitute.For<EasyStock.Application.Ports.Output.Integration.IPublicadorEventoIntegracao>(),
            Options.Create(new PedidoEstoqueOptions()),
            NullLogger<PedidoEstoqueIntegrationService>.Instance);

        var criarContaReceber = new CriarContaReceberUseCase(
            Substitute.For<IContaReceberRepository>(),
            Substitute.For<ICategoriaFinanceiraRepository>(),
            Substitute.For<ICentroCustoRepository>(),
            _uow,
            NullLogger<CriarContaReceberUseCase>.Instance);

        var gerarContaReceber = new GerarContaReceberDePedidoUseCase(
            Substitute.For<IContaReceberRepository>(),
            Substitute.For<ICategoriaFinanceiraRepository>(),
            Substitute.For<IConfiguracaoLojaRepository>(),
            criarContaReceber,
            NullLogger<GerarContaReceberDePedidoUseCase>.Instance, SaldoDeTeste.SemEstorno());

        _uow.ExecuteInTransactionSemRetryAsync(Arg.Any<Func<CancellationToken, Task<EasyStock.Application.UseCases.Pedidos.PedidoResult?>>>(), Arg.Any<CancellationToken>())
            .Returns(ci => ci.Arg<Func<CancellationToken, Task<EasyStock.Application.UseCases.Pedidos.PedidoResult?>>>()(ci.Arg<CancellationToken>()));
        var status = new AtualizarStatusPedidoUseCase(
            _pedidoRepo,
            estoqueIntegration,
            Substitute.For<IConfiguracaoLojaRepository>(),
            gerarContaReceber,
            Substitute.For<EasyStock.Application.Ports.Output.Integration.IPublicadorEventoIntegracao>(),
            Substitute.For<EasyStock.Application.Ports.Output.Atendimento.IOperacaoEventPublisher>(),
            _uow,
            NullLogger<AtualizarStatusPedidoUseCase>.Instance,
            new EasyStock.Application.Services.Pedidos.CalculadoraInicioPrevistoPedido(Substitute.For<EasyStock.Application.Ports.Output.Persistence.IPrazoPreparoPedidoQueries>()),
            new EasyStock.Application.UseCases.CancelarPedido.CancelarPedidoUseCase(_pedidoRepo, estoqueIntegration, new EasyStock.Application.Services.Pedidos.EfeitosCancelamentoPedido(Substitute.For<IContaReceberRepository>(), Substitute.For<EasyStock.Application.Ports.Output.Persistence.Storefront.IVagaOcupadaRepository>(), NullLogger<EasyStock.Application.Services.Pedidos.EfeitosCancelamentoPedido>.Instance, SaldoDeTeste.SemEstorno()), _uow, Microsoft.Extensions.Logging.Abstractions.NullLogger<EasyStock.Application.UseCases.CancelarPedido.CancelarPedidoUseCase>.Instance, Substitute.For<EasyStock.Application.Ports.Output.Persistence.Pagamentos.ICobrancaPedidoRepository>(), Substitute.For<EasyStock.Application.Ports.Output.Integration.IPublicadorEventoIntegracao>(), Substitute.For<EasyStock.Application.Ports.Output.Atendimento.IOperacaoEventPublisher>(), SaldoDeTeste.SemEstorno(_pedidoRepo)), SaldoDeTeste.SemEstorno(_pedidoRepo));

        var cancelar = new CancelarPedidoUseCase(
            _pedidoRepo, estoqueIntegration, new EasyStock.Application.Services.Pedidos.EfeitosCancelamentoPedido(Substitute.For<IContaReceberRepository>(), Substitute.For<EasyStock.Application.Ports.Output.Persistence.Storefront.IVagaOcupadaRepository>(), NullLogger<EasyStock.Application.Services.Pedidos.EfeitosCancelamentoPedido>.Instance, SaldoDeTeste.SemEstorno()),
            _uow, NullLogger<CancelarPedidoUseCase>.Instance, Substitute.For<EasyStock.Application.Ports.Output.Persistence.Pagamentos.ICobrancaPedidoRepository>(), Substitute.For<EasyStock.Application.Ports.Output.Integration.IPublicadorEventoIntegracao>(), Substitute.For<EasyStock.Application.Ports.Output.Atendimento.IOperacaoEventPublisher>(), SaldoDeTeste.SemEstorno(_pedidoRepo));

        var agendamento = new AlterarAgendamentoPedidoUseCase(
            _pedidoRepo, _uow, NullLogger<AlterarAgendamentoPedidoUseCase>.Instance,
            new EasyStock.Application.Services.Pedidos.CalculadoraInicioPrevistoPedido(
                Substitute.For<EasyStock.Application.Ports.Output.Persistence.IPrazoPreparoPedidoQueries>()),
            Substitute.For<EasyStock.Application.Ports.Output.Persistence.Storefront.IVagaOcupadaRepository>());

        var listar = new ListarPedidosUseCase(_pedidoRepo, Substitute.For<IPedidosResumoQuery>(), TimeProvider.System);

        var obter = new ObterPedidoDetalhesUseCase(_pedidoRepo, SaldoDeTeste.SemEstorno(_pedidoRepo));

        var addItem = new AdicionarItemPedidoUseCase(
            _pedidoRepo, _produtoRepo, estoqueIntegration, _uow, NullLogger<AdicionarItemPedidoUseCase>.Instance);

        var removeItem = new RemoverItemPedidoUseCase(
            _pedidoRepo, estoqueIntegration, _uow, NullLogger<RemoverItemPedidoUseCase>.Instance, SaldoDeTeste.SemEstorno(_pedidoRepo));

        var addPag = new RegistrarPagamentoPedidoUseCase(
            _pedidoRepo, _uow, NullLogger<RegistrarPagamentoPedidoUseCase>.Instance,
            new EasyStock.Application.Services.Pedidos.CalculadoraInicioPrevistoPedido(Substitute.For<EasyStock.Application.Ports.Output.Persistence.IPrazoPreparoPedidoQueries>()), QuitacaoPedidoTeste.Criar(_pedidoRepo), SaldoDeTeste.SemEstorno(_pedidoRepo), Substitute.For<ICaixaRepository>());

        var removePag = new RemoverPagamentoPedidoUseCase(
            _pedidoRepo, Substitute.For<EasyStock.Application.Ports.Output.Persistence.Pagamentos.ICobrancaPedidoRepository>(), _uow,
            NullLogger<RemoverPagamentoPedidoUseCase>.Instance, QuitacaoPedidoTeste.Criar(_pedidoRepo),
            Substitute.For<ICaixaRepository>());

        var criarCliente = new CriarClienteUseCase(
            _clienteRepo, _uow, NullLogger<CriarClienteUseCase>.Instance);
        var cadastrarProduto = new CadastrarProdutoUseCase(
            _produtoRepo, Substitute.For<ICategoriaRepository>(),
            Substitute.For<IProdutoCaracteristicaRepository>(), Substitute.For<IProdutoEmbalagemRepository>(),
            Substitute.For<IProdutoVariacaoRepository>(), _uow, NullLogger<CadastrarProdutoUseCase>.Instance);
        var registrarEntrada = new RegistrarEntradaEstoqueUseCase(
            _produtoRepo, Substitute.For<IProdutoVariacaoRepository>(), Substitute.For<IItemEstoqueRepository>(),
            Substitute.For<IMovimentacaoEstoqueRepository>(), _uow, NullLogger<RegistrarEntradaEstoqueUseCase>.Instance);
        var finalizarBalcao = new FinalizarVendaBalcaoUseCase(
            criarCliente, cadastrarProduto, registrarEntrada, criar, status, addPag,
            _uow, Substitute.For<ICaixaRepository>(), NullLogger<FinalizarVendaBalcaoUseCase>.Instance);

        _controller = new PedidosController(
            criar, status, cancelar, agendamento,
            listar, obter, addItem, removeItem, addPag, removePag,
            finalizarBalcao, _currentUser, _idempotencia,
            Microsoft.Extensions.Options.Options.Create(new Microsoft.AspNetCore.Mvc.JsonOptions()));
    }

    // ── helpers ──────────────────────────────────────────────────────────────

    private static T OkData<T>(IActionResult result)
    {
        result.Should().BeOfType<OkObjectResult>();
        var envelope = ((OkObjectResult)result).Value.Should().BeOfType<ApiResponse<T>>().Subject;
        return envelope.Data;
    }

    private static (IEnumerable<T> Items, PagedMeta Meta) OkPaged<T>(IActionResult result)
    {
        result.Should().BeOfType<OkObjectResult>();
        var envelope = ((OkObjectResult)result).Value.Should().BeOfType<ApiResponse<IEnumerable<T>>>().Subject;
        var meta = envelope.Meta.Should().BeOfType<PagedMeta>().Subject;
        return (envelope.Data, meta);
    }

    private static Pedido MakePedido(Guid empresaId, string status = "aguardando") => new()
    {
        Id = Guid.NewGuid(),
        EmpresaId = empresaId,
        Status = status,
        Total = EasyStock.Domain.ValueObjects.Dinheiro.FromDecimal(100m),
        CriadoEm = DateTime.UtcNow,
        AlteradoEm = DateTime.UtcNow,
    };

    // ── GetAll ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task GetAll_DeveRetornarOkPaginado()
    {
        var pedido = MakePedido(_empresaId);
        _pedidoRepo.GetByEmpresaAsync(_empresaId, 1, 20, null, null, null, null, null, "criadoem", "desc")
            .Returns(((IEnumerable<Pedido>)[pedido], 1));

        var result = await _controller.GetAll(_empresaId);

        var (items, meta) = OkPaged<EasyStock.Application.UseCases.Pedidos.PedidoResult>(result);
        items.Should().ContainSingle();
        meta.Total.Should().Be(1);
    }

    [Fact]
    public async Task GetAll_DevePassarPaginacaoCorretaParaRepositorio()
    {
        _pedidoRepo.GetByEmpresaAsync(_empresaId, 2, 10, null, null, null, null, null, "criadoem", "desc")
            .Returns(((IEnumerable<Pedido>)[], 0));

        await _controller.GetAll(_empresaId, page: 2, pageSize: 10);

        await _pedidoRepo.Received(1).GetByEmpresaAsync(_empresaId, 2, 10, null, null, null, null, null, "criadoem", "desc");
    }

    [Fact]
    public async Task GetAll_DataPuraNoFiltro_ViraDiaDeBrasiliaEmUtc_ComUltimoDiaIncluso()
    {
        // PEDIDO-01 (banca 23/10): desde/ate de data pura chegavam ao Npgsql com Kind=Unspecified (500 contra
        // timestamptz) e `ate=2026-10-23` virava 23/10 00:00, escondendo o dia inteiro da data final.
        DateTime? desdeRecebido = null, ateRecebido = null;
        _pedidoRepo.GetByEmpresaAsync(_empresaId, 1, 20, null, null, Arg.Do<DateTime?>(d => desdeRecebido = d), Arg.Do<DateTime?>(d => ateRecebido = d), null, "criadoem", "desc")
            .Returns(((IEnumerable<Pedido>)[], 0));

        await _controller.GetAll(_empresaId,
            desde: new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Unspecified),
            ate: new DateTime(2026, 10, 23, 0, 0, 0, DateTimeKind.Unspecified));

        desdeRecebido.Should().Be(new DateTime(2026, 10, 1, 3, 0, 0, DateTimeKind.Utc));
        desdeRecebido!.Value.Kind.Should().Be(DateTimeKind.Utc);
        ateRecebido.Should().Be(new DateTime(2026, 10, 24, 3, 0, 0, DateTimeKind.Utc).AddTicks(-10));
        ateRecebido!.Value.Kind.Should().Be(DateTimeKind.Utc);
    }

    [Fact]
    public async Task GetAll_InstanteComKindLocal_ChegaAoRepositorioComoUtcDoMesmoInstante()
    {
        // O extrato do console manda ISO com "Z": o binder entrega Kind=Local, que o Npgsql tambem recusa.
        var instante = new DateTime(2026, 10, 23, 15, 30, 0, DateTimeKind.Utc);
        DateTime? ateRecebido = null;
        _pedidoRepo.GetByEmpresaAsync(_empresaId, 1, 20, null, null, Arg.Any<DateTime?>(), Arg.Do<DateTime?>(d => ateRecebido = d), null, "criadoem", "desc")
            .Returns(((IEnumerable<Pedido>)[], 0));

        await _controller.GetAll(_empresaId, ate: instante.ToLocalTime());

        ateRecebido.Should().Be(instante);
        ateRecebido!.Value.Kind.Should().Be(DateTimeKind.Utc);
    }

    [Fact]
    public async Task GetAll_DeveRetornarBadRequest_QuandoEmpresaIdVazioEhSuperAdmin()
    {
        var result = await _controller.GetAll(Guid.Empty);

        result.Should().BeOfType<BadRequestObjectResult>();
    }

    [Fact]
    public async Task AddPagamento_NaoAceitaConfirmacaoDoProvedorEnviadaPeloCliente()
    {
        _uow.SetupExecuteInTransactionSemRetry<EasyStock.Application.UseCases.Pedidos.PedidoResult?>();
        var pedido = MakePedido(_empresaId, "aguardando_pagamento");
        _pedidoRepo.GetByIdWithDetailsAsync(_empresaId, pedido.Id).Returns(pedido);
        var executar = () => _controller.AddPagamento(pedido.Id,
            new RegistrarPagamentoPedidoCommand(_empresaId, pedido.Id, "pix", 100m, ConfirmadoPeloProvedor: true));
        await executar.Should().ThrowAsync<EasyStock.Application.UseCases.Common.UseCaseValidationException>();
        await _pedidoRepo.DidNotReceive().AddPagamentoAsync(Arg.Any<PedidoPagamento>());
    }

    [Fact]
    public async Task AddPagamento_AutorVemDaSessao_NaoDoCorpo()
    {
        _uow.SetupExecuteInTransactionSemRetry<EasyStock.Application.UseCases.Pedidos.PedidoResult?>();
        var pedido = MakePedido(_empresaId);
        _pedidoRepo.GetByIdWithDetailsAsync(_empresaId, pedido.Id).Returns(pedido);
        _controller.ControllerContext = new ControllerContext
        {
            HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext
            {
                User = new System.Security.Claims.ClaimsPrincipal(
                    new System.Security.Claims.ClaimsIdentity([new System.Security.Claims.Claim("nome", "Ana")], "test"))
            }
        };

        await _controller.AddPagamento(pedido.Id,
            new RegistrarPagamentoPedidoCommand(_empresaId, pedido.Id, "pix", 100m, RegistradoPorNome: "Mercado Pago"));

        await _pedidoRepo.Received(1).AddPagamentoAsync(Arg.Is<PedidoPagamento>(p => p.RegistradoPorNome == "Ana"));
    }

    // #4169: o console decide pelo `code` (relê, diz quem pagou e solta a chave do envio) e mostra o valor do 409.
    [Theory]
    [InlineData(40, "pendente_mudou", 60)]
    [InlineData(100, "pedido_ja_pago", 0)]
    public async Task AddPagamento_ComOSaldoVistoAntigo_Responde409ComOCodigoEQuantoFalta(decimal jaPago, string codigo, decimal falta)
    {
        _uow.SetupExecuteInTransactionSemRetry<EasyStock.Application.UseCases.Pedidos.PedidoResult?>();
        var pedido = MakePedido(_empresaId);
        pedido.Pagamentos.Add(new PedidoPagamento { Id = Guid.NewGuid(), Valor = jaPago, Metodo = "pix" });
        _pedidoRepo.GetByIdWithDetailsAsync(_empresaId, pedido.Id).Returns(pedido);

        var resposta = await _controller.AddPagamento(pedido.Id,
            new RegistrarPagamentoPedidoCommand(_empresaId, pedido.Id, "pix", 40m, AReceberVisto: 100m));

        var erro = resposta.Should().BeOfType<ConflictObjectResult>().Which.Value.Should().BeOfType<ApiErrorResponse>().Which.Error;
        erro.Code.Should().Be(codigo);
        erro.Details.Should().BeEquivalentTo(new { aReceber = falta });
        await _pedidoRepo.DidNotReceive().AddPagamentoAsync(Arg.Any<PedidoPagamento>());
    }

    [Fact]
    public async Task RemovePagamento_EventoGuardaONomeDaSessao()
    {
        _uow.SetupExecuteInTransactionSemRetry<EasyStock.Application.UseCases.Pedidos.PedidoResult?>();
        var pedido = MakePedido(_empresaId, "aguardando_pagamento");
        var pag = new PedidoPagamento { Id = Guid.NewGuid(), Valor = 10m, Metodo = "dinheiro" };
        pedido.Pagamentos.Add(pag);
        _pedidoRepo.GetByIdWithDetailsAsync(_empresaId, pedido.Id).Returns(pedido);
        _controller.ControllerContext = new ControllerContext
        {
            HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext
            {
                User = new System.Security.Claims.ClaimsPrincipal(
                    new System.Security.Claims.ClaimsIdentity([new System.Security.Claims.Claim("nome", "Ana")], "test"))
            }
        };

        await _controller.RemovePagamento(pedido.Id, pag.Id, _empresaId);

        await _pedidoRepo.Received(1).AddEventoAsync(Arg.Is<PedidoEvento>(e => e.Tipo == "pagamento_removido" && e.UsuarioNome == "Ana"));
    }

    /// <summary>
    /// #1940-5: o middleware grava a entrada de idempotência com a empresa do token; o SuperAdmin agindo em outra
    /// empresa resolve a empresa do corpo. A repetição tem de achar o recibo pela empresa da gravação, senão o
    /// recebimento é aplicado de novo.
    /// </summary>
    [Fact]
    public async Task AddPagamento_SuperAdminEmOutraEmpresa_RepeticaoDevolveORecibo()
    {
        _uow.SetupExecuteInTransactionSemRetry<EasyStock.Application.UseCases.Pedidos.PedidoResult?>();
        var empresaDoToken = Guid.NewGuid();
        _currentUser.EmpresaId.Returns(empresaDoToken);
        var pedido = MakePedido(_empresaId);
        _pedidoRepo.GetByIdWithDetailsAsync(_empresaId, pedido.Id).Returns(pedido);
        var recibo = new EasyStock.Application.UseCases.Pedidos.PedidoResult(pedido.Id, _empresaId, null, null, null, null, null,
            pedido.Status, 100m, 100m, null, "web", null, null, 0, pedido.CriadoEm, pedido.AlteradoEm, null, null);
        var entradaId = Guid.NewGuid();
        var entrada = IdempotencyKey.CriarPendente("chave", empresaDoToken, $"POST /api/pedidos/{pedido.Id}/pagamentos", null, TimeSpan.FromHours(1), DateTime.UtcNow);
        entrada.MarcarConcluido(200, System.Text.Json.JsonSerializer.Serialize(
            new ApiResponse<EasyStock.Application.UseCases.Pedidos.PedidoResult>(recibo, null!),
            new Microsoft.AspNetCore.Mvc.JsonOptions().JsonSerializerOptions), DateTime.UtcNow);
        _idempotencia.ObterConcluidoAsync(entradaId, empresaDoToken, Arg.Any<CancellationToken>()).Returns(entrada);
        var http = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        http.Items[EasyStock.Api.Middleware.IdempotencyMiddleware.EntradaDaRequisicao] = entradaId;
        _controller.ControllerContext = new ControllerContext { HttpContext = http };

        var resultado = await _controller.AddPagamento(pedido.Id,
            new RegistrarPagamentoPedidoCommand(_empresaId, pedido.Id, "pix", 100m));

        await _pedidoRepo.DidNotReceive().AddPagamentoAsync(Arg.Any<PedidoPagamento>());
        OkData<EasyStock.Application.UseCases.Pedidos.PedidoResult>(resultado).TotalPago.Should().Be(100m);
        http.Response.Headers["X-Idempotent-Replay"].ToString().Should().Be("true");
    }

    // #1547: a venda de balcão levava criadoPorNome do corpo para o autor do pagamento.
    [Theory]
    [InlineData("Ana", "Ana")]
    [InlineData(null, "Nome do corpo")]
    public async Task CreateBalcao_AutorDoPagamentoVemDaSessao_ECorpoSoValeSemSessao(string? nomeDaSessao, string esperado)
    {
        _uow.SetupExecuteInTransactionSemRetry<EasyStock.Application.UseCases.Pedidos.PedidoResult?>();
        _uow.SetupExecuteInTransactionSemRetry<FinalizarVendaBalcaoResult>();
        _clienteRepo.SearchAsync(Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<int>())
            .Returns(Task.FromResult<IEnumerable<Cliente>>([]));
        var produtoId = Guid.NewGuid();
        _produtoRepo.GetByIdAsync(_empresaId, produtoId)
            .Returns(new Produto { Id = produtoId, EmpresaId = _empresaId, Nome = "Marmita", Status = StatusProduto.Ativo });
        Pedido? criado = null;
        await _pedidoRepo.AddAsync(Arg.Do<Pedido>(x => criado = x));
        _pedidoRepo.GetByIdWithDetailsAsync(_empresaId, Arg.Any<Guid>()).Returns(_ => criado);
        _pedidoRepo.GetByIdAsync(_empresaId, Arg.Any<Guid>()).Returns(_ => criado);
        var claims = nomeDaSessao is null ? [] : new[] { new System.Security.Claims.Claim("nome", nomeDaSessao) };
        _controller.ControllerContext = new ControllerContext
        {
            HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext
            {
                User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(claims, "test"))
            }
        };

        await _controller.CreateBalcao(new FinalizarVendaBalcaoCommand(_empresaId,
            ClienteNomeAdHoc: "Cliente do balcão",
            Itens: [new FinalizarVendaBalcaoItemInput("Marmita", 1, 30m, ProdutoId: produtoId)],
            Pagou: true, FormaPagamento: "pix", CriadoPorNome: "Nome do corpo"));

        await _pedidoRepo.Received(1).AddPagamentoAsync(Arg.Is<PedidoPagamento>(x => x.RegistradoPorNome == esperado));
    }

    // ── GetById ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task GetById_DeveRetornarOk_QuandoPedidoExiste()
    {
        var pedido = MakePedido(_empresaId);
        _pedidoRepo.GetByIdWithDetailsAsync(_empresaId, pedido.Id)
            .Returns(pedido);
        _pedidoRepo.GetEventosAsync(pedido.Id, Arg.Any<int>())
            .Returns(Task.FromResult<IEnumerable<PedidoEvento>>([]));

        var result = await _controller.GetById(pedido.Id, _empresaId);

        var data = OkData<EasyStock.Application.UseCases.Pedidos.PedidoDetalheResult>(result);
        data.Pedido.Id.Should().Be(pedido.Id);
    }

    [Fact]
    public async Task GetById_DeveRetornarNotFound_QuandoPedidoNaoExiste()
    {
        var id = Guid.NewGuid();
        _pedidoRepo.GetByIdWithDetailsAsync(_empresaId, id)
            .Returns((Pedido?)null);

        var result = await _controller.GetById(id, _empresaId);

        result.Should().BeOfType<NotFoundObjectResult>();
    }

    // ── Cancelar ──────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Operador_nao_cancela_pago_mesmo_forjando_nivel_no_body(bool viaStatus)
    {
        _currentUser.Nivel.Returns(NivelAcesso.Operador);
        _currentUser.EmpresaId.Returns(_empresaId);
        var pedido = Pedido.Criar(_empresaId);
        pedido.Pagamentos.Add(new PedidoPagamento { Valor = 10m, Metodo = "dinheiro" });
        _pedidoRepo.GetByIdWithDetailsAsync(_empresaId, pedido.Id).Returns(pedido);

        Func<Task> acao = viaStatus
            ? () => _controller.UpdateStatus(pedido.Id, new AtualizarStatusPedidoCommand(
                _empresaId, pedido.Id, "cancelado", NivelSolicitante: NivelAcesso.Admin))
            : () => _controller.Cancelar(pedido.Id, new CancelarPedidoCommand(
                _empresaId, pedido.Id, Motivo: "desistiu", NivelSolicitante: NivelAcesso.Admin));

        await acao.Should().ThrowAsync<UnauthorizedAccessException>();
        pedido.Status.Should().Be("aguardando");
        await _uow.DidNotReceive().CommitAsync();
    }

    [Fact]
    public async Task Cancelar_DeveRetornarOk_QuandoPedidoCancelado()
    {
        var pedido = MakePedido(_empresaId);
        _pedidoRepo.GetByIdWithDetailsAsync(_empresaId, pedido.Id)
            .Returns(pedido);

        var result = await _controller.Cancelar(pedido.Id, new CancelarPedidoCommand(_empresaId, pedido.Id));

        result.Should().BeOfType<OkObjectResult>();
        await _pedidoRepo.Received(1).AddEventoAsync(Arg.Any<PedidoEvento>());
        await _uow.Received(1).CommitAsync();
    }

    [Fact]
    public async Task Cancelar_DeveRetornarNotFound_QuandoPedidoNaoExiste()
    {
        var id = Guid.NewGuid();
        _pedidoRepo.GetByIdWithDetailsAsync(_empresaId, id)
            .Returns((Pedido?)null);

        var result = await _controller.Cancelar(id, new CancelarPedidoCommand(_empresaId, id));

        result.Should().BeOfType<NotFoundObjectResult>();
    }

    // ── Create ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Create_DeveRetornarCreated_QuandoPedidoCriado()
    {
        _clienteRepo.SearchAsync(Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<int>())
            .Returns(Task.FromResult<IEnumerable<Cliente>>([]));

        var command = new CriarPedidoCommand(_empresaId, ClienteNomeAdHoc: "João");

        var result = await _controller.Create(command);

        result.Should().BeOfType<CreatedResult>();
        await _pedidoRepo.Received(1).AddAsync(Arg.Any<Pedido>());
        await _uow.Received(1).CommitAsync();
    }
}
