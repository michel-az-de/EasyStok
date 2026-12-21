using EasyStock.Application.Common;
using EasyStock.Application.Configuration;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.UseCases.Inteligencia.ItensParados;
using EasyStock.Application.UseCases.Inteligencia.ProximoVencimento;
using EasyStock.Domain.ValueObjects;
using Microsoft.Extensions.Logging.Abstractions;

namespace EasyStock.Application.Tests.UseCases.Inteligencia;

/// <summary>#3916: com um lote na lista, os dois use cases lançavam (dynamic lendo propriedade que ItemEstoque não tem).</summary>
public class PaineisDeEstoqueTests
{
    private readonly Guid _empresaId = Guid.NewGuid();
    private readonly IItemEstoqueRepository _itens = Substitute.For<IItemEstoqueRepository>();
    private readonly IConfiguracaoLojaRepository _configuracoes = Substitute.For<IConfiguracaoLojaRepository>();
    private readonly IEasyStockConfiguracoes _config = Substitute.For<IEasyStockConfiguracoes>();

    private ItemEstoque Lote() => new()
    {
        Id = Guid.NewGuid(), EmpresaId = _empresaId, ProdutoId = Guid.NewGuid(), Produto = new Produto { Nome = "Queijo" },
        QuantidadeInicial = Quantidade.From(1m), QuantidadeAtual = Quantidade.From(0.4m),
        CustoUnitario = Dinheiro.FromDecimal(10m), EntradaEm = DateTime.UtcNow.AddDays(-80.5),
    };

    [Theory]
    [InlineData(70.5, 70)]
    [InlineData(null, 80)]
    public async Task ItemParado_ContaDaUltimaMovimentacao_OuDaEntradaQuandoNuncaMovimentou(double? diasDaMovimentacao, int esperado)
    {
        var lote = Lote();
        lote.UltimaMovimentacaoEm = diasDaMovimentacao is { } d ? DateTime.UtcNow.AddDays(-d) : null;
        _itens.GetItensParadosAsync(_empresaId, 60, 1, 20, null).Returns((new[] { lote }, 1));

        var (itens, total) = await new ObterItensParadosUseCase(_itens, _configuracoes, _config, NullLogger<ObterItensParadosUseCase>.Instance)
            .ExecuteAsync(new ObterItensParadosCommand(_empresaId, DiasSemMovimento: 60));

        total.Should().Be(1);
        itens.Should().ContainSingle().Which.Should().Be(new ItensParadosResult(
            lote.Id, lote.ProdutoId, "Queijo", null, 0.4m, lote.UltimaMovimentacaoEm ?? lote.EntradaEm, esperado, 10m));
    }

    [Theory]
    [InlineData(3)]
    [InlineData(0)]
    [InlineData(-2)]
    public async Task ItemAVencer_ContaOsDiasPelaDataDeBrasilia(int dias)
    {
        var lote = Lote();
        var validade = HorarioBrasil.Hoje().AddDays(dias).ToDateTime(TimeOnly.MinValue);
        lote.ValidadeEm = Validade.From(validade);
        _itens.GetProximoVencimentoAsync(_empresaId, 30, 1, 20, null, false).Returns((new[] { lote }, 1));

        var (itens, total) = await new ObterProximoVencimentoUseCase(_itens, _configuracoes, _config, NullLogger<ObterProximoVencimentoUseCase>.Instance)
            .ExecuteAsync(new ObterProximoVencimentoCommand(_empresaId, Dias: 30));

        total.Should().Be(1);
        itens.Should().ContainSingle().Which.Should().Be(new ProximoVencimentoResult(
            lote.Id, lote.ProdutoId, "Queijo", null, 0.4m, validade, dias, 10m));
    }
}
