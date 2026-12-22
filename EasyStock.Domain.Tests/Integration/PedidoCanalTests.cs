using EasyStock.Domain.Exceptions;
using EasyStock.Domain.Integration;
using FluentAssertions;

namespace EasyStock.Domain.Tests.Integration;

/// <summary>F1.4 (#3860): o pedido de canal guarda o que o pedido não guarda e expurga o dado pessoal em 1 ano (D20).</summary>
public class PedidoCanalTests
{
    private static readonly DateTime Agora = new(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc);

    private static PedidoCanal Novo(string idExterno = "ped-1") =>
        PedidoCanal.Criar(Guid.NewGuid(), Guid.NewGuid(), "ifood", idExterno, Agora,
            displayId: "1234", documentoNota: "12345678909", jsonBruto: "{\"id\":\"x\"}", troco: 5m);

    [Fact]
    public void Criar_guarda_canal_id_externo_e_o_que_chegou()
    {
        var c = Novo();

        c.Canal.Should().Be("ifood");
        c.IdExterno.Should().Be("ped-1");
        c.DisplayId.Should().Be("1234");
        c.Troco.Should().Be(5m);
        c.SubsidioCanal.Should().Be(0m);
        c.TaxasCanal.Should().Be(0m);
        c.EhTeste.Should().BeFalse();
        c.CriadoEm.Should().Be(Agora);
    }

    [Theory]
    [InlineData("", "x")]
    [InlineData("ifood", "")]
    [InlineData("ifood", "   ")]
    public void Criar_sem_canal_ou_id_externo_e_recusado(string canal, string idExterno)
    {
        var act = () => PedidoCanal.Criar(Guid.NewGuid(), Guid.NewGuid(), canal, idExterno, Agora);

        act.Should().Throw<RegraDeDominioVioladaException>();
    }

    [Fact]
    public void Criar_com_valor_negativo_e_recusado()
    {
        var act = () => PedidoCanal.Criar(Guid.NewGuid(), Guid.NewGuid(), "ifood", "x", Agora, taxasCanal: -1m);

        act.Should().Throw<RegraDeDominioVioladaException>();
    }

    [Fact]
    public void Expurgo_apaga_documento_e_bruto_apos_um_ano_e_mantem_valores()
    {
        var c = Novo();

        c.Expurgar(Agora.AddYears(1).AddDays(1)).Should().BeTrue();

        c.DocumentoNota.Should().BeNull();
        c.JsonBruto.Should().BeNull();
        c.DisplayId.Should().Be("1234");
        c.Troco.Should().Be(5m);
        c.IdExterno.Should().Be("ped-1");
    }

    [Fact]
    public void Expurgo_antes_de_um_ano_nao_apaga()
    {
        var c = Novo();

        c.Expurgar(Agora.AddYears(1).AddDays(-1)).Should().BeFalse();

        c.DocumentoNota.Should().NotBeNull();
        c.JsonBruto.Should().NotBeNull();
    }

    [Fact]
    public void Limite_de_retencao_e_um_ano_antes_de_agora()
    {
        PedidoCanal.LimiteDeRetencao(Agora).Should().Be(Agora.AddYears(-1));
    }

    [Fact]
    public void Criar_normaliza_o_canal_em_minusculas_sem_espacos()
    {
        var c = PedidoCanal.Criar(Guid.NewGuid(), Guid.NewGuid(), "  iFood ", "ped-1", Agora);

        c.Canal.Should().Be("ifood");
    }

    [Fact]
    public void Complemento_recusa_nome_vazio_quantidade_zero_e_preco_negativo()
    {
        var e = Guid.NewGuid();
        var item = Guid.NewGuid();

        PedidoItemComplemento.Criar(e, item, "Bacon", "Extras", 1m, 2m, null).Nome.Should().Be("Bacon");
        new[]
        {
            () => PedidoItemComplemento.Criar(e, item, "  ", null, 1m, 2m, null),
            () => PedidoItemComplemento.Criar(e, item, "Bacon", null, 0m, 2m, null),
            () => PedidoItemComplemento.Criar(e, item, "Bacon", null, -1m, 2m, null),
            () => PedidoItemComplemento.Criar(e, item, "Bacon", null, 1m, -0.01m, null),
        }.Should().AllSatisfy(f => f.Should().Throw<RegraDeDominioVioladaException>());
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void Acao_recusa_vazia(string acao)
    {
        var act = () => PedidoCanalAcao.Registrar(Guid.NewGuid(), Guid.NewGuid(), acao, Agora);

        act.Should().Throw<RegraDeDominioVioladaException>();
        PedidoCanalAcao.Registrar(Guid.NewGuid(), Guid.NewGuid(), " aceitar ", Agora).Acao.Should().Be("aceitar");
    }
}
