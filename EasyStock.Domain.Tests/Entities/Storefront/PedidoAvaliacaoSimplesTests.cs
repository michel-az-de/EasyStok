using EasyStock.Domain.Entities.Storefront;
using FluentAssertions;

namespace EasyStock.Domain.Tests.Entities.Storefront;

/// <summary>Avaliação de um toque (S26): positiva ou negativa, sem estrelas.</summary>
public class PedidoAvaliacaoSimplesTests
{
    private static readonly DateTime Solicitado = new(2026, 9, 30, 13, 30, 0, DateTimeKind.Utc);

    [Fact]
    public void CriarComEstrelasNaoTemResultado()
    {
        var avaliacao = PedidoAvaliacao.Criar(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 4, null, true, null, Solicitado);

        avaliacao.Resultado.Should().BeNull();
        avaliacao.Estrelas.Should().Be(4);
    }
}
