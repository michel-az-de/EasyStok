using EasyStock.Api.Controllers;
using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Ports.Output.Persistence.Pagamentos;
using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Api.Http;
using EasyStock.Application.UseCases.Atendimento;
using EasyStock.Application.UseCases.Atendimento.Comanda;
using EasyStock.Application.UseCases.Storefront.Agendamento;
using EasyStock.Application.UseCases.Storefront.Menu;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums;
using EasyStock.Domain.Exceptions;
using EasyStock.Domain.Exceptions.Storefront;
using EasyStock.Domain.Sales;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using StorefrontEntity = EasyStock.Domain.Entities.Storefront.Storefront;

namespace EasyStock.Api.UnitTests.Controllers;

/// <summary>
/// Comanda do console (F03): a empresa vem do token; conversa de outra empresa é 404 e gerar pedido
/// exige a permissão de atender. O caminho feliz do pedido e da cobrança está nos testes do use case.
/// </summary>
public class AtendimentoComandaControllerTests
{
    private readonly Guid _empresaId = Guid.NewGuid();
    private readonly IConversaRepository _conversas = Substitute.For<IConversaRepository>();
    private readonly IPedidoRepository _pedidos = Substitute.For<IPedidoRepository>();
    private readonly IStorefrontRepository _storefronts = Substitute.For<IStorefrontRepository>();
    private readonly ICardapioItemRepository _cardapio = Substitute.For<ICardapioItemRepository>();
    private readonly ICurrentUserAccessor _currentUser = Substitute.For<ICurrentUserAccessor>();
    private readonly AtendimentoComandaController _controller;

    public AtendimentoComandaControllerTests()
    {
        _currentUser.EmpresaId.Returns(_empresaId);
        _currentUser.UsuarioId.Returns(Guid.NewGuid());
        _currentUser.TemPermissao(Permissao.AtenderConversas).Returns(true);

        var listarJanelas = new ListarJanelasDisponiveisUseCase(_storefronts, Substitute.For<IJanelaEntregaRepository>(),
            Substitute.For<IBloqueioEntregaRepository>(), Substitute.For<IVagaOcupadaRepository>(),
            Substitute.For<IFreteZonaRepository>(), TimeProvider.System);

        _controller = new AtendimentoComandaController(
            new ListarCardapioComandaUseCase(_storefronts,
                new ListarCardapioPublicoUseCase(_storefronts, _cardapio, Substitute.For<IItemEstoqueRepository>(),
                    NullLogger<ListarCardapioPublicoUseCase>.Instance)),
            new ListarJanelasAtendimentoUseCase(_storefronts, _cardapio, Substitute.For<IConfiguracaoAtendimentoRepository>(), listarJanelas),
            new ObterPedidoConversaUseCase(_conversas, _pedidos, Substitute.For<ICobrancaPedidoRepository>(), Substitute.For<IVagaOcupadaRepository>(), SaldoDeTeste.SemEstorno(_pedidos)),
            // Os casos daqui param antes do núcleo do checkout e da cobrança.
            new GerarPedidoConversaUseCase(_conversas, Substitute.For<IClienteRepository>(),
                null!, null!, null!, null!, TimeProvider.System),
            new SimularPedidoConversaUseCase(_conversas, Substitute.For<IClienteRepository>(),
                Substitute.For<IConfiguracaoAtendimentoRepository>(), null!, TimeProvider.System),
            _currentUser);
    }

    private Conversa ConversaDaEmpresa(Guid empresaId)
    {
        var conversa = Conversa.Abrir(empresaId, "5511999998888", DateTime.UtcNow.AddMinutes(-5), "Maria", Guid.NewGuid());
        _conversas.ObterPorIdAsync(empresaId, conversa.Id, Arg.Any<CancellationToken>()).Returns(conversa);
        return conversa;
    }

