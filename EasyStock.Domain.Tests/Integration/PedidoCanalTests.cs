using EasyStock.Domain.Exceptions;
using EasyStock.Domain.Integration;
using FluentAssertions;

namespace EasyStock.Domain.Tests.Integration;

/// <summary>F1.4 (#3860): o pedido de canal guarda o que o pedido não guarda e valida o que a coluna aceita (#3970).</summary>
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
    public void Criar_com_empresa_ou_pedido_vazio_e_recusado()
    {
        var semEmpresa = () => PedidoCanal.Criar(Guid.Empty, Guid.NewGuid(), "ifood", "x", Agora);
        var semPedido = () => PedidoCanal.Criar(Guid.NewGuid(), Guid.Empty, "ifood", "x", Agora);

        semEmpresa.Should().Throw<RegraDeDominioVioladaException>().WithMessage("*empresa*");
        semPedido.Should().Throw<RegraDeDominioVioladaException>().WithMessage("*pedido*");
    }

    [Theory]
    [InlineData(PedidoCanal.CanalMaximo + 1, "canal")]
    [InlineData(PedidoCanal.IdExternoMaximo + 1, "id do pedido no canal")]
    [InlineData(PedidoCanal.DisplayIdMaximo + 1, "display")]
    [InlineData(PedidoCanal.CodigoColetaMaximo + 1, "coleta")]
    public void Criar_acima_do_limite_da_coluna_e_recusado_com_o_nome_do_campo(int tamanho, string campo)
    {
        var longo = new string('a', tamanho);
        var act = () => PedidoCanal.Criar(Guid.NewGuid(), Guid.NewGuid(),
            campo == "canal" ? longo : "ifood", campo == "id do pedido no canal" ? longo : "x", Agora,
            displayId: campo == "display" ? longo : null, codigoColeta: campo == "coleta" ? longo : null);

        act.Should().Throw<RegraDeDominioVioladaException>().WithMessage($"*{campo}*");
    }

    [Fact]
    public void Criar_no_limite_da_coluna_e_aceito_e_tira_espacos_das_pontas()
    {
        var c = PedidoCanal.Criar(Guid.NewGuid(), Guid.NewGuid(), new string('a', PedidoCanal.CanalMaximo),
            new string('b', PedidoCanal.IdExternoMaximo), Agora, displayId: " 9876 ", codigoColeta: " 1234 ");

        c.DisplayId.Should().Be("9876");
        c.CodigoColeta.Should().Be("1234");
    }

    [Theory]
    [InlineData("123.456.789-09", "12345678909")]
    [InlineData("12.345.678/0001-95", "12345678000195")]
    [InlineData("   ", null)]
    [InlineData(null, null)]
    public void Documento_da_nota_e_gravado_so_com_digitos(string? informado, string? esperado) =>
        PedidoCanal.Criar(Guid.NewGuid(), Guid.NewGuid(), "ifood", "x", Agora, documentoNota: informado)
            .DocumentoNota.Should().Be(esperado);

    [Fact]
    public void Documento_acima_do_limite_e_recusado()
    {
        var act = () => PedidoCanal.Criar(Guid.NewGuid(), Guid.NewGuid(), "ifood", "x", Agora,
            documentoNota: new string('1', PedidoCanal.DocumentoMaximo + 1));

        act.Should().Throw<RegraDeDominioVioladaException>().WithMessage("*documento*");
    }

    [Fact]
    public void Criar_com_valor_negativo_e_recusado()
    {
        var act = () => PedidoCanal.Criar(Guid.NewGuid(), Guid.NewGuid(), "ifood", "x", Agora, taxasCanal: -1m);

        act.Should().Throw<RegraDeDominioVioladaException>();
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
