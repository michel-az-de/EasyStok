using EasyStock.Application.Ports.Output.Events;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Tests.Helpers;
using EasyStock.Application.UseCases.RegistrarSaidaEstoque;
using EasyStock.Domain.ValueObjects;
using Microsoft.Extensions.Logging;

namespace EasyStock.Application.Tests.UseCases;

/// <summary>
/// #3809: a movimentação guarda o valor rateado do lote. Arredondar preço x quantidade de novo
/// deixava a soma das movimentações diferente do total da venda.
/// </summary>
public class RegistrarSaidaEstoqueRateioNaMovimentacaoTests
{
    [Fact]
    public async Task Soma_das_movimentacoes_bate_com_o_total_da_venda_repartida_em_dois_lotes()
    {
        var produtoRepository = Substitute.For<IProdutoRepository>();
        var itemRepository = Substitute.For<IItemEstoqueRepository>();
        var itemVendaRepository = Substitute.For<IItemVendaRepository>();
        var movimentacaoRepository = Substitute.For<IMovimentacaoEstoqueRepository>();
        var unitOfWork = Substitute.For<IUnitOfWork>();
        unitOfWork.SetupExecuteInTransactionSemRetry<RegistrarSaidaEstoqueResult>();

        var produto = new Produto
        {
            Id = Guid.NewGuid(),
            EmpresaId = Guid.NewGuid(),
            Nome = "Massa fresca",
            Status = StatusProduto.Ativo
        };

        ItemEstoque Lote(decimal quantidade, int dia) => new()
        {
            Id = Guid.NewGuid(),
            EmpresaId = produto.EmpresaId,
            ProdutoId = produto.Id,
            QuantidadeAtual = Quantidade.From(quantidade),
            QuantidadeInicial = Quantidade.From(quantidade),
            CustoUnitario = Dinheiro.FromDecimal(5m),
            Status = StatusItemEstoque.Ok,
            EntradaEm = new DateTime(2026, 4, dia, 0, 0, 0, DateTimeKind.Utc)
        };

        produtoRepository.GetByIdAsync(produto.Id).Returns(produto);
        itemRepository.GetLotesDisponiveisParaSaidaAsync(produto.EmpresaId, produto.Id, null, Arg.Any<bool>())
            .Returns([Lote(0.5m, 1), Lote(10m, 2)]);

        List<ItemVenda> itens = [];
        List<MovimentacaoEstoque> movimentacoes = [];
        await itemVendaRepository.InsertRangeAsync(Arg.Do<IEnumerable<ItemVenda>>(x => itens.AddRange(x)));
        await movimentacaoRepository.InsertRangeAsync(Arg.Do<IEnumerable<MovimentacaoEstoque>>(x => movimentacoes.AddRange(x)));

        var useCase = new RegistrarSaidaEstoqueUseCase(
            produtoRepository,
            itemRepository,
            Substitute.For<IVendaRepository>(),
            itemVendaRepository,
            movimentacaoRepository,
            unitOfWork,
            Substitute.For<ILogger<RegistrarSaidaEstoqueUseCase>>(),
            publicadorEventos: Substitute.For<IPublicadorEventos>());

        var quando = new DateTime(2026, 4, 3, 12, 0, 0, DateTimeKind.Utc);
        var result = await useCase.ExecuteAsync(new RegistrarSaidaEstoqueCommand(
            produto.EmpresaId,
            [new RegistrarSaidaEstoqueItemCommand(produto.Id, null, 1m, 10.01m, "Venda fracionada")],
            quando,
            quando,
            null,
            null,
            NaturezaMovimentacaoEstoque.Venda,
            CanalVenda.LojaPropria,
            null));

        movimentacoes.Should().HaveCount(2);
        result.ValorTotal.Should().Be(10.01m);
        itens.Sum(i => i.PrecoTotal.Valor).Should().Be(10.01m);
        movimentacoes.Sum(m => m.ValorTotal!.Valor).Should().Be(10.01m);
        movimentacoes.Select(m => m.ValorTotal).Should().Equal(itens.Select(i => i.PrecoTotal));
    }
}
