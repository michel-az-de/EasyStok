using System.Net;
using System.Text;
using System.Text.Json;
using EasyStock.Web.Controllers;
using EasyStock.Web.Models.ViewModels.Produtos;
using EasyStock.Web.Services;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace EasyStock.Web.UnitTests.Controllers;

/// <summary>#4143: o formulário de edição nasce com o Id de cada variação gravada.</summary>
public class ProdutosEditarVariacaoIdTests
{
    private readonly Guid _variacaoId = Guid.NewGuid();
    private readonly RespostaHandler _respostas;
    private readonly ProdutosService _produtos;
    private readonly ProdutosController _controller;

    public ProdutosEditarVariacaoIdTests()
    {
        _respostas = new RespostaHandler(_variacaoId);
        var api = new ApiClient(new HttpClient(_respostas) { BaseAddress = new Uri("http://api.test/") }, NullLogger<ApiClient>.Instance);
        var acesso = Substitute.For<IHttpContextAccessor>();
        acesso.HttpContext.Returns(new DefaultHttpContext { Session = Substitute.For<ISession>() });
        var session = new SessionService(acesso);
        _produtos = new ProdutosService(api, session);
        _controller = new ProdutosController(_produtos, new EntradasService(api, session), session);
    }

    [Fact]
    public async Task Editar_preenche_o_id_das_variacoes()
    {
        var vm = await AbrirEdicaoAsync();

        vm.VariacoesRich.Should().ContainSingle().Which.Id.Should().Be(_variacaoId);
    }

    /// <summary>#4146: sem o Id na ida e na volta, salvar o produto apagava o vínculo da característica com a variação.</summary>
    [Fact]
    public async Task Salvar_a_edicao_devolve_a_variacao_da_caracteristica()
    {
        var vm = await AbrirEdicaoAsync();

        await _produtos.EditarAsync(Guid.NewGuid().ToString(), vm);

        using var enviado = JsonDocument.Parse(_respostas.CorpoEnviado!);
        enviado.RootElement.GetProperty("caracteristicas")[0].TryGetProperty("variacaoId", out var ligada).Should().BeTrue();
        ligada.GetGuid().Should().Be(_variacaoId);
    }

    private async Task<ProdutoFormViewModel> AbrirEdicaoAsync() =>
        (await _controller.Editar(Guid.NewGuid().ToString())).Should().BeOfType<ViewResult>().Subject
            .Model.Should().BeOfType<ProdutoFormViewModel>().Subject;

    private sealed class RespostaHandler(Guid variacaoId) : HttpMessageHandler
    {
        public string? CorpoEnviado { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Content is not null) CorpoEnviado = await request.Content.ReadAsStringAsync(cancellationToken);
            var corpo = request.RequestUri!.AbsolutePath.StartsWith("/categorias")
                ? "[]"
                : $$"""{"produtoId":"{{Guid.NewGuid()}}","nome":"Lasanha","variacoes":[{"variacaoId":"{{variacaoId}}","nome":"Meia","ativa":true}],"embalagens":[],"caracteristicas":[{"caracteristicaId":"{{Guid.NewGuid()}}","nome":"Porção","variacaoId":"{{variacaoId}}","ordemExibicao":0}],"fotos":[]}""";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(corpo, Encoding.UTF8, "application/json")
            };
        }
    }
}
