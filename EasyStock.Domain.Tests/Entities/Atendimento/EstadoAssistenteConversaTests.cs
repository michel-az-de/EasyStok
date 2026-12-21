using System.Text.Json.Nodes;
using EasyStock.Domain.Entities.Atendimento;
using FluentAssertions;

namespace EasyStock.Domain.Tests.Entities.Atendimento;

public class EstadoAssistenteConversaTests
{
    private static readonly DateTime T0 = new(2026, 12, 21, 12, 0, 0, DateTimeKind.Utc);

    private static EstadoAssistenteConversa Novo() => EstadoAssistenteConversa.Criar(Guid.NewGuid(), Guid.NewGuid(), T0);

    [Fact]
    public void Criar_nasce_ligada_e_vazia()
    {
        var e = Novo();

        e.Desligada.Should().BeFalse();
        e.TurnoDevidoEm.Should().BeNull();
        e.RespostasSeguidas.Should().Be(0);
        e.HumanoChamadoEm.Should().BeNull();
        e.RascunhoTexto.Should().BeNull();
        e.PropostasJson.Should().Be("[]");
        e.CriadoEm.Should().Be(T0);
        e.AlteradoEm.Should().Be(T0);
        e.PodeResponder.Should().BeTrue();
    }

    [Fact]
    public void Criar_recusa_ids_vazios()
    {
        var a = () => EstadoAssistenteConversa.Criar(Guid.Empty, Guid.NewGuid(), T0);
        var b = () => EstadoAssistenteConversa.Criar(Guid.NewGuid(), Guid.Empty, T0);
        a.Should().Throw<ArgumentException>();
        b.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void AgendarTurno_marca_o_turno_e_zera_a_sequencia()
    {
        var e = Novo();
        e.GuardarRascunho("oi", T0);

        e.AgendarTurno(T0.AddSeconds(30), T0.AddSeconds(1));

        e.TurnoDevidoEm.Should().Be(T0.AddSeconds(30));
        e.RespostasSeguidas.Should().Be(0);
        e.AlteradoEm.Should().Be(T0.AddSeconds(1));
    }

    [Fact]
    public void AgendarTurno_em_rajada_fica_com_o_mais_tarde()
    {
        var e = Novo();
        e.AgendarTurno(T0.AddSeconds(30), T0);

        e.AgendarTurno(T0.AddSeconds(45), T0.AddSeconds(15));
        e.TurnoDevidoEm.Should().Be(T0.AddSeconds(45));

        e.AgendarTurno(T0.AddSeconds(20), T0.AddSeconds(16));
        e.TurnoDevidoEm.Should().Be(T0.AddSeconds(45));
    }

    [Fact]
    public void AdiarTurno_move_so_a_data_e_preserva_a_sequencia()
    {
        var e = Novo();
        e.AgendarTurno(T0.AddSeconds(30), T0);
        e.GuardarRascunho("oi", T0);
        e.GuardarRascunho("de novo", T0);

        e.AdiarTurno(T0.AddSeconds(50), T0.AddSeconds(31));

        e.TurnoDevidoEm.Should().Be(T0.AddSeconds(50));
        e.RespostasSeguidas.Should().Be(2);
        e.AlteradoEm.Should().Be(T0.AddSeconds(31));
    }

    [Fact]
    public void AdiarTurno_nao_adianta_um_turno_ja_marcado_mais_tarde()
    {
        var e = Novo();
        e.AgendarTurno(T0.AddSeconds(60), T0);

        e.AdiarTurno(T0.AddSeconds(20), T0.AddSeconds(1));

        e.TurnoDevidoEm.Should().Be(T0.AddSeconds(60));
    }

    [Fact]
    public void ConcluirTurno_limpa_o_turno()
    {
        var e = Novo();
        e.AgendarTurno(T0.AddSeconds(30), T0);

        e.ConcluirTurno(T0.AddSeconds(31));

        e.TurnoDevidoEm.Should().BeNull();
        e.AlteradoEm.Should().Be(T0.AddSeconds(31));
    }

    [Fact]
    public void GuardarRascunho_substitui_o_anterior_e_soma_resposta()
    {
        var e = Novo();

        e.GuardarRascunho("primeiro", T0);
        e.GuardarRascunho("segundo", T0.AddMinutes(1));

        e.RascunhoTexto.Should().Be("segundo");
        e.RascunhoEm.Should().Be(T0.AddMinutes(1));
        e.RespostasSeguidas.Should().Be(2);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void GuardarRascunho_vazio_lanca(string? texto)
    {
        var act = () => Novo().GuardarRascunho(texto!, T0);
        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void PodeResponder_cai_no_teto_de_respostas_seguidas()
    {
        var e = Novo();
        for (var i = 0; i < EstadoAssistenteConversa.TetoDeRespostasSeguidas - 1; i++) e.GuardarRascunho("r", T0);
        e.PodeResponder.Should().BeTrue();

        e.GuardarRascunho("r", T0);

        EstadoAssistenteConversa.TetoDeRespostasSeguidas.Should().Be(3);
        e.PodeResponder.Should().BeFalse();
    }

    [Fact]
    public void PodeResponder_volta_quando_o_cliente_fala_de_novo()
    {
        var e = Novo();
        for (var i = 0; i < 3; i++) e.GuardarRascunho("r", T0);

        e.AgendarTurno(T0.AddSeconds(30), T0);

        e.PodeResponder.Should().BeTrue();
    }

    [Fact]
    public void Desligar_e_Ligar_alternam_PodeResponder()
    {
        var e = Novo();

        e.Desligar(T0.AddSeconds(1));
        e.Desligada.Should().BeTrue();
        e.PodeResponder.Should().BeFalse();

        e.Ligar(T0.AddSeconds(2));
        e.Desligada.Should().BeFalse();
        e.PodeResponder.Should().BeTrue();
    }

    [Fact]
    public void Humano_chamado_nao_retoma_sozinha_nem_com_novo_turno()
    {
        var e = Novo();
        e.MarcarHumanoChamado(T0);

        e.AgendarTurno(T0.AddSeconds(30), T0);

        e.HumanoChamadoEm.Should().Be(T0);
        e.PodeResponder.Should().BeFalse();
    }

    [Fact]
    public void Retomar_limpa_humano_e_zera_a_sequencia()
    {
        var e = Novo();
        for (var i = 0; i < 3; i++) e.GuardarRascunho("r", T0);
        e.MarcarHumanoChamado(T0);

        e.Retomar(T0.AddMinutes(5));

        e.HumanoChamadoEm.Should().BeNull();
        e.RespostasSeguidas.Should().Be(0);
        e.PodeResponder.Should().BeTrue();
        e.AlteradoEm.Should().Be(T0.AddMinutes(5));
    }

    [Fact]
    public void RegistrarProposta_acrescenta_objetos_em_ordem()
    {
        var e = Novo();

        e.RegistrarProposta("""{"item":"pizza","qtd":1}""", T0);
        e.RegistrarProposta("""{"item":"suco"}""", T0.AddSeconds(1));

        var lista = JsonNode.Parse(e.PropostasJson)!.AsArray();
        lista.Should().HaveCount(2);
        lista[0]!["item"]!.GetValue<string>().Should().Be("pizza");
        lista[1]!["item"]!.GetValue<string>().Should().Be("suco");
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("\"texto\"")]
    [InlineData("42")]
    [InlineData("nao e json")]
    [InlineData("")]
    public void RegistrarProposta_recusa_o_que_nao_e_objeto_json(string json)
    {
        var e = Novo();

        var act = () => e.RegistrarProposta(json, T0);

        act.Should().Throw<ArgumentException>();
        e.PropostasJson.Should().Be("[]");
    }

    [Fact]
    public void DescartarRascunho_limpa_o_rascunho_e_preserva_o_resto()
    {
        var e = Novo();
        e.GuardarRascunho("oi", T0);
        e.AgendarTurno(T0.AddMinutes(5), T0);
        e.GuardarRascunho("oi de novo", T0);
        e.MarcarHumanoChamado(T0);
        e.Desligar(T0);

        e.DescartarRascunho(T0.AddMinutes(1));

        e.RascunhoTexto.Should().BeNull();
        e.RascunhoEm.Should().BeNull();
        e.HumanoChamadoEm.Should().Be(T0);
        e.Desligada.Should().BeTrue();
        e.TurnoDevidoEm.Should().Be(T0.AddMinutes(5));
        e.RespostasSeguidas.Should().Be(1);
        e.AlteradoEm.Should().Be(T0.AddMinutes(1));
    }

    [Fact]
    public void DescartarRascunho_sem_rascunho_nao_muda_nada()
    {
        var e = Novo();

        e.DescartarRascunho(T0.AddMinutes(1));

        e.RascunhoTexto.Should().BeNull();
        e.RascunhoEm.Should().BeNull();
        e.AlteradoEm.Should().Be(T0);
    }
}
