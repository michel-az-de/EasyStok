using EasyStock.Application.DependencyInjection;
using Microsoft.Extensions.DependencyInjection;

namespace EasyStock.Application.Tests.DependencyInjection;

// #1178: use case do atendimento entra por convenção, para uma spec nova não precisar editar o arquivo de registro
// (conflito entre PRs paralelas).
public class AtendimentoRegistroConvencaoTests
{
    private const string NamespaceUseCases = "EasyStock.Application.UseCases.Atendimento";

    [Fact]
    public void TodoUseCaseDoAtendimentoFicaRegistrado()
    {
        var registrados = new ServiceCollection().AddEasyStockAtendimentoUseCases().Select(d => d.ServiceType).ToHashSet();
        var useCases = typeof(ServiceCollectionExtensions).Assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false, IsPublic: true, IsGenericTypeDefinition: false }
                && t.Name.EndsWith("UseCase", StringComparison.Ordinal)
                && (t.Namespace == NamespaceUseCases || t.Namespace?.StartsWith(NamespaceUseCases + ".", StringComparison.Ordinal) == true))
            .ToList();

        useCases.Should().HaveCountGreaterThanOrEqualTo(130, "havia 137 use cases do atendimento em 2026-12-14");
        useCases.Where(t => !registrados.Contains(t)).Should().BeEmpty();
    }
}
