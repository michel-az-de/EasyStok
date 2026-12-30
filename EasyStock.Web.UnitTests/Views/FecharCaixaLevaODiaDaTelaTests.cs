using System.Text.RegularExpressions;
using EasyStock.Web.Models.Api;
using EasyStock.Web.Models.ViewModels.Caixa;
using FluentAssertions;

namespace EasyStock.Web.UnitTests.Views;

/// <summary>#4159: o formulário de fechar leva o dia da sessão que a tela mostra. Sem ele, a tela parada no caixa de
/// ontem fechava o de hoje, e fechamento não se desfaz.</summary>
public class FecharCaixaLevaODiaDaTelaTests
{
    [Theory]
    [InlineData(null, "2026-10-28")]
    [InlineData("2026-10-11", "2026-10-11")]
    public async Task Formulario_de_fechar_leva_o_dia_da_sessao(string? abertoDesde, string esperado)
    {
        var dia = new CaixaDia
        {
            Data = new DateOnly(2026, 10, 28),
            Aberto = true,
            AberturaPendenteCrossDay = abertoDesde is not null,
            AbertoDesde = abertoDesde is null ? null : DateOnly.Parse(abertoDesde, System.Globalization.CultureInfo.InvariantCulture),
        };

        var html = await QuantidadeFracionadaNasViewsTests.RenderizarAsync("/Views/Caixa/Index.cshtml",
            new CaixaOperacaoViewModel { DataSelecionada = dia.Data, Dia = dia });

        var formulario = Regex.Match(html, @"<form[^>]*action=""/caixa/fechar"".*?</form>", RegexOptions.Singleline).Value;
        formulario.Should().Contain($"""<input type="hidden" name="data" value="{esperado}" />""");
    }
}
