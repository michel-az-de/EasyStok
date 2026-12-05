using EasyStock.Web.Infrastructure;
using FluentAssertions;

namespace EasyStock.Web.UnitTests.Infrastructure;

/// <summary>#3623: a API mapeia /health/live na raiz; a BaseUrl da Web termina em /api e dava 404.</summary>
public class ApiHealthUrlTests
{
    [Theory]
    [InlineData("http://ez-api:8080/api", "http://ez-api:8080/health/live")]
    [InlineData("http://ez-api:8080/api/", "http://ez-api:8080/health/live")]
    [InlineData("http://ez-api:8080/API", "http://ez-api:8080/health/live")]
    [InlineData("http://ez-api:8080", "http://ez-api:8080/health/live")]
    [InlineData("http://ez-api:8080/", "http://ez-api:8080/health/live")]
    [InlineData("https://api.exemplo.com/api", "https://api.exemplo.com/health/live")]
    [InlineData("https://host/prefixo/api/", "https://host/prefixo/health/live")]
    public void Live_Monta_A_Url_Na_Raiz_Da_Api(string baseUrl, string esperado)
        => ApiHealthUrl.Live(baseUrl).Should().Be(esperado);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Live_Sem_BaseUrl_Devolve_Nulo(string? baseUrl)
        => ApiHealthUrl.Live(baseUrl).Should().BeNull();
}
