using EasyStock.Api.Controllers.Storefront;
using EasyStock.Api.Services.Storefront;
using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Domain.Entities.Storefront;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using EasyStock.TestHelpers;
using NSubstitute;

namespace EasyStock.Api.UnitTests.Controllers.Storefront;

/// <summary>#3773: um ponto único valida a sessão do cliente do site, renova o uso e reemite o cookie de 30 dias.</summary>
public sealed class SessaoClienteDoSiteTests
{
    private const string Slug = "casa-da-baba";
    private static readonly Guid EmpresaId = Guid.NewGuid();
    private static readonly Guid ClienteId = Guid.NewGuid();

    private readonly FakeTimeProvider _relogio = new(new DateTimeOffset(2026, 12, 14, 12, 0, 0, TimeSpan.Zero));
    private readonly IClienteSessionRepository _repo = Substitute.For<IClienteSessionRepository>();
    private readonly SessaoClienteDoSite _servico;

    public SessaoClienteDoSiteTests() => _servico = new SessaoClienteDoSite(_repo, _relogio);

    private ClienteSession SessaoDoCookie(DefaultHttpContext http, bool ativo = true)
    {
        var sessao = ClienteSession.Criar(ClienteId, EmpresaId, _relogio);
        http.Request.Headers.Cookie = $"{SessaoClienteDoSite.CookieName}={sessao.Id}";
        _repo.GetByIdAsync(sessao.Id, Arg.Any<CancellationToken>()).Returns(sessao);
        _repo.ClienteELojaAtivosAsync(EmpresaId, ClienteId, Slug, Arg.Any<CancellationToken>()).Returns(ativo);
        return sessao;
    }

    [Fact]
    public async Task Uso_renova_e_reemite_o_cookie_com_os_atributos_do_login()
    {
        var http = new DefaultHttpContext();
        var sessao = SessaoDoCookie(http);
        _relogio.Advance(TimeSpan.FromDays(2));
        var agora = _relogio.GetUtcNow().UtcDateTime;
        _repo.RenovarUsoAsync(sessao.Id, agora, agora - ClienteSession.IntervaloDeRenovacao, Arg.Any<CancellationToken>()).Returns(true);

        var resultado = await _servico.ObterAsync(http, Slug, CancellationToken.None);

        resultado.Should().BeSameAs(sessao);
        var cookie = http.Response.Headers.SetCookie.ToString();
        cookie.Should().Contain($"{SessaoClienteDoSite.CookieName}={sessao.Id}")
            .And.Contain("max-age=2592000").And.Contain("secure").And.Contain("samesite=lax")
            .And.Contain("httponly").And.Contain("path=/");
    }

    [Fact]
    public async Task Uso_sem_gravacao_no_mesmo_dia_ainda_reemite_o_cookie()
    {
        // Se a resposta que gravou se perdeu, a seguinte ainda empurra a validade do cookie no navegador.
        var http = new DefaultHttpContext();
        var sessao = SessaoDoCookie(http);
        _repo.RenovarUsoAsync(default, default, default, default).ReturnsForAnyArgs(false);

        var resultado = await _servico.ObterAsync(http, Slug, CancellationToken.None);

        resultado.Should().NotBeNull();
        http.Response.Headers.SetCookie.ToString().Should().Contain($"{SessaoClienteDoSite.CookieName}={sessao.Id}");
    }

    [Fact]
    public async Task Cookie_reemitido_nunca_vai_para_cache()
    {
        var http = new DefaultHttpContext();
        SessaoDoCookie(http);

        await _servico.ObterAsync(http, Slug, CancellationToken.None);

        http.Response.Headers.CacheControl.ToString().Should().Contain("no-store").And.Contain("private");
    }

    // #3096 (ADR-0013): a leitura herda o cancelamento do cliente; a renovação não.
    [Fact]
    public async Task Leitura_usa_o_token_da_requisicao_e_a_renovacao_nao_herda_o_cancelamento()
    {
        using var cts = new CancellationTokenSource();
        var http = new DefaultHttpContext();
        var sessao = SessaoDoCookie(http);

        await _servico.ObterAsync(http, Slug, cts.Token);

        await _repo.Received(1).GetByIdAsync(sessao.Id, cts.Token);
        await _repo.Received(1).ClienteELojaAtivosAsync(EmpresaId, ClienteId, Slug, cts.Token);
        await _repo.Received(1).RenovarUsoAsync(sessao.Id, Arg.Any<DateTime>(), Arg.Any<DateTime>(),
            Arg.Is<CancellationToken>(t => !t.CanBeCanceled));
    }

