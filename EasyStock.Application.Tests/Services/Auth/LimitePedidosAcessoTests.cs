using EasyStock.TestHelpers;
using EasyStock.Application.Services.Auth;

namespace EasyStock.Application.Tests.Services.Auth;

public class LimitePedidosAcessoTests
{
    private readonly FakeTimeProvider _relogio = new(new DateTimeOffset(2026, 10, 2, 13, 0, 0, TimeSpan.Zero));
    private readonly LimitePedidosAcesso _limite;
    private readonly FakeCacheComRelogio _cache;

    public LimitePedidosAcessoTests()
    {
        _cache = new FakeCacheComRelogio(_relogio);
        _limite = new LimitePedidosAcesso(_cache, _relogio);
    }

    [Fact]
    public async Task SextoPedidoDoMesmoIpEm15MinutosEhRecusado()
    {
        for (var i = 0; i < 5; i++)
            (await _limite.TentarAsync("203.0.113.7")).Should().BeTrue($"o pedido {i + 1} cabe nos 5");

        (await _limite.TentarAsync("203.0.113.7")).Should().BeFalse();
        (await _limite.TentarAsync("203.0.113.8")).Should().BeTrue("outro IP tem a própria conta");
    }

    [Fact]
    public async Task JanelaReiniciaDepoisDe15Minutos()
    {
        for (var i = 0; i < 6; i++) await _limite.TentarAsync("203.0.113.7");

        _relogio.Advance(TimeSpan.FromMinutes(15) + TimeSpan.FromSeconds(1));

        (await _limite.TentarAsync("203.0.113.7")).Should().BeTrue();
    }

    [Fact]
    public async Task ChaveSemValidadeDepoisDaQuedaDoProcessoRecebeValidadeNaProximaContagem()
    {
        // #3761 seguranca-sessao-12: a chave ficou sem validade (o processo caiu antes de gravar a janela);
        // sem cura o IP (Wi-Fi da loja) ficaria bloqueado para sempre.
        var chave = LimitePedidosAcesso.Chave("203.0.113.7");
        await _limite.TentarAsync("203.0.113.7");
        _cache.SemValidade(chave);

        await _limite.TentarAsync("203.0.113.7");

        _cache.ExpiraDoObjeto(chave).Should().NotBeNull("a chave se cura sozinha na próxima contagem");
        _relogio.Advance(LimitePedidosAcesso.Janela + TimeSpan.FromSeconds(1));
        (await _limite.TentarAsync("203.0.113.7")).Should().BeTrue("a janela fecha e o IP volta a entrar");
    }

    [Fact]
    public async Task ChaveComValidadeNaoTemAJanelaRenovada()
    {
        var chave = LimitePedidosAcesso.Chave("203.0.113.7");
        await _limite.TentarAsync("203.0.113.7");
        var validadeInicial = _cache.ExpiraDoObjeto(chave);

        _relogio.Advance(TimeSpan.FromMinutes(5));
        await _limite.TentarAsync("203.0.113.7");

        _cache.ExpiraDoObjeto(chave).Should().Be(validadeInicial, "contar de novo não estende nem encurta o bloqueio");
    }

    [Fact]
    public async Task SemIpNaoLimita()
    {
        for (var i = 0; i < 10; i++)
            (await _limite.TentarAsync(null)).Should().BeTrue();
    }

    [Fact]
    public void ChaveGuardaOHashDoIpNuncaOIp()
    {
        LimitePedidosAcesso.Chave("203.0.113.7").Should().NotContain("203.0.113.7").And.StartWith("auth:pedido-acesso:v2:");
    }

    [Fact]
    public async Task ChaveLegadaV1ComLongNaoDerrubaOLimiteNemEhLida()
    {
        // O Redis sobrevive ao deploy: a chave v1 viva guarda um long, e o cache real desserializa em JSON.
        _cache.GravarJson("auth:pedido-acesso:v1:" + TokenHashHelper.ComputeSha256Hash("203.0.113.7"), "4", TimeSpan.FromMinutes(10));

        for (var i = 0; i < 5; i++)
            (await _limite.TentarAsync("203.0.113.7")).Should().BeTrue($"a v1 não conta: o pedido {i + 1} cabe nos 5");
        (await _limite.TentarAsync("203.0.113.7")).Should().BeFalse();
    }

    [Fact]
    public async Task ValorLongNaChaveDoFormatoNovoSeriaIlegivelNoFakeComoNoRedis()
    {
        _cache.GravarJson("x", "4");
        var ler = () => _cache.GetAsync<LimitePedidosAcesso.ContadorDaJanela>("x");
        await ler.Should().ThrowAsync<System.Text.Json.JsonException>();
    }

    [Fact]
    public async Task TravaPresaDeUmaChaveNaoSegraOutraFaixa()
    {
        var ipPreso = "203.0.113.7";
        var ipLivre = Enumerable.Range(1, 500).Select(n => $"198.51.100.{n}")
            .First(ip => !ReferenceEquals(LimitePedidosAcesso.TravaDa(LimitePedidosAcesso.Chave(ip)),
                LimitePedidosAcesso.TravaDa(LimitePedidosAcesso.Chave(ipPreso))));
        var trava = LimitePedidosAcesso.TravaDa(LimitePedidosAcesso.Chave(ipPreso));
        await trava.WaitAsync();
        try
        {
            (await _limite.TentarAsync(ipLivre).WaitAsync(TimeSpan.FromSeconds(2))).Should().BeTrue();
        }
        finally { trava.Release(); }
    }

    [Fact]
    public async Task EsperaPelaTravaPresaEstouraComTimeoutException()
    {
        var limite = new LimitePedidosAcesso(_cache, _relogio, TimeSpan.FromMilliseconds(50));
        var trava = LimitePedidosAcesso.TravaDa(LimitePedidosAcesso.Chave("203.0.113.7"));
        await trava.WaitAsync();
        try
        {
            await limite.Invoking(l => l.TentarAsync("203.0.113.7")).Should().ThrowAsync<TimeoutException>();
        }
        finally { trava.Release(); }
    }
}
