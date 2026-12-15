using System.Net;
using System.Text;
using EasyStock.Api.Controllers;
using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Security;
using EasyStock.Application.UseCases.Financeiro.Pagamentos;
using EasyStock.Domain.Entities.Financeiro;
using EasyStock.Infra.Async.Pagamentos.Webhooks;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace EasyStock.Api.UnitTests.Controllers;

/// <summary>
/// #3784 (ADR-0074): a Efí autentica o webhook pelo hmac da URL cadastrada e pelo IP de origem; ela não assina o corpo.
/// #1508: o CancellationToken da requisição chega à reconciliação.
/// </summary>
public class WebhookPixControllerTests
{
    private const string Hmac = "hmac-do-teste";
    private const string IpDaEfi = "34.193.116.226";
    private const string Txid = "cr-123";

    // Formato documentado pela Efí: pix[] com endToEndId, txid, chave, valor, horario e infoPagador.
    private const string NotificacaoDaEfi =
        "{\"pix\":[{\"endToEndId\":\"E09089356202612150000abcdefghijk\",\"txid\":\"cr-123\",\"chave\":\"chave-aleatoria\"," +
        "\"valor\":\"0.01\",\"horario\":\"2026-12-15T00:00:00.000Z\",\"infoPagador\":\"pedido\"}]}";

    private sealed record Cenario(
        WebhookPixController Controller, IContaReceberRepository Contas, IEfiPixService Efi, IRowLevelSecurityBypass Bypass);

    private static Cenario Montar(
        string? hmacConfigurado = Hmac, string? hmacNaUrl = Hmac, string? ip = IpDaEfi, string corpo = NotificacaoDaEfi)
    {
        var contas = Substitute.For<IContaReceberRepository>();
        var efi = Substitute.For<IEfiPixService>();
        var uow = Substitute.For<IUnitOfWork>();
        var reconciliar = new ReconciliarPixParcelaReceberUseCase(contas, Substitute.For<ICaixaRepository>(), efi, uow,
            NullLogger<ReconciliarPixParcelaReceberUseCase>.Instance);
        var bypass = Substitute.For<IRowLevelSecurityBypass>();
        var processador = new EfiPixWebhookProcessor(reconciliar, uow, bypass, NullLogger<EfiPixWebhookProcessor>.Instance);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Efi:WebhookHmac"] = hmacConfigurado,
            ["Efi:WebhookIps"] = IpDaEfi,
        }).Build();
        var http = new DefaultHttpContext();
        http.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(corpo));
        // A Efí chama a URL cadastrada; o "ignorar=" segura o "/pix" que ela acrescenta no fim.
        if (hmacNaUrl is not null) http.Request.QueryString = new QueryString($"?hmac={Uri.EscapeDataString(hmacNaUrl)}&ignorar=/pix");
        if (ip is not null) http.Connection.RemoteIpAddress = IPAddress.Parse(ip);
        var controller = new WebhookPixController(config, processador, NullLogger<WebhookPixController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = http },
        };
        return new Cenario(controller, contas, efi, bypass);
    }

    [Fact]
    public async Task Notificacao_no_formato_da_Efi_com_a_credencial_certa_chega_a_conciliacao()
    {
        var c = Montar();
        using var cts = new CancellationTokenSource();

        var result = await c.Controller.Pix(cts.Token);

        result.Should().BeOfType<OkResult>();
        await c.Contas.Received(1).GetParcelaByEfiTxidAsync(Txid, cts.Token);
        // #2743: o webhook é anônimo; sem o bypass a policy RLS zera a busca da parcela.
        c.Bypass.Received(1).Begin();
    }

    [Fact]
    public async Task Ip_da_Efi_mapeado_em_IPv6_vale_como_o_IPv4()
    {
        var c = Montar(ip: "::ffff:" + IpDaEfi);

        (await c.Controller.Pix(CancellationToken.None)).Should().BeOfType<OkResult>();
    }

    public static TheoryData<string> Recusas() => new()
    {
        "sem-hmac-na-url", "hmac-de-outro-segredo", "hmac-com-sobra", "ip-fora-da-lista", "sem-ip",
        "hmac-nao-configurado", "hmac-vazio-dos-dois-lados",
    };

    [Theory]
    [MemberData(nameof(Recusas))]
    public async Task Sem_a_credencial_da_Efi_recusa_401_e_nunca_liga_o_bypass_de_RLS(string caso)
    {
        // #2763 (linha da #2765): o webhook é anônimo; quem não prova a credencial não pode chegar ao bypass de RLS.
        var c = caso switch
        {
            "sem-hmac-na-url" => Montar(hmacNaUrl: null),
            "hmac-de-outro-segredo" => Montar(hmacNaUrl: "outro-segredo"),
            "hmac-com-sobra" => Montar(hmacNaUrl: Hmac + "x"),
            "ip-fora-da-lista" => Montar(ip: "203.0.113.7"),
            "sem-ip" => Montar(ip: null),
            "hmac-nao-configurado" => Montar(hmacConfigurado: null),
            "hmac-vazio-dos-dois-lados" => Montar(hmacConfigurado: "", hmacNaUrl: ""),
            _ => throw new ArgumentOutOfRangeException(nameof(caso)),
        };

        var result = await c.Controller.Pix(CancellationToken.None);

        result.Should().BeOfType<UnauthorizedResult>();
        c.Bypass.DidNotReceiveWithAnyArgs().Begin();
        await c.Contas.DidNotReceiveWithAnyArgs().GetParcelaByEfiTxidAsync(default!, default);
    }

    [Fact]
    public async Task Valor_do_corpo_nao_vale_a_conciliacao_consulta_a_Efi()
    {
        // O corpo não é assinado: um valor forjado não pode virar baixa. Quem diz quanto entrou é a Efí.
        var conta = ContaReceber.Criar(Guid.NewGuid(), null, Guid.NewGuid(), "Cliente", DateTime.UtcNow);
        conta.AdicionarParcela(1, 100m, DateTime.UtcNow.AddDays(30));
        conta.Emitir();
        var parcela = conta.Parcelas.First();
        parcela.ContaReceber = conta;
        parcela.AssociarPix(Txid, "copia-e-cola", "qr", DateTime.UtcNow.AddHours(1));
        var c = Montar(corpo: "{\"pix\":[{\"txid\":\"cr-123\",\"valor\":\"100.00\"}]}");
        c.Contas.GetParcelaByEfiTxidAsync(Txid, Arg.Any<CancellationToken>()).Returns(parcela);
        c.Efi.ConsultarCobrancaAsync(Txid, Arg.Any<CancellationToken>())
            .Returns(new EfiCobrancaStatusResult(Txid, EfiCobrancaStatus.Ativa));

        (await c.Controller.Pix(CancellationToken.None)).Should().BeOfType<OkResult>();

        await c.Efi.Received(1).ConsultarCobrancaAsync(Txid, Arg.Any<CancellationToken>());
        parcela.Saldo.Should().Be(100m);
    }
}
