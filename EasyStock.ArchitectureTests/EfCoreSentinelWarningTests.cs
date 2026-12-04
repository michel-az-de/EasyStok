using EasyStock.Infra.Postgre.Data;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace EasyStock.ArchitectureTests;

/// <summary>
/// #3623: propriedade com default gerado pelo banco e sem sentinel faz o EF avisar a cada start
/// (e, no caso do bool com default true, descarta o false explicito no INSERT).
/// </summary>
[Trait("Category", "Architecture")]
public class EfCoreSentinelWarningTests
{
    [Fact]
    public void Modelo_Nao_Tem_Default_Gerado_Sem_Sentinel()
    {
        var avisos = new List<string>();
        var options = new DbContextOptionsBuilder<EasyStockDbContext>()
            .UseNpgsql("Host=fake;Database=fake;Username=fake;Password=fake")
            .EnableServiceProviderCaching(false) // modelo novo: o cache global calaria os avisos
            .LogTo(avisos.Add, LogLevel.Warning)
            .Options;
        using var context = new EasyStockDbContext(options);

        _ = context.Model;

        var semSentinel = avisos
            .Where(a => a.Contains("has no configured sentinel value"))
            .Select(a => a[a.IndexOf("The '", StringComparison.Ordinal)..a.IndexOf(" is configured", StringComparison.Ordinal)])
            .Distinct()
            .ToList();

        semSentinel.Should().BeEmpty("cada propriedade deve declarar HasSentinel (#3623): {0}", string.Join("; ", semSentinel));
    }
}
