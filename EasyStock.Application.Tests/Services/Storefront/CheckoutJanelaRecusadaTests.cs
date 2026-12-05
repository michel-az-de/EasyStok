using EasyStock.Application.Services.Storefront;
using EasyStock.Domain.Entities.Storefront;
using EasyStock.Domain.Exceptions.Storefront;

namespace EasyStock.Application.Tests.Services.Storefront;

/// <summary>
/// #3476: toda recusa da validação de janela tem tipo próprio (o console precisa separar do conflito que pode ter
/// criado o pedido), sai antes de qualquer gravação e mantém a mensagem.
/// </summary>
public class CheckoutJanelaRecusadaTests
{
    private const string NaoDisponivel = "A janela de entrega escolhida não está mais disponível. Escolha outro horário.";

    public static TheoryData<string, string> Recusas() => new()
    {
        { "inexistente", NaoDisponivel },
        { "inativa", NaoDisponivel },
        { "outro-dia", "A janela Manhã 9-12h não atende o dia 03/06/2026. Escolha outro horário." },
        { "bloqueada", "Não há entrega no dia 02/06/2026. Escolha outra data." },
        { "ja-passou", "A janela Manhã 9-12h de 02/06/2026 já passou. Escolha outro horário." },
        { "abaixo-do-prazo", CheckoutCoreService.JanelaAbaixoDoPrazo },
    };

    [Theory]
    [MemberData(nameof(Recusas))]
    public async Task CriacaoRecusaComOTipoDaJanela_SemGravar(string caso, string mensagem)
    {
        var c = new CheckoutCoreServiceTests.Cenario();
        var input = await PrepararAsync(c, caso);

        var agir = () => c.Servico().CriarPedidoComReservaAsync(input);

        (await agir.Should().ThrowExactlyAsync<JanelaIndisponivelException>()).WithMessage(mensagem);
        c.PedidosAdicionados.Should().BeEmpty();
        await c.VagaRepo.DidNotReceive().OcuparAsync(
            Arg.Any<Guid>(), Arg.Any<DateOnly>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [MemberData(nameof(Recusas))]
    public async Task SimulacaoRecusaIgual(string caso, string mensagem)
    {
        var c = new CheckoutCoreServiceTests.Cenario();
        var input = await PrepararAsync(c, caso);

        var agir = () => c.Servico().SimularAsync(input);

        (await agir.Should().ThrowExactlyAsync<JanelaIndisponivelException>()).WithMessage(mensagem);
    }

    private static async Task<CheckoutCoreInput> PrepararAsync(CheckoutCoreServiceTests.Cenario c, string caso)
    {
        var input = new CheckoutCoreInput(
            ClienteId: Guid.NewGuid(),
            Itens: [new(c.CardapioItemId, 1, null)],
            JanelaId: c.JanelaId, DataEntrega: c.DataEntrega, Cep: "01310100", Origem: "atendimento", Slug: "casa-da-baba");

        switch (caso)
        {
            case "inexistente":
                return input with { JanelaId = Guid.NewGuid() };
            case "inativa":
                (await c.JanelaRepo.GetByIdAsync(c.JanelaId))!.Desativar();
                return input;
            case "outro-dia":
                return input with { DataEntrega = c.DataEntrega.AddDays(1) };
            case "bloqueada":
                c.BloqueioRepo.GetByStorefrontPeriodoAsync(c.Storefront.Id, Arg.Any<DateOnly>(), Arg.Any<DateOnly>(), Arg.Any<CancellationToken>())
                    .Returns(new List<BloqueioEntrega> { BloqueioEntrega.Criar(c.Storefront.Id, c.DataEntrega, "Feriado", null) });
                return input;
            case "ja-passou":
                AdiantarParaODiaDaEntrega(c, horaUtc: 18); // 15:00 em Brasília, janela 9-12h
                return input;
            case "abaixo-do-prazo":
                AdiantarParaODiaDaEntrega(c, horaUtc: 11); // 08:00 em Brasília, prazo de 100 min
                return input with { Prazo = new PrazoPreparoCheckout(TempoPreparoPadraoMinutos: 60, RespiroMinutos: 40) };
            default:
                throw new ArgumentOutOfRangeException(nameof(caso), caso, null);
        }
    }

    private static void AdiantarParaODiaDaEntrega(CheckoutCoreServiceTests.Cenario c, int horaUtc) =>
        c.Relogio.Advance(new DateTimeOffset(2026, 6, 2, horaUtc, 0, 0, TimeSpan.Zero) - c.Relogio.GetUtcNow());
}
