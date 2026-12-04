using System.Diagnostics;
using EasyStock.Api.Observability;
using EasyStock.Application.Ports.Output.Observability;
using EasyStock.Domain.Exceptions;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Serilog.Extensions.Hosting;

namespace EasyStock.Api.UnitTests.Middleware;

/// <summary>
/// #3621: o Serilog grava 500 fixo quando a exceção atravessa o log de requisição. Login com senha errada
/// respondia 401 ao cliente e aparecia no log como "responded 500 (0 bytes)".
/// </summary>
public class LogDeRequisicaoStatusRealTests
{
    [Fact]
    public async Task Com_handler_abaixo_do_log_a_senha_errada_sai_no_log_como_401()
    {
        var sink = new ColetorDeEventos();
        var pipeline = MontarPipeline(sink, handlerAbaixoDoLog: true);
        var ctx = new DefaultHttpContext();
        ctx.Response.Body = new MemoryStream();

        await pipeline(ctx);

        ctx.Response.StatusCode.Should().Be(StatusCodes.Status401Unauthorized);
        var evento = sink.Eventos.Should().ContainSingle(e => e.MessageTemplate.Text.Contains("responded")).Subject;
        ((ScalarValue)evento.Properties["StatusCode"]).Value.Should().Be(401);
        evento.Level.Should().BeOneOf(LogEventLevel.Verbose, LogEventLevel.Debug, LogEventLevel.Information, LogEventLevel.Warning);
        evento.Exception.Should().BeNull();
    }

    [Fact]
    public async Task Sem_handler_abaixo_do_log_o_serilog_grava_500_mesmo_com_o_cliente_recebendo_401()
    {
        // Caracteriza o defeito: é por isso que o pipeline precisa do segundo handler.
        var sink = new ColetorDeEventos();
        var pipeline = MontarPipeline(sink, handlerAbaixoDoLog: false);
        var ctx = new DefaultHttpContext();
        ctx.Response.Body = new MemoryStream();

        await pipeline(ctx);

        ctx.Response.StatusCode.Should().Be(StatusCodes.Status401Unauthorized);
        var evento = sink.Eventos.Should().ContainSingle(e => e.MessageTemplate.Text.Contains("responded")).Subject;
        ((ScalarValue)evento.Properties["StatusCode"]).Value.Should().Be(500);
    }

    [Fact]
    public async Task Erro_inesperado_segue_como_Error_500_e_conta_a_falha_uma_vez()
    {
        var sink = new ColetorDeEventos();
        var metricas = Substitute.For<IOperationalMetrics>();
        var pipeline = MontarPipeline(sink, handlerAbaixoDoLog: true, metricas, new Exception("boom"));
        var ctx = new DefaultHttpContext();
        ctx.Response.Body = new MemoryStream();

        await pipeline(ctx);

        ctx.Response.StatusCode.Should().Be(StatusCodes.Status500InternalServerError);
        var evento = sink.Eventos.Should().ContainSingle(e => e.MessageTemplate.Text.Contains("responded")).Subject;
        ((ScalarValue)evento.Properties["StatusCode"]).Value.Should().Be(500);
        evento.Level.Should().Be(LogEventLevel.Error);
        metricas.Received(1).IncrementFalhasOperacao(Arg.Any<string>());
    }

    private static RequestDelegate MontarPipeline(ColetorDeEventos sink, bool handlerAbaixoDoLog,
        IOperationalMetrics? metricas = null, Exception? erro = null)
    {
        var logger = new LoggerConfiguration().MinimumLevel.Verbose().WriteTo.Sink(sink).CreateLogger();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMetrics();
        services.AddSingleton(new DiagnosticListener("Microsoft.AspNetCore"));
        services.AddSingleton(new DiagnosticContext(logger));
        services.AddSingleton(metricas ?? Substitute.For<IOperationalMetrics>());
        services.AddProblemDetails();
        services.AddExceptionHandler<GlobalExceptionHandler>();

        var app = new ApplicationBuilder(services.BuildServiceProvider());
        app.UseExceptionHandler();
        app.UseSerilogRequestLogging(o => o.Logger = logger);
        if (handlerAbaixoDoLog)
            app.UseExceptionHandler();
        app.Run(_ => throw (erro ?? new CredenciaisInvalidasException()));
        return app.Build();
    }

    private sealed class ColetorDeEventos : ILogEventSink
    {
        public List<LogEvent> Eventos { get; } = [];
        public void Emit(LogEvent logEvent) => Eventos.Add(logEvent);
    }
}
