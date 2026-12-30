using EasyStock.Api.Mobile.Services;
using EasyStock.Domain.Sales;
using FluentAssertions;

namespace EasyStock.Api.UnitTests.Mobile;

public class StatusDescontaEstoqueSegueODominioTests
{
    [Fact]
    public void A_resposta_do_aparelho_e_a_do_dominio_para_todo_status()
    {
        foreach (var status in Enum.GetValues<StatusPedido>())
            SyncMutationDispatcher.StatusDescontaEstoque(StatusPedidoMapper.Format(status))
                .Should().Be(PedidoStateMachine.DescontaEstoque(status), "status {0}", status);
    }

    [Theory]
    [InlineData("Pronto ")]
    [InlineData("ENTREGUE")]
    public void Maiuscula_e_espaco_nao_mudam_a_resposta(string status)
        => SyncMutationDispatcher.StatusDescontaEstoque(status).Should().BeTrue();

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("enviado")]
    public void Texto_desconhecido_ou_nulo_nao_desconta(string? status)
        => SyncMutationDispatcher.StatusDescontaEstoque(status!).Should().BeFalse();
}
