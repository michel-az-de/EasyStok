using EasyStock.Application.DependencyInjection;
using EasyStock.Application.Services.Atendimento;
using EasyStock.Application.Ports.Output.Integrations;
using EasyStock.Application.Services.Atendimento.Ferramentas;
using EasyStock.Application.UseCases.Atendimento.Entregas;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace EasyStock.Application.Tests.DependencyInjection;

/// <summary>
/// #3449 (S77): o cardápio pelo WhatsApp resolve pelo registro de produção do Atendimento com <c>ValidateScopes</c>.
/// Só as portas de saída (<c>EasyStock.Application.Ports.Output</c>) viram substitutos, porque o banco e a Meta não
/// entram no teste; qualquer outra dependência sem registro quebra aqui, como quebraria na Api.
/// </summary>
public class AtendimentoCardapioRegistroTests
{
    private const string NamespacePortasDeSaida = "EasyStock.Application.Ports.Output";

    [Fact]
    public void CardapioResolvePeloRegistroDeProducaoComValidacaoDeEscopo()
    {
        var servicos = new ServiceCollection()
            .AddLogging()
            .AddOptions()
            .AddSingleton<IConfiguration>(new ConfigurationBuilder().Build())
            .AddSingleton(TimeProvider.System)
            .AddEasyStockApplication()
            // Registrado pela Api (ApiServicesExtensions), fora do Application; a ferramenta de entrega depende dele.
            .AddScoped<LogisticaUseCases>()
            .AddSingleton(new ConfiguracaoLogistica(Guid.Empty, new FreteEndereco("Cozinha de teste", "Origem sintética", "+5500000000000", 0, 0)));
        ComPortasDeSaidaSubstituidas(servicos, servicos.Select(d => d.ServiceType).ToArray());

        using var provider = servicos.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        using var escopo = provider.CreateScope();
        var resolver = escopo.ServiceProvider;

        resolver.GetRequiredService<EnvioCardapioConversaService>().Should().NotBeNull();
        resolver.GetServices<IFerramentaAgente>().OfType<EnviarCardapioImagemFerramenta>().Should().ContainSingle();
        resolver.GetRequiredService<RespostaSemIa>().Should().NotBeNull();
        resolver.GetRequiredService<AgenteAtendimentoService>().Should().NotBeNull();
    }

    /// <summary>
    /// Percorre os construtores a partir das raízes e troca por substituto toda porta de saída que não tem registro.
    /// Interfaces fora de <see cref="NamespacePortasDeSaida"/> não são substituídas: sem registro, a resolução falha.
    /// </summary>
    private static void ComPortasDeSaidaSubstituidas(IServiceCollection servicos, params Type[] raizes)
    {
        var visitados = new HashSet<Type>();
        var pilha = new Stack<Type>(raizes);
        while (pilha.Count > 0)
        {
            var tipo = pilha.Pop();
            if (!visitados.Add(tipo) || tipo.Namespace?.StartsWith("System", StringComparison.Ordinal) == true) continue;

            var registro = servicos.LastOrDefault(d => d.ServiceType == tipo);
            if (registro is null)
            {
                if (tipo.IsInterface && tipo.Namespace?.StartsWith(NamespacePortasDeSaida, StringComparison.Ordinal) == true)
                    servicos.AddSingleton(tipo, Substitute.For([tipo], Array.Empty<object>()));
                continue;
            }

            if (registro.ImplementationType is { } implementacao)
                foreach (var parametro in implementacao.GetConstructors().SelectMany(c => c.GetParameters()))
                    pilha.Push(parametro.ParameterType);
        }
    }
}
