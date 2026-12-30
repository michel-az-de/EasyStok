using EasyStock.Application.Tests.Helpers;
using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Atendimento;
using EasyStock.Application.Ports.Output.Integration;
using EasyStock.Application.Ports.Output.Pagamentos;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Ports.Output.Persistence.Pagamentos;
using EasyStock.Application.Services.Atendimento;
using EasyStock.Application.Services.Storefront;
using EasyStock.Application.Tests.Services.Atendimento;
using EasyStock.Application.Tests.Services.Pedidos;
using EasyStock.Application.Tests.Services.Storefront;
using EasyStock.Application.UseCases.Atendimento;
using EasyStock.Application.UseCases.Atendimento.Endereco;
using EasyStock.Application.UseCases.AdicionarClienteEndereco;
using EasyStock.Application.UseCases.Pedidos.Cobranca;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Entities.Pagamentos;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Domain.Exceptions.Storefront;
using EasyStock.Domain.Sales;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute.ExceptionExtensions;

namespace EasyStock.Application.Tests.UseCases.Atendimento;

/// <summary>
/// S48: o cliente marca o pedido no cardápio do site pelo link da conversa; o pedido nasce pelo
/// caminho da conversa (S10), fica vinculado a ela com o resumo e segue para a cobrança (S11).
/// </summary>
public class CriarPedidoPeloCardapioConversaUseCaseTests
{
    private static readonly DateTime Agora = DateTime.UtcNow;

    private sealed class Cenario
    {
        public CheckoutCoreServiceTests.Cenario Checkout { get; } = new();
        public LinkCardapioConversaServiceTests.RepositorioEmMemoria Links { get; } = new();
        public LinkCardapioConversaService LinkService { get; }
        public Cliente Cliente { get; }
        public ClienteEndereco Endereco { get; }
        public Conversa Conversa { get; }
        public IConversaRepository ConversaRepo { get; } = Substitute.For<IConversaRepository>();
        public ITenantContextAccessor Tenant { get; } = Substitute.For<ITenantContextAccessor>();
        public List<Mensagem> Mensagens { get; } = new();
        public List<CobrancaPedido> Cobrancas { get; } = new();
        public IUnitOfWork Uow { get; } = Substitute.For<IUnitOfWork>();
        public IOperacaoEventPublisher Eventos { get; } = Substitute.For<IOperacaoEventPublisher>();
        public IMercadoPagoClient Mp { get; } = Substitute.For<IMercadoPagoClient>();
        public IPedidoRepository Pedidos { get; } = Substitute.For<IPedidoRepository>();

        /// <summary>Ordem observada: "mensagem" (resumo gravado), "commit" e "evento:&lt;nome&gt;".</summary>
        public List<string> Linha { get; } = new();
        public List<(string Nome, object Payload)> Publicados { get; } = new();
        public CriarPedidoPeloCardapioConversaUseCase UseCase { get; }
        public Guid EmpresaId => Checkout.Storefront.EmpresaId;

