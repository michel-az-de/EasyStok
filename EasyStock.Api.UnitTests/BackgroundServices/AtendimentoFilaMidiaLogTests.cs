using EasyStock.Api.BackgroundServices;
using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Seguranca;
using EasyStock.Application.UseCases.Atendimento.Webhook;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Infra.Postgre.Data;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace EasyStock.Api.UnitTests.BackgroundServices;

/// <summary>#3609: a varredura de mídia que falha loga só o rastro do wamid, que carrega o contato do cliente.</summary>
public sealed class AtendimentoFilaMidiaLogTests
{
    private static readonly TimeSpan Teto = TimeSpan.FromSeconds(10);

    [Theory]
    [InlineData("wpp:loja:false_551132654321@c.us_3EB0ABC", "551132654321")]
    [InlineData("wpp:loja:false_123456789012345@lid_3EB0DEF", "123456789012345")]
    public async Task Varredura_que_falha_loga_so_o_rastro_do_wamid(string wamid, string contato)
    {
        var mensagem = Mensagem.Entrada(Guid.NewGuid(), Guid.NewGuid(), DateTime.UtcNow, TipoConteudoMensagem.Imagem, externoId: wamid);
        mensagem.AguardarMidia("media-x", DateTime.UtcNow);
        var conversas = Substitute.For<IConversaRepository>();
        conversas.ListarMidiasPendentesComLockAsync(default, default, default).ReturnsForAnyArgs([mensagem]);
        var uow = Substitute.For<IUnitOfWork>();
        uow.ExecuteInTransactionSemRetryAsync(Arg.Any<Func<CancellationToken, Task<IReadOnlyList<ArmazenarMidiaWhatsAppJob>>>>(),
                Arg.Any<CancellationToken>())
            .Returns(c => c.Arg<Func<CancellationToken, Task<IReadOnlyList<ArmazenarMidiaWhatsAppJob>>>>()(c.Arg<CancellationToken>()));
        var options = new DbContextOptionsBuilder<EasyStockDbContext>().UseInMemoryDatabase($"midia-{Guid.NewGuid()}").Options;
        var services = new ServiceCollection();
        services.AddScoped(_ => new EasyStockDbContext(options));
        services.AddScoped(_ => new ReservarMidiasPendentesUseCase(conversas, uow, TimeProvider.System));
        // ProcessarMidiaWhatsAppJobUseCase fica de fora: o GetRequiredService falha e o job cai no catch da varredura.
        using var provedor = services.BuildServiceProvider();
        var logger = new LoggerQueGuarda();
        var servico = new AtendimentoFilaMidiaBackgroundService(provedor, Substitute.For<IQueueService>(),
            new ConfigurationBuilder().Build(), logger);

        await servico.StartAsync(CancellationToken.None);
        string linha;
        try { linha = await logger.Varredura.Task.WaitAsync(Teto); }
        finally { await servico.StopAsync(CancellationToken.None); }

        linha.Should().NotContain(wamid).And.NotContain(contato).And.Contain(RastroWamid.De(wamid));
    }

    private sealed class LoggerQueGuarda : ILogger<AtendimentoFilaMidiaBackgroundService>
    {
        public TaskCompletionSource<string> Varredura { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            var texto = formatter(state, null);
            if (!texto.StartsWith("Varredura de mídia", StringComparison.Ordinal)) return;
            Varredura.TrySetResult(texto + " | " + string.Join(" | ",
                (state as IEnumerable<KeyValuePair<string, object?>>)?.Select(kv => $"{kv.Key}={kv.Value}") ?? []));
        }
    }
}
