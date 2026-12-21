using EasyStock.Infra.Async.Atendimento;
using FluentAssertions;

namespace EasyStock.Infra.Async.UnitTests.Atendimento;

public class ChaveDeTravaDaConversaTests
{
    [Fact]
    public void ChaveEEstavelParaOMesmoId()
    {
        var id = Guid.Parse("0f1e2d3c-4b5a-6978-8796-a5b4c3d2e1f0");

        ChaveDeTravaDaConversa.De(id).Should().Be(ChaveDeTravaDaConversa.De(id));
    }

    [Fact]
    public void ChaveEDiferenteParaConversasDiferentes()
    {
        var chaves = Enumerable.Range(0, 200).Select(_ => ChaveDeTravaDaConversa.De(Guid.NewGuid())).ToHashSet();

        chaves.Should().HaveCount(200);
    }

    [Fact]
    public void ChaveTemValorFixoConhecido() =>
        ChaveDeTravaDaConversa.De(Guid.Empty).Should().Be(0x3900_A551_57E4_0001);
}