        public Cenario()
        {
            Cliente = new Cliente { Id = Guid.NewGuid(), EmpresaId = EmpresaId, Nome = "Maria" };
            Endereco = new ClienteEndereco { Id = Guid.NewGuid(), ClienteId = Cliente.Id, Cep = "01310-100", Padrao = true };
            Cliente.Enderecos.Add(Endereco);
            var clienteRepo = Substitute.For<IClienteRepository>();
            clienteRepo.GetByIdWithDetailsAsync(EmpresaId, Cliente.Id).Returns(Cliente);
            clienteRepo.GetByIdAsync(EmpresaId, Cliente.Id).Returns(Cliente);
            clienteRepo.When(r => r.AddEnderecoAsync(Arg.Any<ClienteEndereco>())).Do(ci => Cliente.Enderecos.Add(ci.Arg<ClienteEndereco>()));

            Conversa = Conversa.Abrir(EmpresaId, "5511999998888", Agora, "Maria", Cliente.Id);
            ConversaRepo.ObterPorIdAsync(EmpresaId, Conversa.Id, Arg.Any<CancellationToken>()).Returns(Conversa);
            ConversaRepo.ObterPorIdComLockAsync(EmpresaId, Conversa.Id, Arg.Any<CancellationToken>()).Returns(Conversa);
            ConversaRepo.When(r => r.AddMensagemAsync(Arg.Any<Mensagem>(), Arg.Any<CancellationToken>()))
                .Do(ci => { Mensagens.Add(ci.Arg<Mensagem>()); Linha.Add("mensagem"); });
            Uow.When(u => u.CommitAsync()).Do(_ => Linha.Add("commit"));
            Eventos.When(e => e.PublicarAsync(Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<object>(), Arg.Any<CancellationToken>()))
                .Do(ci =>
                {
                    Linha.Add("evento:" + ci.ArgAt<string>(0));
                    Publicados.Add((ci.ArgAt<string>(0), ci.ArgAt<object>(2)));
                });

            var cobrancaRepo = Substitute.For<ICobrancaPedidoRepository>();
            cobrancaRepo.ListarDoPedidoAsync(Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>())
                .Returns(_ => Cobrancas.ToList());
            cobrancaRepo.When(r => r.AddAsync(Arg.Any<CobrancaPedido>(), Arg.Any<CancellationToken>()))
                .Do(ci => Cobrancas.Add(ci.Arg<CobrancaPedido>()));

            Mp.CriarPreferenceAsync(Arg.Any<CriarPreferenceCommand>(), Arg.Any<CancellationToken>())
                .Returns(new PreferenceCriadaResult("pref-1", "https://mp.test/pref-1"));

            var gerar = new GerarCobrancaPedidoUseCase(Pedidos, Checkout.StorefrontRepo,
                cobrancaRepo, Mp, Checkout.Servico(), Uow, TimeProvider.System, NullLogger<GerarCobrancaPedidoUseCase>.Instance, SaldoComBaixaDaConta.SemEstorno(Pedidos));
            var trocar = new TrocarFormaPagamentoPedidoUseCase(Checkout.PedidoRepo, cobrancaRepo, gerar,
                new AvisoCobrancaConversa(ConversaRepo, new ResolvedorCanal([]), Uow, NullLogger<AvisoCobrancaConversa>.Instance),
                Substitute.For<IPublicadorEventoIntegracao>(), Mp, Uow, TimeProvider.System,
                NullLogger<TrocarFormaPagamentoPedidoUseCase>.Instance, new EasyStock.Application.Services.Pedidos.CalculadoraInicioPrevistoPedido(Substitute.For<EasyStock.Application.Ports.Output.Persistence.IPrazoPreparoPedidoQueries>()), Substitute.For<IOperacaoEventPublisher>(), QuitacaoPedidoTeste.Criar(Substitute.For<IPedidoRepository>()), Substitute.For<IConferenciaPagamentoPedido>(), SaldoComBaixaDaConta.SemEstorno());

            LinkService = new LinkCardapioConversaService(Links,
                Checkout.StorefrontRepo, new ConfigurationBuilder().Build());

            UseCase = new CriarPedidoPeloCardapioConversaUseCase(
                LinkService, Tenant, ConversaRepo, clienteRepo,
                Checkout.CriarPedidoAtendimento(ConversaRepo, clienteRepo, Uow, Pedidos),
                gerar, trocar, Eventos, Uow, TimeProvider.System,
                NullLogger<CriarPedidoPeloCardapioConversaUseCase>.Instance,
                new ConfirmarEnderecoClienteUseCase(clienteRepo, Uow,
                    new AdicionarClienteEnderecoUseCase(clienteRepo, Uow, NullLogger<AdicionarClienteEnderecoUseCase>.Instance)));
        }

        public async Task<string> GerarTokenAsync() =>
            (await LinkService.GerarAsync(EmpresaId, Conversa.Id, Agora)).Token;

        public CriarPedidoPeloCardapioConversaInput Input(string token, int quantidade = 2) => new(
            Token: token,
            Itens: new List<ItemPedidoCheckout> { new(Checkout.CardapioItemId, quantidade, "sem granulado") },
            JanelaId: Checkout.JanelaId,
            DataEntrega: Checkout.DataEntrega);
    }

