using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using EasyStock.Infra.Async;
using FluentAssertions;
using Microsoft.Extensions.Caching.StackExchangeRedis;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace EasyStock.Api.IntegrationTests.Infrastructure;

/// <summary>#3779: a validade do contador sobrevive ao incremento no Redis de verdade.</summary>
public sealed class ContadorNoRedisTests : IAsyncLifetime
{
    private static readonly TimeSpan Janela = TimeSpan.FromHours(1);

    private IContainer? _redis;
    private string _endereco = "";

    public async Task InitializeAsync()
    {
        try
        {
            _redis = new ContainerBuilder("redis:7.2").WithPortBinding(6379, true)
                .WithWaitStrategy(Wait.ForUnixContainer().UntilCommandIsCompleted("redis-cli", "ping")).Build();
            await _redis.StartAsync();
            _endereco = $"{_redis.Hostname}:{_redis.GetMappedPublicPort(6379)}";
        }
        catch (Exception) when (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true")
        {
            _endereco = ""; // sem Docker na máquina o teste é pulado; no CI ele falha, para não sumir calado.
        }
    }

    public async Task DisposeAsync()
    {
        if (_redis is not null) await _redis.DisposeAsync();
    }

    [SkippableFact]
    public async Task Incrementar_de_novo_mantem_a_validade_da_chave()
    {
        Skip.If(_endereco.Length == 0, "Docker indisponível.");
        using var redis = new RedisCache(Options.Create(new RedisCacheOptions { Configuration = _endereco }));
        await using var conexao = await ConnectionMultiplexer.ConnectAsync(_endereco);
        var cache = new RedisCacheService(redis, NullLogger<RedisCacheService>.Instance);

        (await cache.IncrementAsync("contador", Janela)).Should().Be(1);
        var primeira = await conexao.GetDatabase().KeyTimeToLiveAsync("contador");
        await Task.Delay(1100);
        (await cache.IncrementAsync("contador", Janela)).Should().Be(2);
        var segunda = await conexao.GetDatabase().KeyTimeToLiveAsync("contador");

        primeira.Should().BeCloseTo(Janela, TimeSpan.FromSeconds(5));
        segunda.Should().BePositive().And.BeLessThan(primeira!.Value);
    }
}
