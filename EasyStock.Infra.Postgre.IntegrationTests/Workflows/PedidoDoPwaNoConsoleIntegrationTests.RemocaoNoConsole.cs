using EasyStock.Api.Mobile.DTOs;
using EasyStock.Application.UseCases.RemoverItemPedido;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;

namespace EasyStock.Infra.Postgre.IntegrationTests.Workflows;

/// <summary>#3940: o item que o console remove devolve também o que o aparelho baixou por ele.</summary>
public partial class PedidoDoPwaNoConsoleIntegrationTests
{
    [SkippableFact]
    public async Task ConsoleRemoveItemQueOAparelhoBaixou_OEstoqueVolta_EOReenvioNaoBaixaDeNovo()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await AparelhoManda(provider, s, "pronto", Lasanhas(2));
        (await Saldo(s)).Should().Be(8m);

        await ConsoleRemoveOsItens(provider, s);
        (await Saldo(s)).Should().Be(10m);

        await AparelhoManda(provider, s, "pronto", Lasanhas(2));
        (await Saldo(s)).Should().Be(10m, "o aparelho reenvia a linha que o console tirou");
        await ConsoleCancela(provider, s);
        (await Saldo(s)).Should().Be(10m);
    }

    [SkippableTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ConsoleRemoveUmDeDoisItensDoMesmoProduto_VoltaSoODele(bool removeODoConsolePrimeiro)
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await AparelhoManda(provider, s, "pronto", Lasanhas(2));
        await ConsoleAcrescentaUmaLasanha(provider, s);
        (await Saldo(s)).Should().Be(7m);

        await RemoverOItemComAsync(provider, s, removeODoConsolePrimeiro ? 1m : 2m);
        (await Saldo(s)).Should().Be(removeODoConsolePrimeiro ? 8m : 9m);
        await RemoverOItemComAsync(provider, s, removeODoConsolePrimeiro ? 2m : 1m);
        (await Saldo(s)).Should().Be(10m);
    }

    [SkippableFact]
    public async Task DuasLinhasDoAparelhoDoMesmoProduto_ARemovidaVolta_AOutraSegueBaixada()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await AparelhoManda(provider, s, "pronto", [.. Lasanhas(2), new OrderItemDto(NoAparelho(Lasanha), Lasanha, null, "un", 1, 35m)]);
        (await Saldo(s)).Should().Be(7m);

        await RemoverOItemComAsync(provider, s, 1m);
        (await Saldo(s)).Should().Be(8m);

        await ConsoleCancela(provider, s);
        (await Saldo(s)).Should().Be(10m, "o cancelamento devolve o que ficou, uma vez só");
    }

    private Task RemoverOItemComAsync(ServiceProvider provider, Semente s, decimal quantidade) =>
        Escopo(provider, s.EmpresaId, async sp =>
        {
            var pedido = await PedidoComTudo(s);
            await sp.GetRequiredService<RemoverItemPedidoUseCase>().ExecuteAsync(
                new RemoverItemPedidoCommand(s.EmpresaId, pedido.Id, pedido.Itens.First(i => i.Quantidade == quantidade).Id));
        });
}
