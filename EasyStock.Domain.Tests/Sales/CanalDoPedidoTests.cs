using FluentAssertions;
using EasyStock.Domain.Sales;

namespace EasyStock.Domain.Tests.Sales;

public class CanalDoPedidoTests
{
    [Theory]
    [InlineData(" WhatsApp ", "whatsapp")]
    [InlineData("balcao", "balcao")]
    [InlineData("whatsapp-loja", "whatsapp-loja")]
    public void Normalizar_poe_em_minusculas_e_tira_espacos(string entrada, string esperado) =>
        CanalDoPedido.Normalizar(entrada).Should().Be(esperado);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("balcão")]
    [InlineData("<script>")]
    [InlineData("um-codigo-longo-demais-para-a-coluna")]
    public void Normalizar_vazio_ou_fora_do_formato_vira_null(string? entrada) =>
        CanalDoPedido.Normalizar(entrada).Should().BeNull();

    [Theory]
    [InlineData("ifood")]
    [InlineData("iFood")]
    [InlineData(" IFOOD ")]
    public void Ifood_e_reservado_a_integracao_e_o_lancamento_manual_vira_ifood_manual(string entrada) =>
        CanalDoPedido.Normalizar(entrada).Should().Be(CanalDoPedido.IfoodManual)
            .And.NotBe(CanalDoPedido.Ifood);

    [Fact]
    public void Canal_normalizado_cabe_na_coluna() =>
        CanalDoPedido.IfoodManual.Length.Should().BeLessThanOrEqualTo(CanalDoPedido.TamanhoMaximo);
}
