using EasyStock.Application.Ports.Output.Notifications;
using EasyStock.Application.UseCases.Notifications.Plataforma;
using FluentAssertions;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Internal;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace EasyStock.Infra.Async.UnitTests.Cache;

/// <summary>#3779: a janela do contador começa na primeira contagem e fecha na hora, com uma ou várias contagens no meio.</summary>
public sealed class ContadorComJanelaTests
{
    private static readonly TimeSpan Janela = TimeSpan.FromHours(24);

    private readonly Relogio _relogio = new();
    private readonly MemoryDistributedCache _memoria;
    private readonly RedisCacheService _cache;

    public ContadorComJanelaTests()
    {
        _memoria = new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions { Clock = _relogio }));
        _cache = new RedisCacheService(_memoria, NullLogger<RedisCacheService>.Instance, _relogio);
    }

    [Fact]
    public async Task Contar_de_novo_nao_estende_a_janela_nem_deixa_a_chave_sem_validade()
    {
        (await _cache.IncrementAsync("contador", Janela)).Should().Be(1);
        _relogio.UtcNow += TimeSpan.FromHours(23);
        (await _cache.IncrementAsync("contador", Janela)).Should().Be(2);

        _relogio.UtcNow += TimeSpan.FromHours(1);
        (await _memoria.GetAsync("contador")).Should().BeNull("a janela aberta na primeira contagem fechou");
        (await _cache.IncrementAsync("contador", Janela)).Should().Be(1);
    }

    [Theory]
    [InlineData("7")] // o número solto que a versão anterior gravava
    [InlineData("""{"contagem":3,"fimDaJanela":"2026-12-14T12:00:00+00:00"}""")] // janela que fecha agora
    public async Task Valor_sem_janela_aberta_comeca_de_novo(string gravado)
    {
        await _memoria.SetStringAsync("contador", gravado);

        (await _cache.IncrementAsync("contador", Janela)).Should().Be(1);

        _relogio.UtcNow += Janela;
        (await _memoria.GetAsync("contador")).Should().BeNull();
    }

    [Fact]
    public async Task Contagens_simultaneas_nao_se_perdem()
    {
        // A leitura demora: sem a trava, as cinco leriam a chave ainda vazia.
        byte[]? gravado = null;
        var lento = Substitute.For<IDistributedCache>();
        lento.GetAsync("contador", Arg.Any<CancellationToken>()).Returns(async _ =>
        {
            var lido = gravado;
            await Task.Delay(20);
            return lido;
        });
        lento.SetAsync("contador", Arg.Do<byte[]>(v => gravado = v), Arg.Any<DistributedCacheEntryOptions>(), Arg.Any<CancellationToken>())
            .Returns(Task.CompletedTask);
        var cache = new RedisCacheService(lento, NullLogger<RedisCacheService>.Instance, _relogio);

        var totais = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => cache.IncrementAsync("contador", Janela)));

        totais.Should().BeEquivalentTo([1L, 2L, 3L, 4L, 5L]);
    }

    [Fact]
    public async Task Resposta_automatica_volta_a_sair_depois_da_janela()
    {
        var cliente = Substitute.For<IClienteWhatsAppPlataforma>();
        cliente.EnviarTextoPlataformaAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new ResultadoEnvioPlataforma(DesfechoEnvio.Enviado, "wamid.R"));
        var responder = new ResponderMensagemRecebidaPlataformaUseCase(
            cliente, _cache, NullLogger<ResponderMensagemRecebidaPlataformaUseCase>.Instance);
        var mensagem = new MensagemRecebidaPlataforma("7770009999", "5511999990001", "wamid.IN", "text");

        await responder.ExecuteAsync(mensagem);
        _relogio.UtcNow += TimeSpan.FromHours(23);
        await responder.ExecuteAsync(mensagem);
        await cliente.ReceivedWithAnyArgs(1).EnviarTextoPlataformaAsync(default!, default!, default);

        _relogio.UtcNow += TimeSpan.FromHours(1);
        await responder.ExecuteAsync(mensagem);
        await cliente.ReceivedWithAnyArgs(2).EnviarTextoPlataformaAsync(default!, default!, default);
    }

    /// <summary>O mesmo instante para o cache em memória e para o serviço.</summary>
    private sealed class Relogio : TimeProvider, ISystemClock
    {
        public DateTimeOffset UtcNow { get; set; } = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => UtcNow;
    }
}