    private static GerarPedidoConversaBody Comanda(Conversa? conversa = null)
    {
        conversa ??= Conversa.Abrir(Guid.NewGuid(), "5511999998888", DateTime.UtcNow, clienteId: Guid.NewGuid());
        return new([new ItemComandaBody(Guid.NewGuid(), 1)], Guid.NewGuid(), DateOnly.FromDateTime(DateTime.UtcNow.AddDays(1)),
            ClienteId: conversa.ClienteId, VinculoRevisao: conversa.VinculoRevisao);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GerarPedidoSemSnapshotCompletoRecusaAntesDeConsultar(bool semCliente)
    {
        var conversa = ConversaDaEmpresa(_empresaId);
        var corpo = Comanda(conversa);
        corpo = semCliente ? corpo with { ClienteId = null } : corpo with { VinculoRevisao = null };
        _conversas.ClearReceivedCalls();

        var resultado = await _controller.GerarPedido(conversa.Id, corpo);

        resultado.Should().BeOfType<BadRequestObjectResult>();
        _conversas.ReceivedCalls().Should().BeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GerarPedidoComSnapshotAnteriorRecusaAntesDeResolverNovoCliente(bool mesmaPessoa)
    {
        var conversa = ConversaDaEmpresa(_empresaId);
        var corpo = Comanda(conversa);
        conversa.CorrigirVinculoCliente(null, conversa.VinculoRevisao);
        conversa.CorrigirVinculoCliente(mesmaPessoa ? corpo.ClienteId : Guid.NewGuid(), conversa.VinculoRevisao);

        var resultado = await _controller.GerarPedido(conversa.Id, corpo);

        resultado.Should().BeOfType<ConflictObjectResult>().Which.Value.Should().BeOfType<ApiErrorResponse>()
            .Which.Error.Code.Should().Be("VINCULO_CLIENTE_ALTERADO");
    }

    [Fact]
    public async Task PedidoDeConversaDeOutraEmpresaDevolve404()
    {
        var alheia = ConversaDaEmpresa(Guid.NewGuid());
        var pedido = new Pedido { Id = Guid.NewGuid(), EmpresaId = alheia.EmpresaId, Status = StatusPedidoMapper.AguardandoPagamento };
        alheia.DefinirPedidoEmAndamento(pedido.Id);
        _pedidos.GetByIdWithDetailsAsync(alheia.EmpresaId, pedido.Id).Returns(pedido);

        var resultado = await _controller.Pedido(alheia.Id);

        resultado.Should().BeOfType<NotFoundObjectResult>();
    }

    [Fact]
    public async Task GerarPedidoEmConversaDeOutraEmpresaDevolve404()
    {
        var alheia = ConversaDaEmpresa(Guid.NewGuid());

        var resultado = await _controller.GerarPedido(alheia.Id, Comanda(alheia));

        resultado.Should().BeOfType<NotFoundObjectResult>();
    }

    [Fact]
    public async Task GerarPedidoSemPermissaoDeAtenderDevolve403()
    {
        var conversa = ConversaDaEmpresa(_empresaId);
        _currentUser.TemPermissao(Permissao.AtenderConversas).Returns(false);

        var resultado = await _controller.GerarPedido(conversa.Id, Comanda(conversa));

        resultado.Should().BeOfType<ForbidResult>();
    }

    [Fact]
    public async Task SimularPedidoEmConversaDeOutraEmpresaDevolve404()
    {
        var alheia = ConversaDaEmpresa(Guid.NewGuid());

        var resultado = await _controller.SimularPedido(alheia.Id, new SimularPedidoConversaBody(Comanda().Itens, Guid.NewGuid(), Comanda().DataEntrega));

        resultado.Should().BeOfType<NotFoundObjectResult>();
    }

    [Fact]
    public async Task SimularPedidoNaoExigeAPermissaoDeAtender_SoLe()
    {
        // A simulação só lê: sem AtenderConversas a conversa da empresa chega ao caso de uso (aqui para na vitrine
        // inexistente), em vez de 403.
        var conversa = ConversaDaEmpresa(_empresaId);
        _currentUser.TemPermissao(Permissao.AtenderConversas).Returns(false);

        var resultado = await _controller.SimularPedido(conversa.Id, new SimularPedidoConversaBody(Comanda().Itens, Guid.NewGuid(), Comanda().DataEntrega));

        resultado.Should().NotBeOfType<ForbidResult>();
    }

    [Fact]
    public async Task SimularPedidoComComandaVaziaDevolve400()
    {
        var conversa = ConversaDaEmpresa(_empresaId);

        var resultado = await _controller.SimularPedido(conversa.Id, new SimularPedidoConversaBody([], Guid.NewGuid(), Comanda().DataEntrega));

        resultado.Should().BeOfType<BadRequestObjectResult>();
    }

    [Fact]
    public async Task ConversaSemPedidoDevolveDataNulo()
    {
        var conversa = ConversaDaEmpresa(_empresaId);

        var resultado = await _controller.Pedido(conversa.Id);

        var ok = resultado.Should().BeOfType<OkObjectResult>().Subject;
        ok.Value!.GetType().GetProperty("Data")!.GetValue(ok.Value).Should().BeNull();
    }

    [Fact]
    public async Task CardapioVemDaVitrineDaEmpresaDoToken()
    {
        var vitrine = StorefrontEntity.Criar(_empresaId, "casa-da-baba", "Casa da Baba", 0m);
        vitrine.Ativar();
        _storefronts.GetByEmpresaAsync(_empresaId, Arg.Any<CancellationToken>()).Returns(vitrine);
        _storefronts.GetBySlugAsync("casa-da-baba", Arg.Any<CancellationToken>()).Returns(vitrine);

        var resultado = await _controller.Cardapio();

        resultado.Should().BeOfType<OkObjectResult>();
        await _storefronts.DidNotReceive().GetByEmpresaAsync(Arg.Is<Guid>(id => id != _empresaId), Arg.Any<CancellationToken>());
    }

    // #1942 (#1923): recusa definitiva sai com código próprio para o console não confundir com a corrida do
    // clique duplo (PEDIDO_EM_ANDAMENTO), que relê. Loja fechada e cliente bloqueado falam com a equipe.
    public static TheoryData<string, string, string> Recusas() => new()
    {
        { "loja", "LOJA_FECHADA", "A loja está fechada. Abra a loja para criar o pedido." },
        { "janela", "JANELA_ESGOTADA", "Janela de entrega esgotada." },
        { "janela-indisponivel", "JANELA_INDISPONIVEL", "Não há entrega no dia 02/06/2026. Escolha outra data." },
        { "prazo", "JANELA_INDISPONIVEL", "Essa janela começa antes do prazo mínimo de preparo. Escolha outro horário." },
        { "cep", "CEP_SEM_COBERTURA", "Vamos combinar a entrega e o frete com a equipe." },
        { "bloqueado", "CLIENTE_BLOQUEADO", "Cliente bloqueado: desbloqueie o cadastro para criar o pedido." },
        { "andamento", "PEDIDO_EM_ANDAMENTO", "Esta conversa já tem um pedido em andamento." },
        { "outra", "CONFLICT", "A conversa está encerrada." },
    };

    private static Exception Recusa(string caso) => caso switch
    {
        "loja" => new LojaFechadaException("Oi! Hoje não estamos atendendo."),
        "janela" => new JanelaSemVagasException(),
        "janela-indisponivel" => new JanelaIndisponivelException("Não há entrega no dia 02/06/2026. Escolha outra data."),
        "prazo" => new JanelaIndisponivelException(EasyStock.Application.Services.Storefront.CheckoutCoreService.JanelaAbaixoDoPrazo),
        "cep" => new CepSemCoberturaException(),
        "bloqueado" => new ClienteBloqueadoException(Guid.NewGuid()),
        "andamento" => new PedidoEmAndamentoException(),
        _ => new RegraDeDominioVioladaException("A conversa está encerrada."),
    };

    private Guid ConversaQueRecusa(string caso)
    {
        var conversaId = Guid.NewGuid();
        _conversas.ObterPorIdAsync(_empresaId, conversaId, Arg.Any<CancellationToken>())
            .Returns<Conversa?>(_ => throw Recusa(caso));
        return conversaId;
    }

    private static void DeveSerConflito(IActionResult resultado, string codigo, string mensagem)
    {
        var objeto = resultado.Should().BeAssignableTo<ObjectResult>().Subject;
        objeto.StatusCode.Should().Be(StatusCodes.Status409Conflict);
        var erro = objeto.Value.Should().BeOfType<ApiErrorResponse>().Subject.Error;
        erro.Code.Should().Be(codigo);
        erro.Message.Should().Be(mensagem);
    }

    [Theory]
    [MemberData(nameof(Recusas))]
    public async Task GerarPedidoRecusadoDevolveCodigoProprio(string caso, string codigo, string mensagem)
    {
        var resultado = await _controller.GerarPedido(ConversaQueRecusa(caso), Comanda());

        DeveSerConflito(resultado, codigo, mensagem);
    }

    [Theory]
    [MemberData(nameof(Recusas))]
    public async Task SimularPedidoRecusadoDevolveCodigoProprio(string caso, string codigo, string mensagem)
    {
        var comanda = Comanda();
        var resultado = await _controller.SimularPedido(ConversaQueRecusa(caso),
            new SimularPedidoConversaBody(comanda.Itens, comanda.JanelaId, comanda.DataEntrega));

        DeveSerConflito(resultado, codigo, mensagem);
    }

    [Fact]
    public async Task EmpresaSemVitrineDevolveCardapioVazioComLojaIndisponivel()
    {
        // #2598: leitura sem vitrine é 200 com o vazio de sempre e meta.lojaDisponivel=false, não 404.
        var resultado = await _controller.Cardapio();

        var corpo = resultado.Should().BeOfType<OkObjectResult>().Which.Value
            .Should().BeOfType<ApiResponse<CardapioDaComandaResult>>().Subject;
        corpo.Data.Itens.Should().BeEmpty();
        corpo.Meta.GetType().GetProperty("lojaDisponivel")!.GetValue(corpo.Meta).Should().Be(false);
    }
}