    /// <summary>#4072: o pedido que o cliente fecha pelo link não leva o evento de criação, que é o da equipe.</summary>
    [Fact]
    public async Task PedidoDoCliente_NaoLevaEventoDeCriacao()
    {
        var c = new Cenario();

        await c.UseCase.ExecuteAsync(c.Input(await c.GerarTokenAsync()));

        await c.Pedidos.DidNotReceive().AddEventoAsync(Arg.Is<PedidoEvento>(e => e.Tipo == PedidoEvento.TipoCriado));
    }

    [Fact]
    public async Task VinculaAConversa()
    {
        var c = new Cenario();
        var token = await c.GerarTokenAsync();

        var resultado = await c.UseCase.ExecuteAsync(c.Input(token));

        c.Tenant.Received().SetCurrentTenant(c.EmpresaId);
        c.Conversa.PedidoEmAndamentoId.Should().Be(resultado.PedidoId);

        var resumo = c.Mensagens.Should().ContainSingle().Subject;
        resumo.ConversaId.Should().Be(c.Conversa.Id);
        resumo.Autor.Should().Be(AutorMensagem.Sistema);
        resumo.Direcao.Should().Be(DirecaoMensagem.Saida);
        resumo.ExternoId.Should().BeNull("é nota para a operadora, não sai para o cliente");
        resumo.Texto.Should().Contain("cardápio").And.Contain("2x Brigadeiro").And.Contain("25,00");

        resultado.Total.Should().Be(25m);
        resultado.Forma.Should().Be(TrocarFormaPagamentoPedidoUseCase.FormaOnline);
        resultado.LinkPagamento.Should().Be("https://mp.test/pref-1");
        c.Cobrancas.Should().ContainSingle().Which.ConversaId.Should().Be(c.Conversa.Id);
        c.Links.Links.Single().UsadoEm.Should().NotBeNull();
    }

    [Fact]
    public async Task Endereco_completo_do_site_e_confirmado_no_cliente_da_conversa()
    {
        var c = new Cenario();
        var token = await c.GerarTokenAsync();
        var endereco = new EnderecoCheckout("01310100", "Avenida Paulista", "120", "Bela Vista", "São Paulo", "SP", "apto 3");
        var r = await c.UseCase.ExecuteAsync(c.Input(token) with { Endereco = endereco });
        c.Cliente.Enderecos.Should().Contain(e => e.Logradouro == "Avenida Paulista" && e.Numero == "120" && e.Complemento == "apto 3");
        c.Checkout.PedidosAdicionados.Single(p => p.Id == r.PedidoId).Observacoes.Should().Contain("Avenida Paulista, 120, apto 3");
    }

    [Fact]
    public async Task TokenJaUsado_RecusaSemCriarPedido()
    {
        var c = new Cenario();
        var token = await c.GerarTokenAsync();
        await c.UseCase.ExecuteAsync(c.Input(token));
        c.Checkout.VagaRepo.ClearReceivedCalls();

        var act = () => c.UseCase.ExecuteAsync(c.Input(token));

        await act.Should().ThrowAsync<LinkCardapioConversaIndisponivelException>();
        await c.Checkout.VagaRepo.DidNotReceiveWithAnyArgs().OcuparAsync(default, default, default, default);
    }

    [Fact]
    public async Task TetoDaEquipeInformadoNaEntrada_ChegaAoNucleo()
    {
        var c = new Cenario();
        var token = await c.GerarTokenAsync();

        var r = await c.UseCase.ExecuteAsync(c.Input(token, quantidade: 120) with
        {
            TetoPorItem = EasyStock.Application.Services.Storefront.CheckoutCoreService.QuantidadeMaximaPorItemDaEquipe,
        });

        c.Conversa.PedidoEmAndamentoId.Should().Be(r.PedidoId);
    }

