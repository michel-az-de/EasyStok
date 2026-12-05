using System.Net;
using EasyStock.Application.Ports.Output;
using EasyStock.Infra.Async;
using FluentAssertions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace EasyStock.Api.UnitTests.Pagamentos;

/// <summary>
/// #3591: Efí fora (5xx, 429) virava <c>Desconhecido</c>; a rodada contava como consultada e o disjuntor de
/// falhas seguidas nunca abria. Recusa permanente (403, 404) segue <c>Desconhecido</c>.
/// </summary>
public sealed class EfiPixServiceConsultaTests
{
    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task GatewayIndisponivel_Lanca(HttpStatusCode status)
    {
        var act = () => Servico(status).ConsultarCobrancaAsync("txid-1");

        (await act.Should().ThrowAsync<HttpRequestException>()).Which.StatusCode.Should().Be(status);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.BadRequest)]
    public async Task RecusaPermanente_Desconhecido(HttpStatusCode status)
    {
        var r = await Servico(status).ConsultarCobrancaAsync("txid-1");

        r.Status.Should().Be(EfiCobrancaStatus.Desconhecido);
    }

    private static EfiPixService Servico(HttpStatusCode status)
    {
        var cache = new MemoryCache(new MemoryCacheOptions());
        cache.Set("efi:access_token", "token-teste");
        var http = new HttpClient(new Resposta(status)) { BaseAddress = new Uri("https://efi.teste") };
        return new EfiPixService(http, cache, new ConfigurationBuilder().Build(), NullLogger<EfiPixService>.Instance);
    }

    private sealed class Resposta(HttpStatusCode status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent("{}") });
    }
}
