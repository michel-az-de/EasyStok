using System.Net;
using System.Net.Http.Json;
using FluentAssertions;

namespace EasyStock.Api.IntegrationTests.Mobile;

[Collection("MobileE2E")]
public class VendaDoAparelhoRemovidaE2ETests(MobileE2EFixture fixture)
{
    /// <summary>#4146: a rota não tinha chamador. A venda do aparelho entra pelo sync do pedido entregue.</summary>
    [SkippableFact]
    public async Task Post_de_venda_do_aparelho_responde_404()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        using var anonimo = fixture.CreateClient();

        var resposta = await anonimo.PostAsJsonAsync("/api/mobile/vendas", new { itens = Array.Empty<object>() });

        resposta.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
