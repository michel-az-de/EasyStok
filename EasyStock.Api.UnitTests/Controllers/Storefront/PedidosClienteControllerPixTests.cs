using EasyStock.Api.Services.Storefront;
using EasyStock.TestHelpers;
using EasyStock.Api.Controllers.Storefront;
using EasyStock.Application.Ports.Output.Pagamentos;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Pagamentos;
using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Application.UseCases.Storefront.Checkout;
using EasyStock.Application.UseCases.Storefront.Pedidos;
using EasyStock.Domain.Entities.Pagamentos;
using EasyStock.Domain.Entities.Storefront;
using EasyStock.Domain.Sales;
using EasyStock.Domain.ValueObjects;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using PedidoEntity = EasyStock.Domain.Entities.Pedido;
using StorefrontEntity = EasyStock.Domain.Entities.Storefront.Storefront;

namespace EasyStock.Api.UnitTests.Controllers.Storefront;

/// <summary>#3692: POST /pedidos/{id}/pix: posse por token guest ou cookie, e o mapa dos erros do use case.</summary>
public sealed class PedidosClienteControllerPixTests
{
    private const string Slug = "casa-da-baba";
    private static readonly Guid EmpresaId = Guid.NewGuid();
    private static readonly Guid PedidoId = Guid.NewGuid();

