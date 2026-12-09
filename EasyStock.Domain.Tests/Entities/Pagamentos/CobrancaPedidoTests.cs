using EasyStock.Domain.Entities.Pagamentos;
using EasyStock.Domain.Enums.Pagamentos;
using EasyStock.Domain.Exceptions;
using FluentAssertions;

namespace EasyStock.Domain.Tests.Entities.Pagamentos;

/// <summary>
/// Testes da <see cref="CobrancaPedido"/> (S11): a cobrança do pedido pelo Mercado Pago (link com
/// expiração) ou na entrega (sem link). O instante vem sempre por parâmetro.
/// </summary>
public class CobrancaPedidoTests
{
    private static readonly Guid Empresa = Guid.NewGuid();
    private static readonly Guid Pedido = Guid.NewGuid();
    private static readonly DateTime Agora = new(2026, 9, 29, 12, 0, 0, DateTimeKind.Utc);

    private static CobrancaPedido Online(int tentativa = 1) =>
        CobrancaPedido.CriarOnline(Empresa, Pedido, 25m, "pref-1", "https://mp/pref-1", Agora.AddMinutes(30), tentativa, Agora);

    [Fact]
    public void CriarOnline_NascePendenteComLinkEExpiracao()
    {
        var c = Online();

        c.Provedor.Should().Be(CobrancaPedido.ProvedorMercadoPago);
        c.Status.Should().Be(StatusCobrancaPedido.Pendente);
        c.LinkPagamento.Should().Be("https://mp/pref-1");
        c.ExpiraEm.Should().Be(Agora.AddMinutes(30));
        c.Tentativa.Should().Be(1);
        c.EhOnline.Should().BeTrue();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public void CriarOnline_TentativaForaDe1a2_Recusa(int tentativa)
    {
        var act = () => Online(tentativa);
        act.Should().Throw<RegraDeDominioVioladaException>();
    }

    [Fact]
    public void CriarNaEntrega_NaoTemLinkNemExpira()
    {
        var c = CobrancaPedido.CriarNaEntrega(Empresa, Pedido, 25m, Agora);

        c.Provedor.Should().Be(CobrancaPedido.ProvedorNaEntrega);
        c.LinkPagamento.Should().BeNull();
        c.ExpiraEm.Should().BeNull();
        c.Venceu(Agora.AddDays(1)).Should().BeFalse();
    }

    [Fact]
    public void Venceu_SoDepoisDaExpiracao()
    {
        var c = Online();

        c.Venceu(Agora.AddMinutes(29)).Should().BeFalse();
        c.Venceu(Agora.AddMinutes(30)).Should().BeTrue();
    }

    /// <summary>#1610: o lembrete sai nos últimos minutos do link pendente, nunca antes nem depois do vencimento.</summary>
    [Fact]
    public void VenceEmBreve_SoNaAntecedenciaDoLinkPendente()
    {
        var c = Online(); // vence em Agora + 30 min
        var dez = TimeSpan.FromMinutes(10);

        c.VenceEmBreve(Agora.AddMinutes(19), dez).Should().BeFalse("faltam 11 minutos");
        c.VenceEmBreve(Agora.AddMinutes(20), dez).Should().BeTrue("faltam 10 minutos");
        c.VenceEmBreve(Agora.AddMinutes(29), dez).Should().BeTrue();
        c.VenceEmBreve(Agora.AddMinutes(30), dez).Should().BeFalse("já venceu: é o job de vencidas que cuida");

        var paga = Online();
        paga.MarcarPaga("pay-1", 25m, "pix", Agora.AddMinutes(1));
        paga.VenceEmBreve(Agora.AddMinutes(25), dez).Should().BeFalse("paga");

        var substituida = Online();
        substituida.Cancelar("troca_forma", Agora.AddMinutes(1));
        substituida.VenceEmBreve(Agora.AddMinutes(25), dez).Should().BeFalse("cancelada ou substituída");

        var semCredencial = Online();
        semCredencial.AguardarCredencial(Agora.AddMinutes(1));
        semCredencial.VenceEmBreve(Agora.AddMinutes(25), dez).Should().BeFalse("fora da varredura até a credencial voltar");

        CobrancaPedido.CriarNaEntrega(Empresa, Pedido, 25m, Agora).VenceEmBreve(Agora, dez).Should().BeFalse("na entrega não tem link");
    }

    [Fact]
    public void ProrrogarParaPix_PendenteOnline_AmpliaAExpiracao()
    {
        var c = Online();

        c.ProrrogarParaPix(Agora.AddMinutes(31), Agora.AddMinutes(1));

        c.ExpiraEm.Should().Be(Agora.AddMinutes(31));
        c.AtualizadaEm.Should().Be(Agora.AddMinutes(1));
    }

    [Fact]
    public void ProrrogarParaPix_PrazoNaoMaiorQueOAtual_Recusa()
    {
        var c = Online();

        var act = () => c.ProrrogarParaPix(Agora.AddMinutes(30), Agora);

        act.Should().Throw<RegraDeDominioVioladaException>();
    }

    [Fact]
    public void ProrrogarParaPix_NaoPendenteOuNaEntrega_Recusa()
    {
        var paga = Online();
        paga.MarcarPaga("pay-1", 25m, "pix", Agora.AddMinutes(2));
        var naEntrega = CobrancaPedido.CriarNaEntrega(Empresa, Pedido, 25m, Agora);

        ((Action)(() => paga.ProrrogarParaPix(Agora.AddMinutes(60), Agora))).Should().Throw<RegraDeDominioVioladaException>();
        ((Action)(() => naEntrega.ProrrogarParaPix(Agora.AddMinutes(60), Agora))).Should().Throw<RegraDeDominioVioladaException>();
    }

    [Fact]
    public void MarcarPaga_RegistraPagamentoEMetodo()
    {
        var c = Online();

        c.MarcarPaga("pay-9", 25m, "pix", Agora.AddMinutes(5));

        c.Status.Should().Be(StatusCobrancaPedido.Paga);
        c.PagamentoExternoId.Should().Be("pay-9");
        c.ValorPago.Should().Be(25m);
        c.MetodoPagamento.Should().Be("pix");
        c.PagaEm.Should().Be(Agora.AddMinutes(5));
    }

    [Fact]
    public void MarcarPaga_CanceladaAindaAceita_DinheiroRecebidoVence()
    {
        var c = Online();
        c.Cancelar("troca_forma", Agora);

        c.MarcarPaga("pay-9", 25m, "credito", Agora.AddMinutes(1));

        c.Status.Should().Be(StatusCobrancaPedido.Paga);
    }

    [Fact]
    public void MarcarPaga_JaPagaPorOutroPagamento_Recusa()
    {
        var c = Online();
        c.MarcarPaga("pay-1", 25m, "pix", Agora);

        var act = () => c.MarcarPaga("pay-2", 25m, "pix", Agora);

        act.Should().Throw<RegraDeDominioVioladaException>();
    }

    [Fact]
    public void Expirar_SoDePendente()
    {
        var c = Online();
        c.Expirar(Agora.AddMinutes(31));
        c.Status.Should().Be(StatusCobrancaPedido.Expirada);

        var paga = Online();
        paga.MarcarPaga("pay-1", 25m, "pix", Agora);
        var act = () => paga.Expirar(Agora.AddMinutes(31));
        act.Should().Throw<RegraDeDominioVioladaException>();
    }

    [Theory]
    [InlineData("pix", "bank_transfer", "pix")]
    [InlineData("visa", "credit_card", "credito")]
    [InlineData("debvisa", "debit_card", "debito")]
    [InlineData("bolbradesco", "ticket", "outro")]
    [InlineData(null, null, "outro")]
    public void MapearMetodo_TraduzOCodigoDoMercadoPago(string? metodo, string? tipo, string esperado) =>
        CobrancaPedido.MapearMetodo(metodo, tipo).Should().Be(esperado);

    [Fact]
    public void MarcarEstornada_SoCobrancaPaga_EIdempotente()
    {
        var c = Online();
        c.MarcarPaga("pay-1", 25m, "credito", Agora);

        c.MarcarEstornada("estorno_mp: pagamento pay-1 (refunded)", Agora.AddHours(1));
        c.MarcarEstornada("estorno_mp: repetido", Agora.AddHours(2));

        c.Status.Should().Be(StatusCobrancaPedido.Estornada);
        c.Motivo.Should().Be("estorno_mp: pagamento pay-1 (refunded)", "o segundo aviso de estorno é no-op");
        c.AtualizadaEm.Should().Be(Agora.AddHours(1));
        var pagarDeNovo = () => c.MarcarPaga("pay-1", 25m, "credito", Agora.AddHours(3));
        pagarDeNovo.Should().Throw<RegraDeDominioVioladaException>();
    }

    [Fact]
    public void MarcarEstornada_CobrancaNaoPaga_Recusa()
    {
        var act = () => Online().MarcarEstornada("estorno", Agora);
        act.Should().Throw<RegraDeDominioVioladaException>();
    }
}
