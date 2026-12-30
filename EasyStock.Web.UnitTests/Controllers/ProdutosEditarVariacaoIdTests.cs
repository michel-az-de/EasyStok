using System.Net;
using System.Text;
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
    [Fact]
    public async Task Editar_preenche_o_id_das_variacoes()
    {
        var id = Guid.NewGuid();
        var http = new HttpClient(new RespostaHandler(id)) { BaseAddress = new Uri("http://api.test/") };
        var api = new ApiClient(http, NullLogger<ApiClient>.Instance);
        var acesso = Substitute.For<IHttpContextAccessor>();
        acesso.HttpContext.Returns(new DefaultHttpContext { Session = Substitute.For<ISession>() });
        var session = new SessionService(acesso);
        var controller = new ProdutosController(new ProdutosService(api, session), new EntradasService(api, session), session);

        var resultado = await controller.Editar(Guid.NewGuid().ToString());

        var vm = resultado.Should().BeOfType<ViewResult>().Subject.Model.Should().BeOfType<ProdutoFormViewModel>().Subject;
        vm.VariacoesRich.Should().ContainSingle().Which.Id.Should().Be(id);
    }

    private sealed class RespostaHandler(Guid variacaoId) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var corpo = request.RequestUri!.AbsolutePath.StartsWith("/categorias")
                ? "[]"
                : $$"""{"produtoId":"{{Guid.NewGuid()}}","nome":"Lasanha","variacoes":[{"variacaoId":"{{variacaoId}}","nome":"Meia","ativa":true}],"embalagens":[],"caracteristicas":[],"fotos":[]}""";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(corpo, Encoding.UTF8, "application/json")
            });
        }
    }
}
