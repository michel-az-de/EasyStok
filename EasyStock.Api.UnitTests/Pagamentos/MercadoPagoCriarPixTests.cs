using System.Net;
using System.Text.Json;
using EasyStock.Application.Ports.Output.Pagamentos;
using EasyStock.Infra.Integrations.Pagamentos.MercadoPago;
using EasyStock.TestHelpers.Http;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace EasyStock.Api.UnitTests.Pagamentos;

public class MercadoPagoCriarPixTests
{
    private static readonly Guid PedidoId = Guid.Parse("a1b2c3d4-0000-0000-0000-000000000001");

    private const string RespostaOk = """
        {"id":123456789,"status":"pending","point_of_interaction":{"transaction_data":
        {"qr_code":"00020126abc","qr_code_base64":"QkFTRTY0","ticket_url":"https://mp/t"}}}
        """;

    private static (MercadoPagoClient Client, HttpFalso Http) Criar(HttpStatusCode status, string corpo)
    {
        var http = new HttpFalso();
        http.Quando(HttpMethod.Post, "/v1/payments").Responde(status, corpo);
        var client = new MercadoPagoClient(http.CriarClient(),
            Options.Create(new MercadoPagoOptions { AccessToken = "fake", NotificationUrl = "https://api/hook" }),
            PipelinesDeTeste.Reais(), NullLogger<MercadoPagoClient>.Instance);
        return (client, http);
    }

    private static CriarPixCommand Cmd(string? email = null) => new(
        PedidoId, 42.50m, "Pedido A1B2C3D4", email,
        new DateTime(2026, 12, 9, 15, 31, 7, 987, DateTimeKind.Utc), "pix-chave-1");

    [Fact]
    public async Task EnviaCorpoEChaveDeIdempotenciaELeOQr()
    {
        var (client, http) = Criar(HttpStatusCode.Created, RespostaOk);

        var r = await client.CriarPagamentoPixAsync(Cmd());

        r.PagamentoId.Should().Be("123456789");
        r.CopiaECola.Should().Be("00020126abc");
        r.QrCodeBase64.Should().Be("QkFTRTY0");
        r.ExpiraEm.Should().Be(new DateTime(2026, 12, 9, 15, 31, 7, DateTimeKind.Utc));
        var chamada = http.UltimaChamada!;
        chamada.Cabecalho("X-Idempotency-Key").Should().Be("pix-chave-1");
        using var doc = JsonDocument.Parse(chamada.Corpo!);
        var raiz = doc.RootElement;
        raiz.GetProperty("payment_method_id").GetString().Should().Be("pix");
        raiz.GetProperty("external_reference").GetString().Should().Be(PedidoId.ToString());
        raiz.GetProperty("transaction_amount").GetDecimal().Should().Be(42.50m);
        raiz.GetProperty("notification_url").GetString().Should().Be("https://api/hook");
        raiz.GetProperty("date_of_expiration").GetString().Should().Be("2026-12-09T15:31:07.000+00:00");
        raiz.GetProperty("payer").GetProperty("email").GetString().Should().Be("pedido-a1b2c3d4@casadababa.com.br");
    }

    [Fact]
    public async Task UsaOEmailInformadoQuandoHouver()
    {
        var (client, http) = Criar(HttpStatusCode.Created, RespostaOk);
        await client.CriarPagamentoPixAsync(Cmd("cliente@exemplo.com"));
        using var doc = JsonDocument.Parse(http.UltimaChamada!.Corpo!);
        doc.RootElement.GetProperty("payer").GetProperty("email").GetString().Should().Be("cliente@exemplo.com");
    }

    [Theory]
    [InlineData("""{"id":1,"point_of_interaction":{}}""")]
    [InlineData("""{"id":1}""")]
    [InlineData("""{"id":1,"point_of_interaction":{"transaction_data":{"qr_code":"x"}}}""")]
    public async Task SemQrNaRespostaLancaInvalidOperation(string corpo)
    {
        var (client, _) = Criar(HttpStatusCode.Created, corpo);
        await FluentActions.Awaiting(() => client.CriarPagamentoPixAsync(Cmd()))
            .Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task Erro400DoMpViraHttpRequestException()
    {
        var (client, _) = Criar(HttpStatusCode.BadRequest, """{"message":"invalid","error":"bad_request"}""");
        (await FluentActions.Awaiting(() => client.CriarPagamentoPixAsync(Cmd()))
            .Should().ThrowAsync<HttpRequestException>()).Which.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }
}
