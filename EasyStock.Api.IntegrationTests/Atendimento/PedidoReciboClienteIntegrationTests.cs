using System.Net;
using FluentAssertions;

namespace EasyStock.Api.IntegrationTests.Atendimento;

public sealed partial class PedidoConversaConcorrenciaTests
{
    /// <summary>#3538: a rota do recibo precisa de módulo (sem ele a API não sobe) e das dependências registradas.</summary>
    [SkippableFact]
    public async Task Recibo_ApiSobeEPedidoInexistenteRespondeNaoEncontrado()
    {
        Skip.If(!_isAvailable, "Docker/PostgreSQL unavailable");
        await using var factory = CriarFactory(Provedor(new()));
        using var client = factory.CreateClient();
        await SemearAsync(factory);

        using var resposta = await client.PostAsync($"/api/pedidos/{Guid.NewGuid()}/recibo-cliente", null);

        resposta.StatusCode.Should().Be(HttpStatusCode.NotFound, await resposta.Content.ReadAsStringAsync());
    }
}