    // #3499: o link do cliente segue em 99, na linha e na soma do mesmo prato.
    [Theory]
    [InlineData(new[] { 100 })]
    [InlineData(new[] { 60, 60 })]
    public async Task ClienteSegueComTetoDe99(int[] quantidades)
    {
        var c = new Cenario();
        var token = await c.GerarTokenAsync();

        var act = () => c.UseCase.ExecuteAsync(c.Input(token) with
        {
            Itens = quantidades.Select(q => new ItemPedidoCheckout(c.Checkout.CardapioItemId, q)).ToList(),
        });

        await act.Should().ThrowAsync<EasyStock.Domain.Exceptions.RegraDeDominioVioladaException>().WithMessage("*até 99.*");
        c.Checkout.PedidosAdicionados.Should().BeEmpty();
    }

    [Fact]
    public async Task ConversaEncerrada_Recusa()
    {
        var c = new Cenario();
        var token = await c.GerarTokenAsync();
        c.Conversa.Encerrar(Agora);

        var act = () => c.UseCase.ExecuteAsync(c.Input(token));

        await act.Should().ThrowAsync<LinkCardapioConversaIndisponivelException>();
        c.Links.Links.Single().UsadoEm.Should().BeNull();
    }

    [Fact]
    public async Task CarrinhoRecusado_DevolveOLinkParaCorrigir()
    {
        var c = new Cenario();
        var token = await c.GerarTokenAsync();

        var act = () => c.UseCase.ExecuteAsync(c.Input(token) with { JanelaId = Guid.NewGuid() });

        await act.Should().ThrowAsync<RegraDeDominioVioladaException>();
        c.Links.Links.Single().UsadoEm.Should().BeNull();
        c.Mensagens.Should().BeEmpty();
    }

    /// <summary>#3812: o link da conversa recusa frete recotado (R$ 5,00) acima do que o cliente viu, sem pedido nem vaga.</summary>
    [Fact]
    public async Task FreteRecotadoMaiorQueOVisto_RecusaSemPedidoNemVagaEDevolveOLink()
    {
        var c = new Cenario();
        var token = await c.GerarTokenAsync();

        var act = () => c.UseCase.ExecuteAsync(c.Input(token) with { FreteVisto = 4.99m });

        (await act.Should().ThrowAsync<FreteAlteradoCheckoutException>()).Which.Frete.Should().Be(5m);
        await c.Checkout.VagaRepo.DidNotReceiveWithAnyArgs().OcuparAsync(default, default, default, default);
        c.Checkout.PedidosAdicionados.Should().BeEmpty();
        c.Links.Links.Single().UsadoEm.Should().BeNull("o cliente reenvia com o frete novo pelo mesmo link");

        var novo = await c.UseCase.ExecuteAsync(c.Input(token) with { FreteVisto = 5m });

        novo.PedidoId.Should().NotBeEmpty();
        c.Checkout.PedidosAdicionados.Should().ContainSingle();
    }

    [Theory]
    [InlineData(5.00)]
    [InlineData(7.50)]
    [InlineData(null)]
    public async Task FreteRecotadoNaoMaiorQueOVistoOuSemCampo_CriaPedido(double? visto)
    {
        var c = new Cenario();
        var token = await c.GerarTokenAsync();

        await c.UseCase.ExecuteAsync(c.Input(token) with { FreteVisto = visto is null ? null : (decimal)visto });

        c.Checkout.PedidosAdicionados.Should().ContainSingle();
    }

    [Fact]
    public async Task FormaInvalida_Recusa()
    {
        var c = new Cenario();
        var token = await c.GerarTokenAsync();

        var act = () => c.UseCase.ExecuteAsync(c.Input(token) with { Forma = "boleto" });

        await act.Should().ThrowAsync<UseCaseValidationException>();
        c.Links.Links.Single().UsadoEm.Should().BeNull();
    }

