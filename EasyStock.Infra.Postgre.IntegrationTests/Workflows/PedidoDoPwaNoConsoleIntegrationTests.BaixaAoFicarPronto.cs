using EasyStock.Api.Mobile.DTOs;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace EasyStock.Infra.Postgre.IntegrationTests.Workflows;

/// <summary>
/// #3941: a baixa do aparelho (ao ficar pronto ou no reenvio) segue a mesma regra: não refaz o estorno à mão, não baixa
/// mais do que o pedido do ERP ainda tem do produto e acha o pedido do ERP mesmo com o vínculo perdido.
/// </summary>
public partial class PedidoDoPwaNoConsoleIntegrationTests
{
    [SkippableFact]
    public async Task ConsoleRemoveOItem_AparelhoFicaPronto_NaoBaixa()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await AparelhoManda(provider, s, "aguardando", Lasanhas(2));
        await ConsoleAvanca(provider, s, "preparando");
        await ConsoleAvanca(provider, s, "pronto");
        await RemoverOItemComAsync(provider, s, 2m);
        (await Saldo(s)).Should().Be(10m);

        await AparelhoManda(provider, s, "pronto", Lasanhas(2));

        (await Saldo(s)).Should().Be(10m, "o console tirou a lasanha do pedido");
    }

    [SkippableFact]
    public async Task EstornoAMaoNoErp_AparelhoFicaPronto_NaoBaixa()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await AparelhoManda(provider, s, "aguardando", Lasanhas(2));
        await ConsoleAvanca(provider, s, "preparando");
        await ConsoleAvanca(provider, s, "pronto");
        await EstornarAMaoAsync(provider, s, "lasanha caiu no chão");
        (await Saldo(s)).Should().Be(10m);

        await AparelhoManda(provider, s, "pronto", Lasanhas(2));

        (await Saldo(s)).Should().Be(10m);
    }

    [SkippableFact]
    public async Task VinculoPerdido_AparelhoFicaPronto_NaoBaixaEmDobro()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await AparelhoManda(provider, s, "aguardando", Lasanhas(2));
        await ConsoleAvanca(provider, s, "preparando");
        await ConsoleAvanca(provider, s, "pronto");
        await using (var db = fixture.CreateDbContext())
        {
            db.SetMobileTenantContext(s.EmpresaId);
            await db.Set<EasyStock.Domain.Entities.Mobile.Order>().ExecuteUpdateAsync(u => u.SetProperty(o => o.ErpPedidoId, (Guid?)null));
        }

        await AparelhoManda(provider, s, "pronto", Lasanhas(2), comVinculo: false);

        (await Saldo(s)).Should().Be(8m);
    }

    /// <summary>O cancelamento da esteira (estorno sem motivo, item que segue no pedido) não é remoção: não limita a baixa.</summary>
    [SkippableFact]
    public async Task ConsoleBaixaECancela_AparelhoEntregaComMais_SaiTudo()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        await AparelhoManda(provider, s, "aguardando", Lasanhas(2));
        await ConsoleAvanca(provider, s, "preparando");
        await ConsoleAvanca(provider, s, "pronto");
        await ConsoleCancela(provider, s);
        (await Saldo(s)).Should().Be(10m);

        await AparelhoManda(provider, s, "entregue", Lasanhas(3), metodo: "dinheiro");

        (await Saldo(s)).Should().Be(7m);
    }

    /// <summary>Item sem produto ligado no pedido (bebida que não está no ERP) não solta o limite do que o console tirou.</summary>
    [SkippableFact]
    public async Task ConsoleRemoveOItem_ComItemSemVinculoNoPedido_OReenvioNaoBaixa()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        List<OrderItemDto> linhas = [.. Lasanhas(2), new OrderItemDto("p-refri", "Refri", null, "un", 1, 5m)];
        await AparelhoManda(provider, s, "pronto", linhas);
        await RemoverOItemComAsync(provider, s, 2m);
        (await Saldo(s)).Should().Be(10m);

        await AparelhoManda(provider, s, "pronto", linhas);

        (await Saldo(s)).Should().Be(10m);
    }

    [SkippableFact]
    public async Task ConsoleRemoveUmaDeDuasLinhasECancela_AparelhoEntrega_ASobraSai()
    {
        var (s, provider) = await ComecarAsync();
        await using var _ = provider;
        List<OrderItemDto> linhas = [.. Lasanhas(2), new OrderItemDto(NoAparelho(Lasanha), Lasanha, null, "un", 1, 35m)];
        await AparelhoManda(provider, s, "pronto", linhas);
        await RemoverOItemComAsync(provider, s, 1m);
        await ConsoleCancela(provider, s);
        (await Saldo(s)).Should().Be(10m);

        await AparelhoManda(provider, s, "entregue", linhas, metodo: "dinheiro");

        (await Saldo(s)).Should().Be(8m, "as duas lasanhas que o console não tirou foram entregues");
    }
}
