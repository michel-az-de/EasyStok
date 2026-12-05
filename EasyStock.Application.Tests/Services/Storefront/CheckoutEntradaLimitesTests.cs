using EasyStock.Application.Services.Storefront;
using EasyStock.Application.UseCases.Atendimento.Comanda;
using EasyStock.Domain.Entities.Storefront;

namespace EasyStock.Application.Tests.Services.Storefront;

/// <summary>
/// #1719: o checkout do site e o pedido do console aceitavam qualquer quantidade positiva. No laboratório,
/// um visitante sem login criou um pedido com 2.147.483.647 unidades e ocupou a vaga da janela.
/// </summary>
public class CheckoutEntradaLimitesTests
{
    [Theory]
    [InlineData(null, true)]
    [InlineData("24.00", true)]
    [InlineData("24.000000000000004", true)] // soma em ponto flutuante no navegador
    [InlineData("23.99", false)]
    public void Subtotal_visto_confere_em_centavos(string? visto, bool aceita)
    {
        var item = CardapioItem.CriarAvulso(Guid.NewGuid(), "Brigadeiro", 12m);
        decimal? subtotal = visto is null ? null : decimal.Parse(visto, System.Globalization.CultureInfo.InvariantCulture);

        var agir = () => CheckoutCoreService.ExigirSubtotalVisto(
            subtotal, [new ItemPedidoCheckout(item.Id, 2)], new Dictionary<Guid, CardapioItem> { [item.Id] = item });

        if (aceita) agir.Should().NotThrow();
        else agir.Should().Throw<PrecoAlteradoCheckoutException>().Which.SubtotalItens.Should().Be(24m);
    }

    [Theory]
    [InlineData(100)]
    [InlineData(int.MaxValue)]
    public void Quantidade_acima_do_teto_e_recusada(int qtd)
    {
        var agir = () => CheckoutCoreService.ValidarEntrada("01310100", [(Guid.NewGuid(), qtd)]);

        agir.Should().Throw<RegraDeDominioVioladaException>().WithMessage("*99*");
    }

    [Fact]
    public async Task Pratos_distintos_acima_do_teto_sao_recusados_antes_de_consultar()
    {
        var c = new CheckoutCoreServiceTests.Cenario();
        var ids = Enumerable.Range(0, CheckoutCoreService.MaximoPratosDistintos + 1).Select(_ => Guid.NewGuid()).ToList();

        var agir = () => c.Servico().CarregarItensCardapioAsync(c.Storefront.Id, ids);

        await agir.Should().ThrowAsync<RegraDeDominioVioladaException>().WithMessage("*50 pratos*");
        await c.CardapioRepo.DidNotReceiveWithAnyArgs().ListarPorIdsAsync(default, default!, default);
    }

    // #3478: o teto de 99 valia por linha e não havia teto de linhas.
    [Fact]
    public void Linhas_acima_do_teto_sao_recusadas_mesmo_repetindo_o_prato()
    {
        var linhas = Enumerable.Repeat((Guid.NewGuid(), 1), CheckoutCoreService.MaximoPratosDistintos + 1).ToList();

        var agir = () => CheckoutCoreService.ValidarEntrada("01310100", linhas);

        agir.Should().Throw<RegraDeDominioVioladaException>().WithMessage("*50 linhas*");
    }

    [Fact]
    public void Soma_das_linhas_do_mesmo_prato_acima_do_teto_e_recusada()
    {
        var c = new CheckoutCoreServiceTests.Cenario();
        var menu = new Dictionary<Guid, CardapioItem> { [c.CardapioItemId] = c.CardapioItem };

        var agir = () => CheckoutCoreService.ValidarItens(
            [new(c.CardapioItemId, 99), new(c.CardapioItemId, 99), new(c.CardapioItemId, 99)], menu);

        agir.Should().Throw<RegraDeDominioVioladaException>().WithMessage("*99*");
    }

