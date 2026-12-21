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
        _itens.GetProximoVencimentoAsync(_empresaId, 30, 1, 20, null, false).Returns(dias < 0 ? (Array.Empty<ItemEstoque>(), 0) : (new[] { lote }, 1));
        _itens.GetProximoVencimentoAsync(_empresaId, 30, 1, 20, null, true).Returns((new[] { lote }, 1));

        var (itens, total) = await new ObterProximoVencimentoUseCase(_itens, _configuracoes, _config, NullLogger<ObterProximoVencimentoUseCase>.Instance)
            .ExecuteAsync(new ObterProximoVencimentoCommand(_empresaId, Dias: 30));

        total.Should().Be(1);
        itens.Should().ContainSingle().Which.Should().Be(new ProximoVencimentoResult(
            lote.Id, lote.ProdutoId, "Queijo", null, 0.4m, validade, dias, 10m));
    }

    private static readonly DateOnly Hoje = HorarioBrasil.Hoje();

    private ItemEstoque LoteComValidade(int dias)
    {
        var lote = Lote();
        lote.ValidadeEm = Validade.From(Hoje.AddDays(dias).ToDateTime(TimeOnly.MinValue));
        return lote;
    }

    /// <summary>Repositório como o real: com incluirVencidos=true devolve vencidos e a vencer por data, com o total dos dois.</summary>
    private void Semear(int vencidos, int aVencer)
    {
        var venc = Enumerable.Range(1, vencidos).Select(n => LoteComValidade(-n)).ToList();
        var avenc = Enumerable.Range(1, aVencer).Select(n => LoteComValidade(n)).ToList();
        _itens.GetProximoVencimentoAsync(_empresaId, 30, 1, Arg.Any<int>(), null, false)
            .Returns(c => ((IEnumerable<ItemEstoque>)avenc.Take(c.ArgAt<int>(3)).ToList(), avenc.Count));
        _itens.GetProximoVencimentoAsync(_empresaId, 30, 1, Arg.Any<int>(), null, true)
            .Returns(c => ((IEnumerable<ItemEstoque>)venc.Concat(avenc).Take(c.ArgAt<int>(3)).ToList(), venc.Count + avenc.Count));
    }

    [Theory]
    [InlineData(10, 1, 9, 1)]
    [InlineData(10, 20, 5, 5)]
    [InlineData(30, 0, 10, 0)]
    [InlineData(0, 30, 0, 10)]
    public async Task ProximoVencimento_DividePorCota_ComVencidosPrimeiro(int vencidos, int aVencer, int esperadoVencidos, int esperadoAVencer)
    {
        Semear(vencidos, aVencer);

        var (itens, total) = await new ObterProximoVencimentoUseCase(_itens, _configuracoes, _config, NullLogger<ObterProximoVencimentoUseCase>.Instance)
            .ExecuteAsync(new ObterProximoVencimentoCommand(_empresaId, Dias: 30, PageSize: 10));

        var lista = itens.ToList();
        total.Should().Be(vencidos + aVencer);
        lista.Count(i => i.DiasAteVencimento < 0).Should().Be(esperadoVencidos);
        lista.Count(i => i.DiasAteVencimento >= 0).Should().Be(esperadoAVencer);
        lista.Select(i => i.DiasAteVencimento < 0).Should().BeInDescendingOrder("vencidos vêm antes dos a vencer");
    }

    [Fact]
    public async Task ProximoVencimento_PaginasSeguintes_TrazemORestoSemRepetir()
    {
        Semear(10, 20);
        var useCase = new ObterProximoVencimentoUseCase(_itens, _configuracoes, _config, NullLogger<ObterProximoVencimentoUseCase>.Instance);
        var paginas = new List<ProximoVencimentoResult>();
        for (var page = 1; page <= 4; page++)
        {
            var (itens, total) = await useCase.ExecuteAsync(new ObterProximoVencimentoCommand(_empresaId, Dias: 30, Page: page, PageSize: 10));
            total.Should().Be(30);
            paginas.AddRange(itens);
        }

        paginas.Should().HaveCount(30);
        paginas.Select(i => i.DiasAteVencimento).Should().OnlyHaveUniqueItems("cada lote aparece em uma página só");
    }
}
