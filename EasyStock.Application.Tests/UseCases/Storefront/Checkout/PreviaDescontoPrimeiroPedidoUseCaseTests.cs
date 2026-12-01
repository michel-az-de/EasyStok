using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Application.Services.Storefront;
using EasyStock.Application.Tests.Helpers;
using EasyStock.Application.UseCases.Storefront.Checkout;
using EasyStock.Domain.Entities.Storefront;
using EasyStock.Domain.Exceptions.Storefront;
using EasyStock.TestHelpers;
using Microsoft.Extensions.Logging.Abstractions;
using StorefrontEntity = EasyStock.Domain.Entities.Storefront.Storefront;

namespace EasyStock.Application.Tests.UseCases.Storefront.Checkout;

/// <summary>#3545: a prévia pública do desconto de primeiro pedido, com os pratos de R$ 125,00 (5 × R$ 25,00).</summary>
public class PreviaDescontoPrimeiroPedidoUseCaseTests
{
    private const string Slug = "casa-da-baba";
    private static readonly Guid CardapioItemId = Guid.NewGuid();

    private static PreviaDescontoPrimeiroPedidoUseCase Build(
        StorefrontEntity? storefront, DateTimeOffset agora, out ITenantContextAccessor tenant)
    {
        var storefrontRepo = Substitute.For<IStorefrontRepository>();
        storefrontRepo.GetBySlugAsync(Slug, Arg.Any<CancellationToken>()).Returns(storefront);

        var cardapioRepo = Substitute.For<ICardapioItemRepository>().ListarPeloGetById();
        if (storefront is not null)
        {
            var produto = new EasyStock.Domain.Entities.Produto
            {
                Id = Guid.NewGuid(),
                Nome = "Brigadeiro",
                PrecoReferencia = EasyStock.Domain.ValueObjects.Dinheiro.FromDecimal(25m),
            };
            var item = CardapioItem.CriarAPartirDeProduto(storefront.Id, produto);
            item.TornarVisivel();
            item.Produto = produto;
            typeof(CardapioItem).GetProperty("Id")!.SetValue(item, CardapioItemId);
            cardapioRepo.GetByIdAsync(storefront.Id, CardapioItemId, Arg.Any<CancellationToken>()).Returns(item);
        }

        var time = new FakeTimeProvider(agora);
        var core = new CheckoutCoreService(
            storefrontRepo, cardapioRepo, Substitute.For<IJanelaEntregaRepository>(),
            Substitute.For<IBloqueioEntregaRepository>(), null!, Substitute.For<IVagaOcupadaRepository>(),
            Substitute.For<IPedidoStorefrontRepository>(), Substitute.For<IExpedienteLojaRepository>(),
            NullLogger<CheckoutCoreService>.Instance, time, EnderecoEntregaPedidoTeste.Criar());

        tenant = Substitute.For<ITenantContextAccessor>();
        return new PreviaDescontoPrimeiroPedidoUseCase(storefrontRepo, core, tenant, time);
    }

    private static StorefrontEntity Loja(decimal? percentual, DateOnly? ate)
    {
        var loja = StorefrontEntity.Criar(Guid.NewGuid(), Slug, "Casa da Baba", 0m);
        loja.Ativar();
        if (percentual is not null)
            loja.DefinirDescontoPrimeiroPedido(percentual, ate);
        return loja;
    }

    private static readonly IReadOnlyList<CheckoutItemInput> Pratos = [new(CardapioItemId, 5)];
    private static readonly DateTimeOffset Dia20 = new(2026, 12, 20, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Dia21 = new(2026, 12, 21, 15, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Loja_com_10_por_cento_valido_devolve_percentual_e_desconto_em_centavos()
    {
        var loja = Loja(10m, new DateOnly(2026, 12, 20));
        var uc = Build(loja, Dia20, out var tenant);

        var result = await uc.ExecuteAsync(Slug, Pratos);

        result.Percentual.Should().Be(10m);
        result.DescontoCentavos.Should().Be(1250);
        tenant.Received().SetCurrentTenant(loja.EmpresaId);
    }

    [Fact]
    public async Task Promocao_desligada_devolve_zero()
    {
        var uc = Build(Loja(null, null), Dia20, out _);

        var result = await uc.ExecuteAsync(Slug, Pratos);

        result.Percentual.Should().Be(0m);
        result.DescontoCentavos.Should().Be(0);
    }

    [Fact]
    public async Task Promocao_vencida_devolve_zero()
    {
        var uc = Build(Loja(10m, new DateOnly(2026, 12, 20)), Dia21, out _);

        var result = await uc.ExecuteAsync(Slug, Pratos);

        result.Percentual.Should().Be(0m);
        result.DescontoCentavos.Should().Be(0);
    }

    [Fact]
    public async Task Loja_inexistente_lanca_StorefrontNaoEncontradoException()
    {
        var uc = Build(null, Dia20, out _);

        var act = () => uc.ExecuteAsync(Slug, Pratos);

        await act.Should().ThrowAsync<StorefrontNaoEncontradoException>();
    }
}
