using EasyStock.Api.Observability.Logging;
using EasyStock.Application.Seguranca;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;

namespace EasyStock.Api.UnitTests.Observability.Logging;

/// <summary>I4.5 (#1698): webhook entra em log e span pelo molde da rota; corpo de autenticação não entra.</summary>
[Trait("Category", "SecurityRegression")]
public class CaminhoDoLogTests
{
    private const string Canario = "CANARIO-9f3a7c21d4";

    private static DefaultHttpContext Contexto(string caminho, string? molde)
    {
        var contexto = new DefaultHttpContext();
        contexto.Request.Path = caminho;
        if (molde is not null)
            contexto.SetEndpoint(new RouteEndpoint(_ => Task.CompletedTask, RoutePatternFactory.Parse(molde), 0, null, molde));
        return contexto;
    }

    [Fact]
    public void Webhook_registra_o_molde_da_rota()
    {
        var contexto = Contexto($"/api/webhooks/{Canario}", "api/webhooks/{provedor}");

        CaminhoDoLog.De(contexto).Should().Be("/api/webhooks/{provedor}");
    }

    [Fact]
    public void Webhook_que_falhou_registra_o_molde_guardado_pelo_handler_de_excecao()
    {
        // #3621: o UseExceptionHandler abaixo do log limpa o endpoint antes de o log ser montado; o molde
        // segue no IExceptionHandlerFeature.
        var contexto = Contexto($"/api/webhooks/{Canario}", molde: null);
        var molde = "api/webhooks/{provedor}";
        contexto.Features.Set<Microsoft.AspNetCore.Diagnostics.IExceptionHandlerFeature>(new Microsoft.AspNetCore.Diagnostics.ExceptionHandlerFeature
        {
            Error = new InvalidOperationException(),
            Path = $"/api/webhooks/{Canario}",
            Endpoint = new RouteEndpoint(_ => Task.CompletedTask, RoutePatternFactory.Parse(molde), 0, null, molde),
        });

        CaminhoDoLog.De(contexto).Should().Be("/api/webhooks/{provedor}").And.NotContain(Canario);
    }

    [Fact]
    public void Webhook_sem_rota_casada_nao_registra_o_caminho()
    {
        var contexto = Contexto($"/api/webhooks/whatsapp/{Canario}/extra", molde: null);

        CaminhoDoLog.De(contexto).Should().Be(CaminhoDoLog.WebhookSemRota).And.NotContain(Canario);
    }

    [Fact]
    public void Fora_de_webhook_o_caminho_continua_inteiro()
    {
        var contexto = Contexto("/api/pedidos/42", "api/pedidos/{id}");

        CaminhoDoLog.De(contexto).Should().Be("/api/pedidos/42");
        CaminhoDoLog.EhWebhook(Contexto("/api/webhooksfalso/x", null)).Should().BeFalse();
    }

    // #1725-3: o token da comanda vai no caminho; quem lesse o log abriria a comanda por 24 h.
    [Theory]
    [InlineData("/api/storefront/cardapio-conversa/" + Canario, "/api/storefront/cardapio-conversa/{token}")]
    [InlineData("/api/storefront/cardapio-conversa/" + Canario + "/comanda", "/api/storefront/cardapio-conversa/{token}/comanda")]
    [InlineData("/API/Storefront/Cardapio-Conversa/" + Canario + "/stream", "/api/storefront/cardapio-conversa/{token}/stream")]
    public void Token_da_comanda_sai_mascarado(string caminho, string esperado)
    {
        var contexto = Contexto(caminho, molde: null);

        CaminhoDoLog.TemSegredo(contexto).Should().BeTrue();
        CaminhoDoLog.De(contexto).Should().Be(esperado).And.NotContain(Canario);
    }

    // #2668: o token do download do relatório vai no caminho; quem lesse o log baixaria o artefato por 15 min.
    [Theory]
    [InlineData("/api/reports/artefatos/" + Canario, "/api/reports/artefatos/{token}")]
    [InlineData("/API/Reports/Artefatos/" + Canario, "/api/reports/artefatos/{token}")]
    public void Token_do_artefato_de_relatorio_sai_mascarado(string caminho, string esperado)
    {
        var contexto = Contexto(caminho, molde: null);

        CaminhoDoLog.TemSegredo(contexto).Should().BeTrue();
        CaminhoDoLog.De(contexto).Should().Be(esperado).And.NotContain(Canario);
    }

    [Theory]
    [InlineData("/oauth/token")]
    [InlineData("/v1/OAuth/access_token")]
    [InlineData("/api/auth/login")]
    public void Corpo_de_endpoint_de_autenticacao_nunca_e_registrado(string caminho)
    {
        var registro = CorpoDeProvedor.ParaRegistro(caminho, "{\"qualquer_campo\":\"" + Canario + "\"}");

        registro.Should().Be(CorpoDeProvedor.Omitido);
    }

    [Theory]
    [InlineData("/v1/payments/20359978")]
    [InlineData("/authorized_payments/1")]
    [InlineData("/v1/card_tokens")]
    public void Corpo_de_endpoint_comum_continua_registrado(string caminho)
    {
        CorpoDeProvedor.ParaRegistro(caminho, "{\"message\":\"not_found\"}").Should().Be("{\"message\":\"not_found\"}");
    }

    [Fact]
    public void Corpo_comum_e_redigido_antes_do_corte()
    {
        // O token atravessa o limite: cortar antes de redigir deixaria a ponta dele em claro.
        var corpo = new string('x', 480) + " {\"access_token\":\"" + Canario + Canario + "\"}";

        var registro = CorpoDeProvedor.ParaRegistro("/v1/payments/1", corpo);

        registro.Length.Should().BeLessThanOrEqualTo(500);
        registro.Should().NotContain("CANARIO");
    }
}