    private readonly IMercadoPagoClient _mp = Substitute.For<IMercadoPagoClient>();
    private readonly ICobrancaPedidoRepository _cobrancas = Substitute.For<ICobrancaPedidoRepository>();
    private readonly IClienteSessionRepository _sessoes = Substitute.For<IClienteSessionRepository>();
    private readonly IPedidoStorefrontRepository _pedidoStorefrontRepo = Substitute.For<IPedidoStorefrontRepository>();
    private readonly AcompanhamentoTokenService _tokens = new(
        new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["Acompanhamento:JwtSecret"] = new string('s', 40) }).Build(),
        TimeProvider.System);
    private readonly PedidosClienteController _controller;
    private readonly GerarPixDoPedidoUseCase _gerarPix;

    public PedidosClienteControllerPixTests()
    {
        var storefront = StorefrontEntity.Criar(EmpresaId, Slug, "Casa da Baba", 0m);
        storefront.Ativar();
        var storefrontRepo = Substitute.For<IStorefrontRepository>();
        storefrontRepo.GetBySlugAsync(Slug, Arg.Any<CancellationToken>()).Returns(storefront);

        var agora = DateTime.UtcNow;
        var pedido = new PedidoEntity
        {
            Id = PedidoId, EmpresaId = EmpresaId, Status = StatusPedidoMapper.AguardandoPagamento,
            Total = Dinheiro.FromDecimal(25m), Origem = "storefront-guest", CriadoEm = agora, AlteradoEm = agora,
        };
        var pedidoStorefrontRepo = _pedidoStorefrontRepo;
        pedidoStorefrontRepo.GetByIdComItensAsync(PedidoId, Arg.Any<CancellationToken>()).Returns(pedido);
        var avaliacoes = Substitute.For<IPedidoAvaliacaoRepository>();
        avaliacoes.GetByPedidoIdsAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyDictionary<Guid, PedidoAvaliacao>>(new Dictionary<Guid, PedidoAvaliacao>()));
        var vagas = Substitute.For<IVagaOcupadaRepository>();
        vagas.GetByPedidoIdsAsync(Arg.Any<Guid>(), Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyDictionary<Guid, (VagaOcupada, JanelaEntrega)>>(new Dictionary<Guid, (VagaOcupada, JanelaEntrega)>()));
        _cobrancas.ListarDoPedidoAsync(EmpresaId, PedidoId, Arg.Any<CancellationToken>())
            .Returns(new List<CobrancaPedido>());
        var guest = new ObterPedidoGuestUseCase(storefrontRepo, pedidoStorefrontRepo, avaliacoes, vagas,
            NullLogger<ObterPedidoGuestUseCase>.Instance, _cobrancas);

        var pedidoRepo = Substitute.For<IPedidoRepository>();
        pedidoRepo.GetByIdAsync(EmpresaId, PedidoId).Returns(pedido);
        var uow = Substitute.For<IUnitOfWork>();
        uow.ExecuteInTransactionSemRetryAsync(Arg.Any<Func<CancellationToken, Task<GeracaoPix>>>(), Arg.Any<CancellationToken>())
            .Returns(ci => ci.Arg<Func<CancellationToken, Task<GeracaoPix>>>()(ci.Arg<CancellationToken>()));
        _gerarPix = new GerarPixDoPedidoUseCase(storefrontRepo, pedidoRepo, _cobrancas, _mp, uow, TimeProvider.System,
            NullLogger<GerarPixDoPedidoUseCase>.Instance);

        var obter = new ObterPedidoClienteUseCase(storefrontRepo, pedidoStorefrontRepo, avaliacoes, vagas,
            NullLogger<ObterPedidoClienteUseCase>.Instance, _cobrancas);

        _controller = new PedidosClienteController(null!, obter, guest, _tokens, new SessaoClienteDoSite(_sessoes, TimeProvider.System))
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };
    }

    private void ComCobrancaOnline()
    {
        var agora = DateTime.UtcNow;
        var cobranca = CobrancaPedido.CriarOnline(EmpresaId, PedidoId, 25m, "pref-1", "https://mp/pref-1",
            agora.AddMinutes(29), 1, agora);
        _cobrancas.ListarDoPedidoAsync(EmpresaId, PedidoId, Arg.Any<CancellationToken>())
            .Returns(new List<CobrancaPedido> { cobranca });
    }

    private Task<IActionResult> Chamar(string? t) =>
        _controller.GerarPix(Slug, PedidoId, t is null ? null : new PixDoPedidoRequestBody(t), _gerarPix, CancellationToken.None);

    private static string Codigo(IActionResult r) =>
        ((ProblemDetails)((ObjectResult)r).Value!).Extensions["code"]!.ToString()!;

    [Fact]
    public async Task TokenInvalido_404IgualAoDePedidoAlheio()
    {
        var r = await Chamar("token-forjado");

        r.Should().BeOfType<NotFoundObjectResult>();
        await _mp.DidNotReceiveWithAnyArgs().CriarPagamentoPixAsync(default!, default);
    }

    [Fact]
    public async Task TokenDeOutroPedido_404()
    {
        var r = await Chamar(_tokens.Gerar(Guid.NewGuid()));

        r.Should().BeOfType<NotFoundObjectResult>();
    }

    [Fact]
    public async Task Guest_200ComPixENoStore()
    {
        ComCobrancaOnline();
        _mp.CriarPagamentoPixAsync(Arg.Any<CriarPixCommand>(), Arg.Any<CancellationToken>())
            .Returns(ci => new PixCriadoResult("1", "00020126x", "QkFTRTY0", ci.Arg<CriarPixCommand>().ExpiraEm));

        var r = await Chamar(_tokens.Gerar(PedidoId));

        var ok = r.Should().BeOfType<OkObjectResult>().Subject;
        var pix = ok.Value.Should().BeOfType<PixDoPedidoResult>().Subject;
        pix.CopiaECola.Should().Be("00020126x");
        pix.Valor.Should().Be(25m);
        _controller.Response.Headers.CacheControl.ToString().Should().Contain("no-store");
    }

    [Fact]
    public async Task SemCobrancaOnline_409PedidoSemPix()
    {
        var r = await Chamar(_tokens.Gerar(PedidoId));

        ((ObjectResult)r).StatusCode.Should().Be(409);
        Codigo(r).Should().Be("PEDIDO_SEM_PIX");
    }

    [Fact]
    public async Task MpFora_503MpUnavailable()
    {
        ComCobrancaOnline();
        _mp.CriarPagamentoPixAsync(Arg.Any<CriarPixCommand>(), Arg.Any<CancellationToken>())
            .Returns<PixCriadoResult>(_ => throw new HttpRequestException("500"));

        var r = await Chamar(_tokens.Gerar(PedidoId));

        ((ObjectResult)r).StatusCode.Should().Be(503);
        Codigo(r).Should().Be("MP_UNAVAILABLE");
    }

    [Fact]
    public async Task SemTokenESemCookie_401()
    {
        var r = await Chamar(null);

        r.Should().BeOfType<UnauthorizedObjectResult>();
    }

    private static readonly Guid ClienteId = Guid.NewGuid();

    private ClienteSession ComCookieDeSessao(TimeProvider relogio)
    {
        var sessao = ClienteSession.Criar(ClienteId, EmpresaId, relogio);
        _controller.ControllerContext.HttpContext.Request.Headers.Cookie = $"__Host-cdb_session={sessao.Id}";
        _sessoes.GetByIdAsync(sessao.Id, Arg.Any<CancellationToken>()).Returns(sessao);
        _sessoes.ClienteELojaAtivosAsync(EmpresaId, ClienteId, Slug, Arg.Any<CancellationToken>()).Returns(true);
        return sessao;
    }

    [Fact]
    public async Task Logado_PedidoDeOutroCliente_404()
    {
        ComCobrancaOnline();
        ComCookieDeSessao(TimeProvider.System);
        _pedidoStorefrontRepo.ObterDoClienteAsync(EmpresaId, ClienteId, PedidoId, Arg.Any<CancellationToken>())
            .Returns((PedidoEntity?)null);

        var r = await Chamar(null);

        r.Should().BeOfType<NotFoundObjectResult>();
        await _mp.DidNotReceiveWithAnyArgs().CriarPagamentoPixAsync(default!, default);
    }

    [Fact]
    public async Task Logado_SessaoExpirada_401()
    {
        var passado = new FakeTimeProvider(DateTimeOffset.UtcNow.AddDays(-60));
        ComCookieDeSessao(passado);

        var r = await Chamar(null);

        r.Should().BeOfType<UnauthorizedObjectResult>();
        await _mp.DidNotReceiveWithAnyArgs().CriarPagamentoPixAsync(default!, default);
    }

    [Fact]
    public async Task Logado_PedidoDoCliente_200()
    {
        ComCobrancaOnline();
        ComCookieDeSessao(TimeProvider.System);
        var agora = DateTime.UtcNow;
        _pedidoStorefrontRepo.ObterDoClienteAsync(EmpresaId, ClienteId, PedidoId, Arg.Any<CancellationToken>())
            .Returns(new PedidoEntity
            {
                Id = PedidoId, EmpresaId = EmpresaId, ClienteId = ClienteId, Status = StatusPedidoMapper.AguardandoPagamento,
                Total = Dinheiro.FromDecimal(25m), Origem = "storefront", CriadoEm = agora, AlteradoEm = agora,
            });
        _mp.CriarPagamentoPixAsync(Arg.Any<CriarPixCommand>(), Arg.Any<CancellationToken>())
            .Returns(ci => new PixCriadoResult("1", "00020126x", "QkFTRTY0", ci.Arg<CriarPixCommand>().ExpiraEm));

        var r = await Chamar(null);

        r.Should().BeOfType<OkObjectResult>().Which.Value.Should().BeOfType<PixDoPedidoResult>();
    }
}
