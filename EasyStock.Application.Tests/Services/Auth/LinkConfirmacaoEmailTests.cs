using EasyStock.Application.Services.Auth;
using Microsoft.Extensions.Configuration;

namespace EasyStock.Application.Tests.Services.Auth;

/// <summary>#3777: o link de confirmar e-mail abre a página do console, com o token no fragmento (fora do log de acesso).</summary>
public class LinkConfirmacaoEmailTests
{
    private static string? Montar(string token, params (string Chave, string Valor)[] configuracao) =>
        LinkConfirmacaoEmail.Montar(
            new ConfigurationBuilder().AddInMemoryCollection(configuracao.ToDictionary(c => c.Chave, c => (string?)c.Valor)).Build(), token);

    [Fact]
    public void ModeloProprioVence() =>
        Montar("abc", ("Auth:LinkConfirmacaoEmail", "https://painel.exemplo.test/#/confirmar-email?t={0}"), ("Auth:LinkConvite", "https://outro.test/#/convite?t={0}"))
            .Should().Be("https://painel.exemplo.test/#/confirmar-email?t=abc");

    [Fact]
    public void SemModeloUsaAOrigemDoConvite() =>
        Montar("a b&c", ("Auth:LinkConvite", "https://app.exemplo.test/#/convite?t={0}"), ("Auth:TrustedLinkOrigins:0", "https://web.exemplo.test"))
            .Should().Be("https://app.exemplo.test/#/confirmar-email?t=a%20b%26c");

    [Fact]
    public void SemConviteUsaAPrimeiraOrigemConfiavel() =>
        Montar("abc", ("Auth:TrustedLinkOrigins:0", "https://app.exemplo.test/"))
            .Should().Be("https://app.exemplo.test/#/confirmar-email?t=abc");

    [Fact]
    public void SemOrigemOuComModeloSemLugarParaOTokenNaoHaLink()
    {
        Montar("abc").Should().BeNull();
        Montar("abc", ("Auth:LinkConfirmacaoEmail", "https://app.exemplo.test/#/confirmar-email")).Should().BeNull();
    }
}