    [Fact]
    public void Sem_porcao_e_porcao_padrao_somam_juntas_e_porcoes_diferentes_nao()
    {
        var c = new CheckoutCoreServiceTests.Cenario();
        var p300 = CardapioItemVariacao.Criar(c.CardapioItem.Id, "300 g", 28m, ordemExibicao: 0, ehPadrao: true);
        var p800 = CardapioItemVariacao.Criar(c.CardapioItem.Id, "800 g", 62m, ordemExibicao: 1);
        c.CardapioItem.AdicionarVariacao(p300);
        c.CardapioItem.AdicionarVariacao(p800);
        var menu = new Dictionary<Guid, CardapioItem> { [c.CardapioItemId] = c.CardapioItem };

        var mesmaPorcao = () => CheckoutCoreService.ValidarItens(
            [new(c.CardapioItemId, 99), new(c.CardapioItemId, 1, null, p300.Id)], menu);
        var porcoesDiferentes = () => CheckoutCoreService.ValidarItens(
            [new(c.CardapioItemId, 99, null, p300.Id), new(c.CardapioItemId, 99, null, p800.Id)], menu);

        mesmaPorcao.Should().Throw<RegraDeDominioVioladaException>().WithMessage("*99*");
        porcoesDiferentes.Should().NotThrow();
    }

    // #3499: o teto técnico da equipe vale na linha e na soma; o teto de 50 linhas não muda.
    [Fact]
    public void Teto_da_equipe_vale_na_linha_e_na_soma_sem_mudar_o_de_linhas()
    {
        const int teto = CheckoutCoreService.QuantidadeMaximaPorItemDaEquipe;
        var c = new CheckoutCoreServiceTests.Cenario();
        var menu = new Dictionary<Guid, CardapioItem> { [c.CardapioItemId] = c.CardapioItem };
        teto.Should().Be(9_999);

        var noTeto = () => CheckoutCoreService.ValidarEntrada("01310100", [(Guid.NewGuid(), teto)], teto);
        var acimaNaLinha = () => CheckoutCoreService.ValidarEntrada("01310100", [(Guid.NewGuid(), teto + 1)], teto);
        var muitasLinhas = () => CheckoutCoreService.ValidarEntrada("01310100",
            Enumerable.Repeat((Guid.NewGuid(), 1), CheckoutCoreService.MaximoPratosDistintos + 1).ToList(), teto);
        var somaNoTeto = () => CheckoutCoreService.ValidarItens(
            [new(c.CardapioItemId, 5_000), new(c.CardapioItemId, 4_999)], menu, teto);
        var somaAcima = () => CheckoutCoreService.ValidarItens(
            [new(c.CardapioItemId, 5_000), new(c.CardapioItemId, 5_000)], menu, teto);
        var padrao = () => CheckoutCoreService.ValidarItens(
            [new(c.CardapioItemId, 60), new(c.CardapioItemId, 60)], menu);

        noTeto.Should().NotThrow();
        acimaNaLinha.Should().Throw<RegraDeDominioVioladaException>().WithMessage("*até 9999.*");
        muitasLinhas.Should().Throw<RegraDeDominioVioladaException>().WithMessage("*50 linhas*");
        somaNoTeto.Should().NotThrow();
        somaAcima.Should().Throw<RegraDeDominioVioladaException>().WithMessage("*até 9999.*");
        padrao.Should().Throw<RegraDeDominioVioladaException>().WithMessage("*até 99.*");
    }

    [Fact]
    public void Quantidade_no_teto_passa()
    {
        CheckoutCoreService.ValidarEntrada("01310100", [(Guid.NewGuid(), CheckoutCoreService.QuantidadeMaximaPorItem)])
            .Should().Be("01310100");
    }

    [Fact]
    public void Prazo_das_janelas_consulta_cada_prato_uma_vez_e_ate_o_teto_da_comanda()
    {
        var repetido = Guid.NewGuid();
        var pedidos = Enumerable.Repeat(repetido, 40).Concat(Enumerable.Range(0, 200).Select(_ => Guid.NewGuid())).ToList();

        var consultados = ListarJanelasAtendimentoUseCase.ItensParaPrazo(pedidos);

        consultados.Should().OnlyHaveUniqueItems();
        consultados.Should().HaveCount(ListarJanelasAtendimentoUseCase.MaximoItens);
        consultados.Should().Contain(repetido);
    }
}
