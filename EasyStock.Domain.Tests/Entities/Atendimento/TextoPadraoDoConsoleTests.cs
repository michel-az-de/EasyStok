using EasyStock.Domain.Entities.Atendimento;
using FluentAssertions;

namespace EasyStock.Domain.Tests.Entities.Atendimento;

/// <summary>
/// S89 (#3461): a dona lê no Console o mesmo texto que o cliente recebe. O padrão de "Pagamento confirmado" vive em C#
/// (<see cref="RegraAutomatica.TextoPadraoPagamentoConfirmado"/>) e em <c>automacao.js</c>: os dois têm de ser iguais.
/// </summary>
public class TextoPadraoDoConsoleTests
{
    private static string AutomacaoJs()
    {
        var pasta = new DirectoryInfo(AppContext.BaseDirectory);
        while (pasta is not null && !File.Exists(Path.Combine(pasta.FullName, "EasyStock.Console", "src", "dominio", "automacao.js")))
            pasta = pasta.Parent;
        pasta.Should().NotBeNull("o teste lê o automacao.js do repositório");
        return File.ReadAllText(Path.Combine(pasta!.FullName, "EasyStock.Console", "src", "dominio", "automacao.js"));
    }

    [Fact]
    public void ConsoleTemOMesmoTextoPadraoDePagamentoConfirmadoDoServidor()
    {
        AutomacaoJs().Should().Contain($"texto: '{RegraAutomatica.TextoPadraoPagamentoConfirmado}'");
    }

    [Fact]
    public void ConsoleTemOsTextosDeQuedaDoReciboDoServidor()
    {
        AutomacaoJs().Should().Contain($"'{RegraAutomatica.TextoPadraoPagamentoConfirmadoSemRecibo}'")
            .And.Contain($"'{RegraAutomatica.TextoPadraoPagamentoConfirmadoSemForma}'");
    }
}
