using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Services.Atendimento;
using EasyStock.Application.UseCases.Cliente.Dossie;
using EasyStock.Domain.Entities.Atendimento;

namespace EasyStock.Application.Tests.Services.Atendimento;

/// <summary>#3538: o Assistente decide lead ou cliente pela RegraDeCliente (pedido gerado), não pelo contador de compras.</summary>
public class GeracaoAgenteSituacaoClienteTests
{
    private static readonly DateTime Agora = new(2026, 11, 30, 15, 0, 0, DateTimeKind.Utc);
    private readonly Guid _empresaId = Guid.NewGuid();

    [Theory]
    [InlineData(true, 0, "- Situação: cliente (pedido gerado, ainda sem compra registrada).")]
    [InlineData(true, 2, "- Situação: cliente com 2 pedido(s).")]
    [InlineData(false, 0, "- Situação: lead (ainda não comprou).")]
    public async Task SituacaoNoDossie_SegueQuemTemPedidoGerado(bool temPedido, int contador, string esperado)
    {
        var cliente = Cliente.Criar(_empresaId, "Maria Souza");
        cliente.OrderCount = contador;
        var clientes = Substitute.For<IClienteRepository>();
        IReadOnlySet<Guid> quemEhCliente = temPedido ? new HashSet<Guid> { cliente.Id } : new HashSet<Guid>();
        clientes.ListarQuemEhClienteAsync(_empresaId,
                Arg.Is<IReadOnlyCollection<Guid>>(ids => ids.Contains(cliente.Id)), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(quemEhCliente));
        var dossie = new ObterDossieClienteUseCase(clientes, Substitute.For<IClienteCrmRepository>(),
            Substitute.For<IHistoricoPedidosClienteQueries>(), Substitute.For<IDomicilioQueries>(),
            Substitute.For<IConversaRepository>());
        var caderno = Substitute.For<ICadernoRepository>();
        caderno.ListarAsync(_empresaId, false, Arg.Any<CancellationToken>()).Returns(new List<TrechoCaderno>());
        var conversa = Conversa.Abrir(_empresaId, "5511988887777", Agora, contatoNome: "Maria", clienteId: cliente.Id);

        var system = await GeracaoAgenteAtendimento.MontarSystemAsync(
            _empresaId, ConfiguracaoAtendimento.CriarPadrao(_empresaId), conversa, cliente, [], Agora,
            caderno, dossie, CancellationToken.None);

        system.Split((char)10).Single(l => l.StartsWith("- Situação:")).TrimEnd().Should().Be(esperado);
    }
}
