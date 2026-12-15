using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.UseCases.Atendimento.Entregas;

namespace EasyStock.Application.Tests.UseCases.Atendimento.Entregas;

internal static class ComTravaFalsaExtensions
{
    /// <summary>Sem banco não há trava: o repositório falso só executa a ação (a trava de verdade tem teste de integração).</summary>
    public static ICorridaExternaRepository ExecutaSemTrava(this ICorridaExternaRepository corridas)
    {
        corridas.ComTravaAsync(Arg.Any<Guid>(), Arg.Any<Guid>(),
                Arg.Any<Func<CancellationToken, Task<ResultadoCancelamento>>>(), Arg.Any<CancellationToken>())
            .Returns(c => c.ArgAt<Func<CancellationToken, Task<ResultadoCancelamento>>>(2)(c.ArgAt<CancellationToken>(3)));
        return corridas;
    }
}
