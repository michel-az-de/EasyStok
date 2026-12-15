using EasyStock.Application.Services.Auth;
using FluentAssertions;
using Microsoft.Extensions.Configuration;

namespace EasyStock.Api.UnitTests.Auth;

/// <summary>
/// #3777 (revisão): sem modelo próprio, o link sairia da primeira origem do Cors, que em produção é um host antigo, e o
/// botão do e-mail abriria uma página sem a tela de confirmar. Os appsettings reais de produção fixam o console.
/// </summary>
public class LinkConfirmacaoEmailProducaoTests
{
    [Fact]
    public void Appsettings_reais_de_producao_mandam_o_link_para_a_tela_do_console()
    {
        var raiz = new DirectoryInfo(AppContext.BaseDirectory);
        while (raiz is not null && !File.Exists(Path.Combine(raiz.FullName, "EasyStok.CI.slnf")))
            raiz = raiz.Parent;
        raiz.Should().NotBeNull("o teste lê os appsettings da API a partir da raiz do repositório");
        var api = Path.Combine(raiz!.FullName, "EasyStock.Api");
        var config = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(api, "appsettings.json"))
            .AddJsonFile(Path.Combine(api, "appsettings.Production.json"))
            .Build();

        LinkConfirmacaoEmail.Montar(config, "tok/1").Should().Be("https://app.easystok.online/#/confirmar-email?t=tok%2F1");
    }
}
