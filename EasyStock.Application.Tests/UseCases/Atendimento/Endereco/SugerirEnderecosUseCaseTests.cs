using EasyStock.Application.Ports.Output.Lookup;
using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Application.UseCases.Atendimento.Endereco;
using StorefrontEntity = EasyStock.Domain.Entities.Storefront.Storefront;

namespace EasyStock.Application.Tests.UseCases.Atendimento.Endereco;

/// <summary>#4043: CEP ou nome da rua viram até 6 sugestões, puxadas para perto da cozinha.</summary>
public class SugerirEnderecosUseCaseTests
{
    private readonly Guid _empresaId = Guid.NewGuid();
    private readonly IStorefrontRepository _lojas = Substitute.For<IStorefrontRepository>();
    private readonly ISugestaoEnderecoClient _busca = Substitute.For<ISugestaoEnderecoClient>();

    private static readonly SugestaoEndereco DoCep =
        new("Avenida Paulista", null, "Bela Vista", "São Paulo", "SP", "01310100", null, null);

    private static readonly SugestaoEndereco DaBusca =
        new("Avenida Paulista", "1000", "Bela Vista", "Sao Paulo", "SP", "01310100", -23.56, -46.65);

    public SugerirEnderecosUseCaseTests() => Acha();

    private void Acha(params SugestaoEndereco[] itens) =>
        _busca.PorTextoAsync(Arg.Any<string>(), Arg.Any<(double, double)?>(), Arg.Any<CancellationToken>())
            .Returns(itens);

    private void Loja(double? lat, double? lng)
    {
        var loja = StorefrontEntity.Criar(_empresaId, "casa-da-baba", "Casa da Baba", 0m);
        loja.ConfigurarFreteRaio(lat, lng, null, null, null, null);
        _lojas.GetByEmpresaAsync(_empresaId, Arg.Any<CancellationToken>()).Returns(loja);
    }

    private Task<IReadOnlyList<SugestaoEnderecoResult>> Buscar(string? texto) =>
        new SugerirEnderecosUseCase(_lojas, _busca).ExecuteAsync(new SugerirEnderecosInput(_empresaId, texto));

    [Theory]
    [InlineData("01310100")]
    [InlineData(" 01310-100 ")]
    [InlineData("01.310 100")]
    public async Task Cep_devolve_um_item_com_a_coordenada_da_mesma_cidade(string texto)
    {
        _busca.PorCepAsync("01310100", Arg.Any<CancellationToken>()).Returns(DoCep);
        Acha(DaBusca);

        var r = Assert.Single(await Buscar(texto));

        Assert.Equal(new SugestaoEnderecoResult(
            "Avenida Paulista", null, "Bela Vista", "São Paulo", "SP", "01310100", -23.56, -46.65, "cep"), r);
        await _busca.Received(1).PorTextoAsync("Avenida Paulista, São Paulo", null, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Cep_nao_copia_coordenada_de_outra_cidade()
    {
        _busca.PorCepAsync("01310100", Arg.Any<CancellationToken>()).Returns(DoCep);
        Acha(DaBusca with { Cidade = "Santos" });

        var r = Assert.Single(await Buscar("01310100"));

        Assert.Null(r.Lat);
        Assert.Null(r.Lng);
    }

    [Fact]
    public async Task Cep_nao_encontrado_e_lista_vazia()
    {
        Assert.Empty(await Buscar("99999-999"));
        Assert.DoesNotContain(_busca.ReceivedCalls(), c => c.GetMethodInfo().Name == nameof(ISugestaoEnderecoClient.PorTextoAsync));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ru  ")]
    public async Task Texto_curto_nao_chama_ninguem(string? texto)
    {
        Assert.Empty(await Buscar(texto));
        Assert.Empty(_busca.ReceivedCalls());
        Assert.Empty(_lojas.ReceivedCalls());
    }

    [Fact]
    public async Task Texto_longo_e_cortado_em_120()
    {
        await Buscar(new string('a', 200));

        await _busca.Received(1).PorTextoAsync(new string('a', 120), null, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Texto_busca_perto_da_cozinha_com_origem_busca_e_no_maximo_6()
    {
        Loja(-23.55, -46.63);
        Acha([.. Enumerable.Range(1, 8).Select(i => DaBusca with { Numero = i.ToString() })]);

        var r = await Buscar("  rua augusta ");

        Assert.Equal(6, r.Count);
        Assert.All(r, item => Assert.Equal("busca", item.Origem));
        await _busca.Received(1).PorTextoAsync("rua augusta", (-23.55, -46.63), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData(-23.55, null)]
    public async Task Loja_sem_coordenada_nao_da_vies(double? lat, double? lng)
    {
        Loja(lat, lng);

        await Buscar("rua augusta");

        await _busca.Received(1).PorTextoAsync("rua augusta", null, Arg.Any<CancellationToken>());
    }
}
