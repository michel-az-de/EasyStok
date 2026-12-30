using System.Net;
using System.Text;
using System.Text.Json;
using EasyStock.Web.Models.ViewModels.Produtos;
using EasyStock.Web.Services;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace EasyStock.Web.UnitTests.Services;

/// <summary>#4143: sem o Id a API só casa por SKU e nome, e erra ao renomear ou trocar SKUs.</summary>
public class ProdutosServiceVariacaoTests
{
    [Fact]
    public async Task Editar_envia_o_id_das_variacoes_gravadas_e_nulo_na_nova()
    {
        var handler = new CorpoHandler();
        var http = new HttpClient(handler) { BaseAddress = new Uri("http://api.test/") };
        var acesso = Substitute.For<IHttpContextAccessor>();
        acesso.HttpContext.Returns(new DefaultHttpContext { Session = Substitute.For<ISession>() });
        var servico = new ProdutosService(new ApiClient(http, NullLogger<ApiClient>.Instance), new SessionService(acesso));
        var id = Guid.NewGuid();

        await servico.EditarAsync(Guid.NewGuid().ToString(), new ProdutoFormViewModel
        {
            Nome = "Lasanha",
            VariacoesRich = [new VariacaoFormItem { Id = id, Nome = "Meia" }, new VariacaoFormItem { Nome = "Inteira" }],
        });

        var variacoes = JsonDocument.Parse(handler.Corpo!).RootElement.GetProperty("variacoes").EnumerateArray().ToList();
        variacoes[0].TryGetProperty("id", out var enviado).Should().BeTrue("a variação gravada volta com o Id");
        enviado.GetGuid().Should().Be(id);
        (variacoes[1].TryGetProperty("id", out var nova) && nova.ValueKind != JsonValueKind.Null).Should().BeFalse();
    }

    private sealed class CorpoHandler : HttpMessageHandler
    {
        public string? Corpo { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Corpo = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json")
            };
        }
    }
}
