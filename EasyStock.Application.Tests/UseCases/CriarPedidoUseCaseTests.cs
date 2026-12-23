using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Services.Pedidos;
using EasyStock.Application.UseCases.CriarPedido;
using Microsoft.Extensions.Logging;

namespace EasyStock.Application.Tests.UseCases;

public class CriarPedidoUseCaseTests
{
    [Fact]
    public async Task Recusa_cliente_de_outra_empresa_antes_de_gravar_snapshot()
    {
        var empresaId = Guid.NewGuid();
        var cliente = Cliente.Criar(Guid.NewGuid(), "Outra empresa");
        _clienteRepo.GetByIdAsync(empresaId, cliente.Id).Returns(cliente);
        var executar = () => Sut().ExecuteAsync(new CriarPedidoCommand(empresaId, ClienteId: cliente.Id));
        await executar.Should().ThrowAsync<EasyStock.Application.UseCases.Common.UseCaseValidationException>();
        await _pedidoRepo.DidNotReceive().AddAsync(Arg.Any<Pedido>());
    }

    [Theory]
    [InlineData("web", "Rua da encomenda, 42")]
    [InlineData("balcao", null)]
    public async Task Criacao_preserva_endereco_de_entrega_e_retirada_deixa_nulo(string origem, string? esperado)
    {
        var empresaId = Guid.NewGuid();
        var cliente = Cliente.Criar(empresaId, "Maria");
        cliente.Endereco = "Rua da encomenda, 42";
        _clienteRepo.GetByIdAsync(empresaId, cliente.Id).Returns(cliente);
        await Sut().ExecuteAsync(new CriarPedidoCommand(empresaId, ClienteId: cliente.Id, Origem: origem));
        await _pedidoRepo.Received(1).AddAsync(Arg.Is<Pedido>(p => p.EnderecoEntrega == esperado));
    }

    private readonly IPedidoRepository _pedidoRepo = Substitute.For<IPedidoRepository>();
    private readonly IClienteRepository _clienteRepo = Substitute.For<IClienteRepository>();
    private readonly IProdutoRepository _produtoRepo = Substitute.For<IProdutoRepository>();
    private readonly IUnitOfWork _uow = Substitute.For<IUnitOfWork>();
    private readonly IPrazoPreparoPedidoQueries _prazoQueries = Substitute.For<IPrazoPreparoPedidoQueries>();

    private CriarPedidoUseCase Sut() => new(_pedidoRepo, _clienteRepo, _produtoRepo, _uow,
        Substitute.For<ILogger<CriarPedidoUseCase>>(), new CalculadoraInicioPrevistoPedido(_prazoQueries), EnderecoEntregaPedidoTeste.Criar(),
        Substitute.For<EasyStock.Application.Ports.Output.Persistence.ILojaRepository>());

    [Fact]
    public async Task DeveNormalizarAgendadoParaEm_ParaUtc_QuandoClienteEnviaDataSemFuso()
    {
        // Regressão (estabilidade): a data agendada do cliente chega Kind=Unspecified
        // e o Postgres (timestamp with time zone) rejeita no save. O use case deve
        // normalizar para UTC antes de persistir.
        var empresaId = Guid.NewGuid();
        Pedido? salvo = null;
        _pedidoRepo.When(r => r.AddAsync(Arg.Any<Pedido>())).Do(ci => salvo = ci.Arg<Pedido>());

        var futuroSemFuso = DateTime.SpecifyKind(DateTime.UtcNow.AddDays(1), DateTimeKind.Unspecified);

        await Sut().ExecuteAsync(new CriarPedidoCommand(empresaId, AgendadoParaEm: futuroSemFuso));

        salvo.Should().NotBeNull();
        salvo!.AgendadoParaEm.Should().NotBeNull();
        salvo.AgendadoParaEm!.Value.Kind.Should().Be(DateTimeKind.Utc);
        await _uow.Received(1).CommitAsync();
    }

