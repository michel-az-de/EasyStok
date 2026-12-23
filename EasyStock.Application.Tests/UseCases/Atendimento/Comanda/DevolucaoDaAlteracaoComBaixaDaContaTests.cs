using System.Text.Json;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Application.Tests.Services.Pedidos;
using EasyStock.Application.UseCases.Atendimento.Comanda;
using EasyStock.Domain.Entities.Atendimento;
using Microsoft.Extensions.Logging.Abstractions;

namespace EasyStock.Application.Tests.UseCases.Atendimento.Comanda;

/// <summary>
/// #3802: a devolução ao reduzir a comanda tem teto no que o pedido recebeu (<c>AlocadoPeloPedido</c>), sem a baixa da conta a receber.
/// Pedido de 100 (30 de prato e 70 lançados à mão), 60 pagos no pedido e 40 baixados na conta; o prato sai e o total vai a 70.
/// Pelo pedido não há devolução (60 menor que 70); com a baixa da conta no teto haveria 30 e um operador seria barrado.
/// </summary>
public class DevolucaoDaAlteracaoComBaixaDaContaTests
{
    [Fact]
    public async Task Baixa_de_40_na_conta_nao_gera_devolucao_ao_reduzir_o_total()
    {
        var empresaId = Guid.NewGuid();
        var clienteId = Guid.NewGuid();
        var agora = DateTime.UtcNow;
        var pedido = new Pedido { Id = Guid.NewGuid(), EmpresaId = empresaId, ClienteId = clienteId, Status = "aguardando" };
        pedido.Itens.Add(new PedidoItem { Id = Guid.NewGuid(), Nome = "Prato", CardapioItemId = Guid.NewGuid(), Quantidade = 1, PrecoUnitario = 30m, Subtotal = 30m });
        pedido.Itens.Add(new PedidoItem { Id = Guid.NewGuid(), Nome = "Lançado à mão", Quantidade = 1, PrecoUnitario = 70m, Subtotal = 70m });
        pedido.Pagamentos.Add(new PedidoPagamento { Id = Guid.NewGuid(), PedidoId = pedido.Id, Metodo = "pix", Valor = 60m });
        pedido.RecalcularTotal();
        pedido.Total.Valor.Should().Be(100m);

        var conversa = Conversa.Abrir(empresaId, "5511999990000", agora, clienteId: clienteId);
        var link = LinkCardapioConversa.Gerar(empresaId, conversa.Id, new string('a', LinkCardapioConversa.TokenHashTamanho), agora);
        var rascunho = new RascunhoComandaCliente([], PedidoId: pedido.Id, PedidoAtualizadoEm: pedido.AlteradoEm);
        link.SalvarRascunho(0, JsonSerializer.Serialize(rascunho, ComandaClienteUseCase.Json), agora);
        link.Consumir(agora);
        link.RegistrarResultado(pedido.Id, JsonSerializer.Serialize(
            new EnvioComandaCliente(pedido.Id, ConfirmarAlteracaoComandaUseCase.SituacaoAguardandoConfirmacao, 100m, 0m), ComandaClienteUseCase.Json));

        var links = Substitute.For<ILinkCardapioConversaRepository>();
        links.ObterComLockAsync(empresaId, link.Id, Arg.Any<CancellationToken>()).Returns(link);
        var conversas = Substitute.For<IConversaRepository>();
        conversas.ObterPorIdAsync(empresaId, conversa.Id, Arg.Any<CancellationToken>()).Returns(conversa);
        var pedidos = Substitute.For<IPedidoRepository>();
        pedidos.GetByIdWithDetailsAsync(empresaId, pedido.Id).Returns(pedido);
        var uow = Substitute.For<IUnitOfWork>();
        uow.ExecuteInTransactionSemRetryAsync(Arg.Any<Func<CancellationToken, Task<EnvioComandaCliente>>>(), Arg.Any<CancellationToken>())
            .Returns(ci => ci.Arg<Func<CancellationToken, Task<EnvioComandaCliente>>>()(CancellationToken.None));
        var vagas = Substitute.For<IVagaOcupadaRepository>();
        var saldos = SaldoComBaixaDaConta.Montar(baixaDaConta: 40m);
        var comanda = new ComandaClienteUseCase(links, conversas, null!, pedidos, Substitute.For<IStorefrontRepository>(), null!, null!, null!, null!, saldos,
            null!, null!, uow, null!, null!, TimeProvider.System, null!, null!, null!, null!, null!, null!, null!, null!,
            NullLogger<ComandaClienteUseCase>.Instance, null!);
        var useCase = new ConfirmarAlteracaoComandaUseCase(links, conversas, pedidos, Substitute.For<IStorefrontRepository>(), null!, comanda, saldos,
            null!, null!, null!, null!, null!, uow, TimeProvider.System, null!, NullLogger<ConfirmarAlteracaoComandaUseCase>.Instance, vagas, null!);

        var agir = () => useCase.ExecuteAsync(new(empresaId, conversa.Id, link.Id, true, Guid.NewGuid(), "Operador", NivelAcesso.Operador), CancellationToken.None);

        // Passou da devolução (sem ela o operador seria barrado) e parou adiante, no cardápio da vitrine, que o teste não monta.
        (await agir.Should().ThrowAsync<UseCaseValidationException>()).WithMessage("Cardápio indisponível.");
    }
}