    [Fact]
    public async Task Pedido_cancelado_propaga_o_cancelamento_sem_gravar_nem_reemitir()
    {
        using var cts = new CancellationTokenSource();
        var http = new DefaultHttpContext();
        var sessao = SessaoDoCookie(http);
        cts.Cancel();
        _repo.GetByIdAsync(sessao.Id, cts.Token).Returns<ClienteSession?>(_ => throw new OperationCanceledException(cts.Token));

        var acao = () => _servico.ObterAsync(http, Slug, cts.Token);

        await acao.Should().ThrowAsync<OperationCanceledException>();
        await _repo.DidNotReceiveWithAnyArgs().RenovarUsoAsync(default, default, default, default);
        http.Response.Headers.SetCookie.ToString().Should().BeEmpty();
    }

    [Theory]
    [InlineData("revogada")]
    [InlineData("vencida")]
    [InlineData("cliente_ou_loja_inativos")]
    [InlineData("cookie_ausente")]
    [InlineData("cookie_invalido")]
    public async Task Sessao_que_nao_vale_nao_renova_e_nao_reemite_o_cookie(string caso)
    {
        var http = new DefaultHttpContext();
        var sessao = SessaoDoCookie(http, ativo: caso != "cliente_ou_loja_inativos");
        if (caso == "revogada") sessao.Revogar("logout");
        if (caso == "vencida") _relogio.Advance(ClienteSession.SlidingWindow + TimeSpan.FromHours(1));
        if (caso == "cookie_ausente") http.Request.Headers.Cookie = default;
        if (caso == "cookie_invalido") http.Request.Headers.Cookie = $"{SessaoClienteDoSite.CookieName}=lixo";

        var resultado = await _servico.ObterAsync(http, Slug, CancellationToken.None);

        resultado.Should().BeNull();
        await _repo.DidNotReceiveWithAnyArgs().RenovarUsoAsync(default, default, default, default);
        http.Response.Headers.SetCookie.ToString().Should().BeEmpty();
    }

    [Fact]
    public async Task Loja_ativa_e_a_do_slug_da_rota()
    {
        var http = new DefaultHttpContext();
        SessaoDoCookie(http);

        (await _servico.ObterAsync(http, "outra-loja", CancellationToken.None)).Should().BeNull();
    }

    // Sobra da #3772: cada rota que exige a sessão responde 401 quando cliente ou loja estão inativos.
    [Fact]
    public async Task Rotas_do_cliente_respondem_401_quando_cliente_ou_loja_estao_inativos()
    {
        var http = new DefaultHttpContext();
        SessaoDoCookie(http, ativo: false);
        var contexto = new ControllerContext { HttpContext = http };
        var pedidos = new PedidosClienteController(null!, null!, null!, null!, _servico) { ControllerContext = contexto };
        var checkout = new CheckoutController(null!, null!, _servico) { ControllerContext = contexto };

        (await pedidos.Listar(Slug, null, CancellationToken.None)).Should().BeOfType<UnauthorizedObjectResult>();
        (await pedidos.Obter(Slug, Guid.NewGuid(), null, CancellationToken.None)).Should().BeOfType<UnauthorizedObjectResult>();
        (await pedidos.GerarPix(Slug, Guid.NewGuid(), null, null!, CancellationToken.None)).Should().BeOfType<UnauthorizedObjectResult>();
        (await checkout.IniciarCheckout(Slug, null!, CancellationToken.None)).Should().BeOfType<UnauthorizedObjectResult>();
    }

    [Fact]
    public async Task Uso_em_pedidos_reemite_o_cookie_pelo_controller()
    {
        var http = new DefaultHttpContext();
        SessaoDoCookie(http);
        _repo.RenovarUsoAsync(default, default, default, default).ReturnsForAnyArgs(true);
        var pedidos = new PedidosClienteController(null!, null!, null!, null!, _servico)
        { ControllerContext = new ControllerContext { HttpContext = http } };

        // O use case é nulo: a chamada falha depois da autenticação, o que basta para provar a renovação.
        await pedidos.Invoking(c => c.Listar(Slug, null, CancellationToken.None)).Should().ThrowAsync<NullReferenceException>();

        http.Response.Headers.SetCookie.ToString().Should().Contain(SessaoClienteDoSite.CookieName);
    }
}
