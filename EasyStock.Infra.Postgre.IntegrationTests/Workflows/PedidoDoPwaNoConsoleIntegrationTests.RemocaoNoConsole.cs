using EasyStock.Api.Mobile.DTOs;
using EasyStock.Application.UseCases.RemoverItemPedido;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Enums;
using EasyStock.Infra.Postgre.Data;
using Microsoft.EntityFrameworkCore;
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

    /// <summary>O item que a esteira não baixou (sem lote operável) não leva a baixa do aparelho ao sair.</summary>
    [SkippableFact]
    public async Task ConsoleRemoveItemQueAEsteiraNaoBaixou_ABaixaDoAparelhoFica()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await AparelhoManda(provider, s, "pronto", Lasanhas(2));
        await BloquearLotes(provider, s, StatusItemEstoque.Bloqueado);
        await ConsoleAcrescentaUmaLasanha(provider, s);
        await BloquearLotes(provider, s, StatusItemEstoque.Ok);
        (await Saldo(s)).Should().Be(8m);

        await RemoverOItemComAsync(provider, s, 1m);

        (await Saldo(s)).Should().Be(8m, "a lasanha do aparelho segue vendida");
    }

    private static Task BloquearLotes(ServiceProvider provider, Semente s, StatusItemEstoque status) =>
        Escopo(provider, s.EmpresaId, async sp =>
        {
            var db = sp.GetRequiredService<EasyStockDbContext>();
            foreach (var lote in await db.Set<ItemEstoque>().Where(i => i.ProdutoId == s.Produtos[Lasanha]).ToListAsync())
                db.Entry(lote).Property(l => l.Status).CurrentValue = status;
            await db.SaveChangesAsync();
        });

    private Task RemoverOItemComAsync(ServiceProvider provider, Semente s, decimal quantidade) =>
        Escopo(provider, s.EmpresaId, async sp =>
        {
            var pedido = await PedidoComTudo(s);
            await sp.GetRequiredService<RemoverItemPedidoUseCase>().ExecuteAsync(
                new RemoverItemPedidoCommand(s.EmpresaId, pedido.Id, pedido.Itens.First(i => i.Quantidade == quantidade).Id));
        });
}
