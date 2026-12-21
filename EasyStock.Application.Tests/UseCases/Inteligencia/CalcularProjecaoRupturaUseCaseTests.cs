using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.UseCases.Inteligencia.ProjecaoRuptura;
using EasyStock.Domain.Reposicao;
using Microsoft.Extensions.Logging.Abstractions;

namespace EasyStock.Application.Tests.UseCases.Inteligencia;

/// <summary>#3931: a tela mostra os produtos que acabam primeiro, não os lotes mais recentes.</summary>
public class CalcularProjecaoRupturaUseCaseTests
{
    private readonly Guid _empresaId = Guid.NewGuid();
    private readonly IAnalyticsRepository _analytics = Substitute.For<IAnalyticsRepository>();

    private static ProdutoReposicaoSnapshot Produto(string nome, decimal saldo, decimal velocidade) =>
        new(Guid.NewGuid(), null, nome, saldo, null, null, null, null, 100, 50, velocidade, 30, 3, 1, null, null);

    private CalcularProjecaoRupturaUseCase Criar(params ProdutoReposicaoSnapshot[] snapshot)
    {
        _analytics.GetSnapshotReposicaoAsync(_empresaId, null, Arg.Any<int>(), Arg.Any<int>(),
                Arg.Any<int?>(), Arg.Any<int?>(), Arg.Any<CancellationToken>())
            .Returns(snapshot);
        return new CalcularProjecaoRupturaUseCase(_analytics, NullLogger<CalcularProjecaoRupturaUseCase>.Instance);
    }

    [Fact]
    public async Task Com_mais_de_cinco_produtos_traz_na_primeira_pagina_os_que_acabam_primeiro()
    {
        var useCase = Criar(
            Produto("A", 10, 1m), Produto("B", 10, 2m), Produto("D", 10, 0.5m),
            Produto("E", 10, 0.1m), Produto("F", 10, 0.2m), Produto("Critico", 10, 5m), Produto("Parado", 10, 0m));

        var (itens, total) = await useCase.ExecuteAsync(new CalcularProjecaoRupturaCommand(_empresaId, 1, 5));

        total.Should().Be(7);
        itens.Select(i => i.NomeProduto).Should().Equal("Critico", "B", "A", "D", "F");
        itens.First().DiasAteRuptura.Should().Be(2);
    }

    [Fact]
    public async Task Produto_acima_do_minimo_que_acaba_em_poucos_dias_sai_primeiro()
    {
        var acimaDoMinimo = new ProdutoReposicaoSnapshot(Guid.NewGuid(), null, "Acima", 50m, null, null, null, null,
            10, 5, 25m, 30, 3, 1, null, null);
        var useCase = Criar(Produto("Outro", 10, 1m), acimaDoMinimo, Produto("Parado", 10, 0m));

        var (itens, total) = await useCase.ExecuteAsync(new CalcularProjecaoRupturaCommand(_empresaId, 1, 5));

        total.Should().Be(3);
        itens.First().NomeProduto.Should().Be("Acima");
        itens.First().DiasAteRuptura.Should().Be(2);
    }

    [Fact]
    public async Task Sem_saida_fica_por_ultimo_e_o_empate_desempata_pelo_nome()
    {
        var useCase = Criar(Produto("Zeta", 10, 0m), Produto("Beta", 10, 1m), Produto("Alfa", 10, 1m));

        var (itens, _) = await useCase.ExecuteAsync(new CalcularProjecaoRupturaCommand(_empresaId));

        itens.Select(i => i.NomeProduto).Should().Equal("Alfa", "Beta", "Zeta");
    }

    [Fact]
    public async Task Produto_aparece_uma_vez_com_o_saldo_somado_da_fonte_unica_e_pagina_em_memoria()
    {
        var produto = Produto("Queijo", 7m, 1.234m);
        var useCase = Criar(produto, Produto("Outro", 10, 0.1m));

        var (itens, total) = await useCase.ExecuteAsync(new CalcularProjecaoRupturaCommand(_empresaId, 1, 1));

        total.Should().Be(2);
        var item = itens.Should().ContainSingle().Subject;
        item.Should().BeEquivalentTo(new
        {
            ItemEstoqueId = Guid.Empty, ProdutoId = produto.ProdutoId, NomeProduto = "Queijo",
            QuantidadeAtual = 7m, TaxaSaidaDiaria = 1.23m, DiasAteRuptura = 5
        });
        item.DataEstimadaRuptura.Should().BeCloseTo(DateTime.UtcNow.AddDays(5), TimeSpan.FromMinutes(1));

        var segunda = await useCase.ExecuteAsync(new CalcularProjecaoRupturaCommand(_empresaId, 2, 1));
        segunda.Items.Should().ContainSingle().Which.NomeProduto.Should().Be("Outro");
    }
}
