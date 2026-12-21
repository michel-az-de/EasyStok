using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Exceptions;
using FluentAssertions;

namespace EasyStock.Domain.Tests.Entities.Atendimento;

public class ConfiguracaoAtendimentoTests
{
    private static ConfiguracaoAtendimento Padrao() => ConfiguracaoAtendimento.CriarPadrao(Guid.NewGuid());

    [Fact]
    public void PadraoValido()
    {
        var config = Padrao();

        config.RespiroMinutos.Should().Be(40);
        config.TempoPreparoPadraoMinutos.Should().Be(60);
        config.SlaRespostaMinutos.Should().Be(ConfiguracaoAtendimento.SlaRespostaPadraoMinutos).And.Be(5);
        config.WebhookVerificadoEm.Should().BeNull();
        config.UltimaMensagemRecebidaEm.Should().BeNull();
    }

    [Fact]
    public void Atualizar_com_respiro_negativo_lanca()
    {
        var act = () => Padrao().Atualizar(null, respiroMinutos: -1, null);
        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void Atualizar_com_tempo_preparo_zero_lanca()
    {
        var act = () => Padrao().Atualizar(null, null, tempoPreparoPadraoMinutos: 0);
        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void Atualizar_muda_mensagem_fora_da_area()
    {
        var config = Padrao();
        config.Atualizar("  Só entregamos no centro.  ", null, null);

        config.MensagemForaArea.Should().Be("Só entregamos no centro.");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(30)]
    [InlineData(240)]
    public void Atualizar_aceita_sla_dentro_da_faixa(int minutos)
    {
        var config = Padrao();
        config.Atualizar(null, null, null, slaRespostaMinutos: minutos);

        config.SlaRespostaMinutos.Should().Be(minutos);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(241)]
    public void Atualizar_com_sla_fora_da_faixa_lanca_e_nao_muda(int minutos)
    {
        var config = Padrao();
        var act = () => config.Atualizar(null, null, null, slaRespostaMinutos: minutos);

        act.Should().Throw<ArgumentOutOfRangeException>().WithMessage("*1 e 240*");
        config.SlaRespostaMinutos.Should().Be(5);
    }

    [Fact]
    public void Atualizar_sem_sla_mantem_o_atual()
    {
        var config = Padrao();
        config.Atualizar(null, null, null, slaRespostaMinutos: 12);
        config.Atualizar("outra mensagem", null, null);

        config.SlaRespostaMinutos.Should().Be(12);
    }

    [Fact]
    public void Padrao_traz_a_assistente_com_persona_e_horario_humano()
    {
        var config = Padrao();

        config.PersonaAssistente.Should().Be("Baba");
        config.HumanoDas.Should().Be(new TimeOnly(8, 0));
        config.HumanoAte.Should().Be(new TimeOnly(19, 0));
    }

    [Fact]
    public void DefinirAssistente_grava_persona_aparada_e_horario()
    {
        var config = Padrao();
        var agora = new DateTime(2026, 12, 21, 12, 0, 0, DateTimeKind.Utc);

        config.DefinirAssistente("  Nina ", new TimeOnly(9, 0), new TimeOnly(18, 30), agora);

        config.PersonaAssistente.Should().Be("Nina");
        config.HumanoDas.Should().Be(new TimeOnly(9, 0));
        config.HumanoAte.Should().Be(new TimeOnly(18, 30));
        config.AlteradoEm.Should().Be(agora);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("0123456789012345678901234567890123456789X")]
    public void DefinirAssistente_com_persona_invalida_lanca(string persona)
    {
        var act = () => Padrao().DefinirAssistente(persona, new TimeOnly(8, 0), new TimeOnly(19, 0), DateTime.UnixEpoch);
        act.Should().Throw<RegraDeDominioVioladaException>();
    }

    [Fact]
    public void DefinirAssistente_aceita_persona_de_40_caracteres()
    {
        var config = Padrao();
        config.DefinirAssistente(new string('a', 40), new TimeOnly(8, 0), new TimeOnly(19, 0), DateTime.UnixEpoch);
        config.PersonaAssistente.Should().HaveLength(40);
    }

    [Fact]
    public void DefinirAssistente_com_das_nao_antes_de_ate_lanca_e_nao_muda_nada()
    {
        var config = Padrao();

        var act = () => config.DefinirAssistente("Nina", new TimeOnly(19, 0), new TimeOnly(19, 0), DateTime.UnixEpoch);

        act.Should().Throw<RegraDeDominioVioladaException>();
        config.PersonaAssistente.Should().Be("Baba");
    }
}
