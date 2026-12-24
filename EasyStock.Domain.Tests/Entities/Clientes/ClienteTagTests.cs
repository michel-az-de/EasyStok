using EasyStock.Domain.Entities;
using EasyStock.Domain.Exceptions;
using FluentAssertions;

namespace EasyStock.Domain.Tests.Entities.Clientes;

/// <summary>S24: tag do cliente é normalizada (minúscula, sem acento, até 40) e única por cliente.</summary>
public class ClienteTagTests
{
    private static readonly DateTime Agora = new(2026, 9, 30, 12, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData("sem_mariscos", true)]
    [InlineData("sem_noz", true)]
    [InlineData("sem_laticinios", true)]
    [InlineData("sem_frutos_do_mar", true)]
    [InlineData("nao_come_camarao", true)]
    [InlineData("evita_acucar", true)]
    [InlineData("reclamou_do_peixe", false)]
    [InlineData("cliente_novo", false)]
    [InlineData("restricao_a_leite", true)]
    [InlineData("zero_acucar", true)]
    [InlineData("evitar_leite", true)]
    [InlineData("nunca_leite", true)]
    [InlineData("amendoim", true)]
    [InlineData("frutos_do_mar", true)]
    [InlineData("nao_pagou_o_camarao", false)]
    [InlineData("sem_leite_paga_no_pix", true)]
    [InlineData("nao_come_camarao_pagou_sinal", true)]
    [InlineData("leite_e_ovo", true)]
    [InlineData("proteina_do_leite", true)]
    [InlineData("camarao_nao_pode", true)]
    [InlineData("restricoes_leite", true)]
    [InlineData("nao_retirou_o_peixe", false)]
    // Alimento fora da lista de alérgenos: "sem" e "não come" já dizem a restrição.
    [InlineData("sem_amendoas", true)]
    [InlineData("sem_lacteos", true)]
    [InlineData("sem_queijo", true)]
    [InlineData("sem_cebola", true)]
    [InlineData("nao_come_porco", true)]
    [InlineData("nao_pode_porco", true)]
    [InlineData("avela", true)]
    [InlineData("aplv", true)]
    [InlineData("sem_glutem", true)]
    [InlineData("tem_restricao", true)]
    // Verbo de cozinha não é marcador da equipe.
    [InlineData("nao_chega_perto_de_camarao", true)]
    [InlineData("nao_trocar_por_peixe", true)]
    [InlineData("retirar_o_camarao", true)]
    [InlineData("trocar_leite_por_leite_de_soja", true)]
    [InlineData("leite_e_ovo_paga_no_pix", true)]
    [InlineData("trocou_o_peixe", false)]
    [InlineData("devolucao_do_peixe", false)]
    [InlineData("sem_troco", false)]
    [InlineData("sem_resposta", false)]
    [InlineData("sem_cadastro", false)]
    [InlineData("nao_pagou", false)]
    [InlineData("nao_pode_pagar", false)]
    public void EhAlimentar_exige_negacao_antes_do_alergeno(string tag, bool esperado) =>
        ClienteTag.EhAlimentar(tag).Should().Be(esperado);

    [Fact]
    public void NormalizaEUnica()
    {
        var cliente = Cliente.Criar(Guid.NewGuid(), "Maria");

        var primeira = cliente.AdicionarTag("  Sem Glúten ", OrigemClienteTag.Dona, Agora);
        var repetida = cliente.AdicionarTag("sem_gluten", OrigemClienteTag.Agente, Agora.AddMinutes(1));

        primeira.Should().NotBeNull();
        primeira!.Tag.Should().Be("sem_gluten");
        primeira.Origem.Should().Be(OrigemClienteTag.Dona);
        primeira.EmpresaId.Should().Be(cliente.EmpresaId);
        primeira.ClienteId.Should().Be(cliente.Id);
        primeira.CriadoEm.Should().Be(Agora);
        repetida.Should().BeNull("tag duplicada é no-op no domínio");
        cliente.Tags.Should().ContainSingle();
    }

    [Theory]
    [InlineData("Intolerante à Lactose", "intolerante_a_lactose")]
    [InlineData("VEGANO", "vegano")]
    [InlineData("pão-de-ló", "pao_de_lo")]
    [InlineData("  encomenda  ", "encomenda")]
    public void Normalizar(string entrada, string esperado) =>
        ClienteTag.Normalizar(entrada).Should().Be(esperado);

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("!!!")]
    public void TagVaziaEhRecusada(string entrada)
    {
        var cliente = Cliente.Criar(Guid.NewGuid(), "Maria");
        var act = () => cliente.AdicionarTag(entrada, OrigemClienteTag.Dona, Agora);
        act.Should().Throw<RegraDeDominioVioladaException>();
    }

    [Fact]
    public void TagAcimaDe40CaracteresEhRecusada()
    {
        var cliente = Cliente.Criar(Guid.NewGuid(), "Maria");
        var act = () => cliente.AdicionarTag(new string('a', 41), OrigemClienteTag.Dona, Agora);
        act.Should().Throw<RegraDeDominioVioladaException>();
    }

    [Fact]
    public void OrigemForaDoVocabularioEhRecusada()
    {
        var cliente = Cliente.Criar(Guid.NewGuid(), "Maria");
        var act = () => cliente.AdicionarTag("vegano", "cliente", Agora);
        act.Should().Throw<RegraDeDominioVioladaException>();
    }

    [Fact]
    public void RemoverTagNormalizaAntesDeProcurar()
    {
        var cliente = Cliente.Criar(Guid.NewGuid(), "Maria");
        cliente.AdicionarTag("vegano", OrigemClienteTag.Dona, Agora);

        cliente.RemoverTag("Vegano").Should().BeTrue();
        cliente.RemoverTag("vegano").Should().BeFalse();
        cliente.Tags.Should().BeEmpty();
    }

    [Fact]
    public void SugeridasJaEstaoNormalizadas() =>
        ClienteTag.Sugeridas.Should().OnlyContain(t => ClienteTag.Normalizar(t) == t)
            .And.Contain(["intolerante_lactose", "vegano", "sem_gluten", "risco", "encomenda"]);
}