    [Fact]
    public async Task Criacao_grava_o_canal_informado_e_nao_o_confunde_com_a_origem()
    {
        // #409: canal é por onde a cliente pediu; origem é o sistema que gravou.
        Pedido? salvo = null;
        _pedidoRepo.When(r => r.AddAsync(Arg.Any<Pedido>())).Do(ci => salvo = ci.Arg<Pedido>());

        await Sut().ExecuteAsync(new CriarPedidoCommand(Guid.NewGuid(), Origem: "mobile", Canal: "whatsapp"));

        salvo!.Canal.Should().Be("whatsapp");
        salvo.Origem.Should().Be("mobile");
    }

    [Theory]
    [InlineData("iFood", "ifood-manual")]
    [InlineData("ifood", "ifood-manual")]
    [InlineData(" WhatsApp ", "whatsapp")]
    [InlineData("canal com espaço", null)]
    [InlineData("um-codigo-longo-demais-para-a-coluna", null)]
    public async Task Canal_do_pedido_manual_e_normalizado_e_ifood_fica_reservado_a_integracao(string digitado, string? esperado)
    {
        // #3970 (C1-4, D-1): "ifood" é o valor com que a integração marca o pedido do iFood; o lançamento à mão não o usa.
        Pedido? salvo = null;
        _pedidoRepo.When(r => r.AddAsync(Arg.Any<Pedido>())).Do(ci => salvo = ci.Arg<Pedido>());

        await Sut().ExecuteAsync(new CriarPedidoCommand(Guid.NewGuid(), Origem: "mobile", Canal: digitado));

        salvo!.Canal.Should().Be(esperado);
    }

    [Fact]
    public async Task PedidoAgendadoCriadoNoErp_GravaInicioPrevisto()
    {
        // #1230: pedido criado no ERP (ou pela sync do mobile) já nasce na fila; com agendamento, ganha
        // início previsto num segundo commit (a leitura da janela e dos itens vai ao banco).
        var empresaId = Guid.NewGuid();
        Pedido? salvo = null;
        _pedidoRepo.When(r => r.AddAsync(Arg.Any<Pedido>())).Do(ci => salvo = ci.Arg<Pedido>());
        _prazoQueries.ObterAsync(empresaId, Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(new PrazoPreparoPedidoLeitura(null, null, [null], TempoPreparoPadraoMinutos: 60, RespiroMinutos: 40));
        var entrega = DateTime.SpecifyKind(DateTime.UtcNow.Date.AddDays(2).AddHours(15), DateTimeKind.Utc);

        await Sut().ExecuteAsync(new CriarPedidoCommand(empresaId, AgendadoParaEm: entrega));

        salvo!.InicioPrevistoEm.Should().Be(entrega.AddMinutes(-100));
        await _uow.Received(2).CommitAsync();
    }

    // #2813 (B7): pedido feito sem internet no aparelho e sincronizado dias depois ganhava a data da sincronizacao,
    // e o dia do relatorio, o "ultimo pedido" do cliente e a fila andavam para hoje.
    [Fact]
    public async Task PedidoDoAparelho_PreservaADataEmQueFoiFeito()
    {
        Pedido? salvo = null;
        _pedidoRepo.When(r => r.AddAsync(Arg.Any<Pedido>())).Do(ci => salvo = ci.Arg<Pedido>());
        var feitoEm = DateTime.UtcNow.AddDays(-3);

        await Sut().ExecuteAsync(new CriarPedidoCommand(Guid.NewGuid(), Origem: "mobile", CriadoEmOriginal: feitoEm));

        salvo!.CriadoEm.Should().Be(feitoEm);
    }

    [Fact]
    public async Task PedidoDoAparelho_ComDataSemFusoVaiComoUtc()
    {
        Pedido? salvo = null;
        _pedidoRepo.When(r => r.AddAsync(Arg.Any<Pedido>())).Do(ci => salvo = ci.Arg<Pedido>());
        var feitoEm = DateTime.SpecifyKind(DateTime.UtcNow.AddDays(-40), DateTimeKind.Unspecified);

        await Sut().ExecuteAsync(new CriarPedidoCommand(Guid.NewGuid(), Origem: "mobile", CriadoEmOriginal: feitoEm));

        salvo!.CriadoEm.Kind.Should().Be(DateTimeKind.Utc);
        salvo.CriadoEm.Should().Be(DateTime.SpecifyKind(feitoEm, DateTimeKind.Utc));
    }

    [Fact]
    public async Task PedidoDoAparelho_ComRelogioAdiantadoNascePeloRelogioDoServidor()
    {
        Pedido? salvo = null;
        _pedidoRepo.When(r => r.AddAsync(Arg.Any<Pedido>())).Do(ci => salvo = ci.Arg<Pedido>());

        await Sut().ExecuteAsync(new CriarPedidoCommand(Guid.NewGuid(), Origem: "mobile", CriadoEmOriginal: DateTime.UtcNow.AddDays(2)));

        salvo!.CriadoEm.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromMinutes(1));
    }

