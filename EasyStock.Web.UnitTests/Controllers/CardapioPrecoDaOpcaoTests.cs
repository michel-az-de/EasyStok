using EasyStock.Web.Controllers;
using EasyStock.Web.Models.ViewModels.Cardapio;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;

namespace EasyStock.Web.UnitTests.Controllers;

/// <summary>
/// #3477: preço vazio ou ilegível ("R$ 49,90") chegava à API como R$ 0. A Web recusa antes de enviar e diz qual
/// opção. O serviço vai nulo de propósito: se o controller tentar enviar, o teste quebra.
/// </summary>
public class CardapioPrecoDaOpcaoTests
{
    private static CardapioController Controller() => new(null!, null!, null!, null!, null!);

    private static CardapioItemFormViewModel Formulario(decimal? preco) => new()
    {
        NomePublico = "Ravioli",
        Opcoes =
        [
            new() { Rotulo = "300 g", PrecoStorefront = 28m },
            new() { Rotulo = "800 g", PrecoStorefront = preco },
        ]
    };

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task Editar_com_opcao_sem_preco_nao_envia_e_cita_a_opcao(int? preco)
    {
        var resposta = await Controller().Atualizar(Guid.NewGuid(), Formulario(preco));

        Erro(resposta).Should().Contain("800 g").And.Contain("preço");
    }

    [Fact]
    public async Task Criar_com_opcao_sem_preco_nao_envia_e_cita_a_opcao()
    {
        var resposta = await Controller().Criar(Formulario(null), foto: null);

        Erro(resposta).Should().Contain("800 g").And.Contain("preço");
    }

    private static string Erro(IActionResult resposta)
    {
        var corpo = resposta.Should().BeOfType<JsonResult>().Subject.Value!;
        corpo.GetType().GetProperty("ok")!.GetValue(corpo).Should().Be(false);
        return (string)corpo.GetType().GetProperty("erro")!.GetValue(corpo)!;
    }
}