    [Fact]
    public async Task AvisaOConsoleDepoisDoCommit()
    {
        var c = new Cenario();
        var token = await c.GerarTokenAsync();

        var resultado = await c.UseCase.ExecuteAsync(c.Input(token));

        var resumo = c.Mensagens.Single();
        var pedido = c.Publicados.Should().ContainSingle(p => p.Nome == EventosOperacao.ConversaPedidoPelaPagina)
            .Subject.Payload.Should().BeOfType<ConversaPedidoPelaPaginaOperacao>().Subject;
        pedido.Should().Be(new ConversaPedidoPelaPaginaOperacao(c.Conversa.Id, resultado.PedidoId,
            resultado.PedidoId.ToString("N")[..8].ToUpperInvariant(), 25m));
        c.Publicados.Should().ContainSingle(p => p.Nome == EventosOperacao.ConversaMensagemRecebida)
            .Which.Payload.Should().BeEquivalentTo(new { conversaId = c.Conversa.Id, mensagemId = resumo.Id });
        await c.Eventos.Received().PublicarAsync(Arg.Any<string>(), c.EmpresaId, Arg.Any<object>(), Arg.Any<CancellationToken>());

        var gravouResumo = c.Linha.IndexOf("mensagem");
        var commitDoResumo = c.Linha.IndexOf("commit", gravouResumo);
        commitDoResumo.Should().BePositive("o resumo é gravado num commit");
        c.Linha.FindIndex(l => l.StartsWith("evento:")).Should().BeGreaterThan(commitDoResumo,
            "evento de UI só sai depois do commit");
    }

    [Fact]
    public async Task CommitFalho_NaoAvisaOConsole()
    {
        var c = new Cenario();
        var token = await c.GerarTokenAsync();
        var commits = 0;
        c.Uow.CommitAsync().Returns(_ => ++commits == 1
            ? Task.FromResult(1)
            : Task.FromException<int>(new InvalidOperationException("banco caiu")));

        var act = () => c.UseCase.ExecuteAsync(c.Input(token));

        await act.Should().ThrowAsync<InvalidOperationException>();
        await c.Eventos.DidNotReceiveWithAnyArgs().PublicarAsync(default!, default, default!, default);
    }

    [Fact]
    public async Task PedidoEResumo_NaMesmaTransacao()
    {
        // #2368: com dois commits, uma falha no segundo deixava o pedido criado sem o resumo na conversa.
        var c = new Cenario();
        var token = await c.GerarTokenAsync();
        var profundidade = 0;
        c.Uow.ExecuteInTransactionSemRetryAsync(Arg.Any<Func<CancellationToken, Task<PedidoReservado>>>(), Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                if (profundidade++ == 0) c.Linha.Add("tx:abre");
                try { return await call.Arg<Func<CancellationToken, Task<PedidoReservado>>>()(call.Arg<CancellationToken>()); }
                finally { if (--profundidade == 0) c.Linha.Add("tx:fecha"); }
            });

        await c.UseCase.ExecuteAsync(c.Input(token));

