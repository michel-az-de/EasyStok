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
/// falhas seguidas nunca abria. Recusa permanente (403, 400) segue <c>Desconhecido</c>.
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
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.BadRequest)]
    public async Task RecusaPermanente_Desconhecido(HttpStatusCode status)
    {
        var r = await Servico(status).ConsultarCobrancaAsync("txid-1");

        r.Status.Should().Be(EfiCobrancaStatus.Desconhecido);
    }

    // #3833: 404 e "a Efi nao conhece o txid" (sandbox, ambiente trocado, removida): distinto de erro de acesso.
    [Fact]
    public async Task Cobranca_inexistente_404_devolve_NaoEncontrada()
    {
        var r = await Servico(HttpStatusCode.NotFound).ConsultarCobrancaAsync("txid-1");

        r.Status.Should().Be(EfiCobrancaStatus.NaoEncontrada);
    }

    [Fact]
    public async Task CancelarCobranca_envia_patch_com_status_removida()
    {
        var resposta = new Resposta(HttpStatusCode.OK);

        await Servico(resposta).CancelarCobrancaAsync("txid-1");

        resposta.Metodo.Should().Be(HttpMethod.Patch);
        resposta.Caminho.Should().Be("/v2/cob/txid-1");
        resposta.Corpo.Should().Contain("\"status\":\"REMOVIDA_PELO_USUARIO_RECEBEDOR\"");
    }

    [Fact]
    public async Task CancelarCobranca_recusada_lanca()
    {
        var act = () => Servico(new Resposta(HttpStatusCode.Conflict)).CancelarCobrancaAsync("txid-1");

        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    private static EfiPixService Servico(HttpStatusCode status) => Servico(new Resposta(status));

    private static EfiPixService Servico(Resposta handler)
    {
        var cache = new MemoryCache(new MemoryCacheOptions());
        cache.Set("efi:access_token", "token-teste");
        var http = new HttpClient(handler) { BaseAddress = new Uri("https://efi.teste") };
        return new EfiPixService(http, cache, new ConfigurationBuilder().Build(), NullLogger<EfiPixService>.Instance);
    }

    private sealed class Resposta(HttpStatusCode status) : HttpMessageHandler
    {
        public HttpMethod? Metodo { get; private set; }
        public string? Caminho { get; private set; }
        public string? Corpo { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Metodo = request.Method;
            Caminho = request.RequestUri?.AbsolutePath;
            Corpo = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            return new HttpResponseMessage(status) { Content = new StringContent("{}") };
        }
    }
}
