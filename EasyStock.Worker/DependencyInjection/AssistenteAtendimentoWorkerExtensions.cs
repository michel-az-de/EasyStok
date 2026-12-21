using EasyStock.Infra.Async.Atendimento;
using EasyStock.Infra.Integrations.DependencyInjection;
using EasyStock.Worker.BackgroundServices;

namespace EasyStock.Worker.DependencyInjection;

/// <summary>
/// Tudo que o turno da assistente de atendimento (#3900, modo sombra) precisa no Worker, num lugar só: o turno, o caminho
/// de falha, a trava, a rodada e o serviço, mais os clientes de CEP e geocodificação que as consultas da assistente
/// (validar endereço, calcular frete) resolvem. Só a API os registrava e o turno não resolvia no Worker. Fica no Worker
/// porque o Infra.Async não referencia o Infra.Integrations.
/// </summary>
public static class AssistenteAtendimentoWorkerExtensions
{
    public static IServiceCollection AddEasyStockAssistenteAtendimentoNoWorker(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<IExecucaoDoTurnoAssistente, ExecucaoDoTurnoAssistente>();
        services.AddScoped<IFalhaDoTurnoAssistente, FalhaDoTurnoAssistente>();
        services.AddSingleton<ITravaPorConversa, TravaPorConversaPostgres>();
        services.AddSingleton<RodadaDeTurnosAssistente>();
        services.AddHostedService<TurnosAssistenteBackgroundService>();
        services.AddEasyStockCepLookup(configuration);
        services.AddEasyStockGeocoding(configuration);
        return services;
    }
}