    [Fact]
    public async Task PedidoDoConsole_SemDataOriginalNasceAgora()
    {
        Pedido? salvo = null;
        _pedidoRepo.When(r => r.AddAsync(Arg.Any<Pedido>())).Do(ci => salvo = ci.Arg<Pedido>());

        await Sut().ExecuteAsync(new CriarPedidoCommand(Guid.NewGuid()));

        salvo!.CriadoEm.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromMinutes(1));
    }

    [Fact]
    public async Task PedidoParaJa_NaoConsultaInicioPrevisto()
    {
        // #1230: sem agendamento e recém-criado (sem vaga), não há janela; o balcão não paga a consulta.
        await Sut().ExecuteAsync(new CriarPedidoCommand(Guid.NewGuid()));

        await _prazoQueries.DidNotReceiveWithAnyArgs().ObterAsync(default, default, default);
    }

    [Fact]
    public async Task DeveCriarPedido_SemAgendamento_QuandoAgendadoParaEmNull()
    {
        var empresaId = Guid.NewGuid();

        var result = await Sut().ExecuteAsync(new CriarPedidoCommand(empresaId));

        result.AgendadoParaEm.Should().BeNull();
        await _uow.Received(1).CommitAsync();
    }

    [Fact]
    public async Task DeveLancarValidation_QuandoAgendadoNoPassado()
    {
        var empresaId = Guid.NewGuid();
        var passadoSemFuso = DateTime.SpecifyKind(DateTime.UtcNow.AddDays(-1), DateTimeKind.Unspecified);

        var act = () => Sut().ExecuteAsync(new CriarPedidoCommand(empresaId, AgendadoParaEm: passadoSemFuso));

        await act.Should().ThrowAsync<UseCaseValidationException>().WithMessage("*futuro*");
        await _uow.DidNotReceive().CommitAsync();
    }

    // ── Itens: cenários absurdos (não podem virar 500) ─────────────────────────

    [Fact]
    public async Task DeveLancarValidation_QuandoItemComQuantidadeZeroOuNegativa()
    {
        var empresaId = Guid.NewGuid();
        var cmd = new CriarPedidoCommand(empresaId, Itens: new[]
        {
            new CriarPedidoItemInput("Pão", Quantidade: 0m, PrecoUnitario: 5m),
        });

        var act = () => Sut().ExecuteAsync(cmd);

        await act.Should().ThrowAsync<UseCaseValidationException>();
        await _uow.DidNotReceive().CommitAsync();
    }

    [Fact]
    public async Task DeveLancarValidation_QuandoItemComPrecoNegativo()
    {
        var empresaId = Guid.NewGuid();
        var cmd = new CriarPedidoCommand(empresaId, Itens: new[]
        {
            new CriarPedidoItemInput("Pão", Quantidade: 1m, PrecoUnitario: -5m),
        });

        var act = () => Sut().ExecuteAsync(cmd);

        await act.Should().ThrowAsync<UseCaseValidationException>();
        await _uow.DidNotReceive().CommitAsync();
    }

    [Fact]
    public async Task DeveLancarValidation_QuandoItemComPrecoZero()
    {
        // PED-01: item de pedido "grátis" (preço 0) é rejeitado na origem — impede
        // pedido entregue com Total R$0. (Frete grátis é item de sistema do checkout
        // storefront, que não passa por CriarPedido.)
        var empresaId = Guid.NewGuid();
        var cmd = new CriarPedidoCommand(empresaId, Itens: new[]
        {
            new CriarPedidoItemInput("Pão", Quantidade: 1m, PrecoUnitario: 0m),
        });

        var act = () => Sut().ExecuteAsync(cmd);

        await act.Should().ThrowAsync<UseCaseValidationException>();
        await _uow.DidNotReceive().CommitAsync();
    }

    [Fact]
    public async Task DeveLancarValidation_QuandoItemSemNome()
    {
        var empresaId = Guid.NewGuid();
        var cmd = new CriarPedidoCommand(empresaId, Itens: new[]
        {
            new CriarPedidoItemInput("   ", Quantidade: 1m, PrecoUnitario: 5m),
        });

        var act = () => Sut().ExecuteAsync(cmd);

        await act.Should().ThrowAsync<UseCaseValidationException>();
        await _uow.DidNotReceive().CommitAsync();
    }

    [Fact]
    public async Task DeveLancarValidation_QuandoProdutoDoItemNaoPertenceAEmpresa()
    {
        // Cross-tenant: item referencia ProdutoId que não existe nesta empresa.
        var empresaId = Guid.NewGuid();
        // _produtoRepo.GetByIdAsync(...) não configurado → null → deve barrar.
        var cmd = new CriarPedidoCommand(empresaId, Itens: new[]
        {
            new CriarPedidoItemInput("Farinha", Quantidade: 1m, PrecoUnitario: 5m, ProdutoId: Guid.NewGuid()),
        });

        var act = () => Sut().ExecuteAsync(cmd);

        await act.Should().ThrowAsync<UseCaseValidationException>().WithMessage("*empresa*");
        await _uow.DidNotReceive().CommitAsync();
    }

    [Fact]
    public async Task DeveLancarValidation_QuandoClienteInexistente()
    {
        var empresaId = Guid.NewGuid();
        // _clienteRepo.GetByIdAsync(empresaId, id) não configurado → null.
        var cmd = new CriarPedidoCommand(empresaId, ClienteId: Guid.NewGuid());

        var act = () => Sut().ExecuteAsync(cmd);

        await act.Should().ThrowAsync<UseCaseValidationException>().WithMessage("*liente*");
        await _uow.DidNotReceive().CommitAsync();
    }

    [Fact]
    public async Task DeveRecalcularTotal_ComMultiplosItens()
    {
        var empresaId = Guid.NewGuid();
        Pedido? salvo = null;
        _pedidoRepo.When(r => r.AddAsync(Arg.Any<Pedido>())).Do(ci => salvo = ci.Arg<Pedido>());

        var cmd = new CriarPedidoCommand(empresaId, Itens: new[]
        {
            new CriarPedidoItemInput("Pão",   Quantidade: 2m, PrecoUnitario: 10m), // 20
            new CriarPedidoItemInput("Leite", Quantidade: 3m, PrecoUnitario: 5m),  // 15
        });

        await Sut().ExecuteAsync(cmd);

        salvo.Should().NotBeNull();
        salvo!.Itens.Should().HaveCount(2);
        ((decimal)salvo.Total).Should().Be(35m);
        await _uow.Received(1).CommitAsync();
    }

    [Fact]
    public async Task DeveAplicarSnapshotAdHoc_QuandoSemCliente()
    {
        var empresaId = Guid.NewGuid();
        Pedido? salvo = null;
        _pedidoRepo.When(r => r.AddAsync(Arg.Any<Pedido>())).Do(ci => salvo = ci.Arg<Pedido>());

        var cmd = new CriarPedidoCommand(empresaId,
            ClienteNomeAdHoc: "Maria", ClienteAptAdHoc: "101", ClienteTelefoneAdHoc: "11999990000");

        await Sut().ExecuteAsync(cmd);

        salvo.Should().NotBeNull();
        salvo!.ClienteId.Should().BeNull();
        salvo.ClienteNome.Should().Be("Maria");
        salvo.ClienteApt.Should().Be("101");
        salvo.ClienteTelefone.Should().Be("11999990000");
        await _uow.Received(1).CommitAsync();
    }
}