        var abre = c.Linha.IndexOf("tx:abre");
        var fecha = c.Linha.IndexOf("tx:fecha");
        c.Linha.IndexOf("mensagem").Should().BeGreaterThan(abre).And.BeLessThan(fecha,
            "o resumo é gravado na mesma transação que cria o pedido");
        c.Linha.Count(l => l == "tx:abre").Should().Be(1);
    }

    [Fact]
    public async Task ResumoFalha_DevolveOLink()
    {
        var c = new Cenario();
        var token = await c.GerarTokenAsync();
        c.ConversaRepo.AddMensagemAsync(Arg.Any<Mensagem>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException(new InvalidOperationException("banco caiu")));

        var act = () => c.UseCase.ExecuteAsync(c.Input(token));

        await act.Should().ThrowAsync<InvalidOperationException>();
        c.Links.Links.Single().UsadoEm.Should().BeNull("o pedido foi desfeito junto, o cliente reenvia pelo mesmo link");
    }

    [Fact]
    public async Task AvisoAoConsoleFalha_PedidoSegue()
    {
        var c = new Cenario();
        var token = await c.GerarTokenAsync();
        c.Eventos.PublicarAsync(Arg.Any<string>(), Arg.Any<Guid>(), Arg.Any<object>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException(new InvalidOperationException("broker fora")));

        var resultado = await c.UseCase.ExecuteAsync(c.Input(token));

        resultado.LinkPagamento.Should().Be("https://mp.test/pref-1");
        c.Conversa.PedidoEmAndamentoId.Should().Be(resultado.PedidoId);
    }

    [Fact]
    public async Task MercadoPagoFora_DesfazPedidoEVagaEDevolveOLink()
    {
        // #1301: o site recebe 503; sem desfazer, o pedido ficava sem cobrança e a vaga presa.
        var c = new Cenario();
        var token = await c.GerarTokenAsync();
        c.Mp.CriarPreferenceAsync(Arg.Any<CriarPreferenceCommand>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new HttpRequestException("500"));

        var act = () => c.UseCase.ExecuteAsync(c.Input(token));

        await act.Should().ThrowAsync<MercadoPagoIndisponivelException>();
        var pedido = c.Checkout.PedidosAdicionados.Should().ContainSingle().Subject;
        pedido.Status.Should().Be(StatusPedidoMapper.Cancelado);
        await c.Checkout.VagaRepo.Received(1).LiberarPorPedidoAsync(Arg.Any<Guid>(), 
            pedido.Id, Arg.Is<string>(m => m.Contains("mercado_pago_indisponivel")), Arg.Any<CancellationToken>());
        c.Links.Links.Single().UsadoEm.Should().BeNull("o cliente reenvia o carrinho pelo mesmo link");
    }

    // #3478: na entrega, a cobrança que não grava deixava o link gasto e a vaga presa.
    [Fact]
    public async Task NaEntregaQueNaoGrava_DesfazPedidoEDevolveOLink()
    {
        var c = new Cenario();
        var token = await c.GerarTokenAsync();
        c.Uow.SetupExecuteInTransactionSemRetry<bool>();
        c.Pedidos.GetByIdWithDetailsAsync(c.EmpresaId, Arg.Any<Guid>())
            .Returns(ci => c.Checkout.PedidosAdicionados.FirstOrDefault(p => p.Id == ci.ArgAt<Guid>(1)));
        c.Uow.ExecuteInTransactionSemRetryAsync(
                Arg.Any<Func<CancellationToken, Task<(CobrancaPedidoResult, Guid?, string?, PedidoMudouStatusOperacao?, ImpressaoPendenteOperacao?)>>>(),
                Arg.Any<CancellationToken>())
            .Returns(Task.FromException<(CobrancaPedidoResult, Guid?, string?, PedidoMudouStatusOperacao?, ImpressaoPendenteOperacao?)>(
                new InvalidOperationException("banco caiu")));

        var act = () => c.UseCase.ExecuteAsync(c.Input(token) with { Forma = TrocarFormaPagamentoPedidoUseCase.FormaNaEntrega });

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("banco caiu");
        c.Checkout.PedidosAdicionados.Should().ContainSingle().Which.Status.Should().Be(StatusPedidoMapper.Cancelado);
        c.Links.Links.Single().UsadoEm.Should().BeNull("o cliente reenvia o carrinho pelo mesmo link");
    }

    // #3478: com o desfazer falho o pedido segue vivo; devolver o link deixaria o reenvio criar o segundo.
    [Fact]
    public async Task DesfazerQueFalha_NaoDevolveOLink()
    {
        var c = new Cenario();
        var token = await c.GerarTokenAsync();
        c.Mp.CriarPreferenceAsync(Arg.Any<CriarPreferenceCommand>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new HttpRequestException("500"));
        c.Checkout.VagaRepo.LiberarPorPedidoAsync(Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("banco fora"));

        var act = () => c.UseCase.ExecuteAsync(c.Input(token));

        await act.Should().ThrowAsync<MercadoPagoIndisponivelException>();
        c.Links.Links.Single().UsadoEm.Should().NotBeNull();
    }

    [Fact]
    public async Task ConversaSemClienteLigado_NaoCriaPedidoPelaComanda()
    {
        // #3651: o pedido da conferência do site nasce sem cliente por criar_pedido; a comanda exige cliente e recusa limpo.
        var c = new Cenario();
        var token = await c.GerarTokenAsync();
        c.Conversa.CorrigirVinculoCliente(null, c.Conversa.VinculoRevisao);

        await c.UseCase.Invoking(u => u.ExecuteAsync(c.Input(token))).Should().ThrowAsync<RegraDeDominioVioladaException>();

        c.Checkout.PedidosAdicionados.Should().BeEmpty();
    }
}
