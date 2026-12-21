using EasyStock.Domain.Integration;
using FluentAssertions;

namespace EasyStock.Domain.Tests.Integration;

/// <summary>F1.1 (#3857): as transições do modo da conexão (ADR-0061 D2).</summary>
public class ConexaoIntegracaoTests
{
    private const string Merchant = "6f1d1f0e-3c1b-4c55-9a7e-0b8f3f6a1111";
    private static readonly DateTime Agora = new(2026, 12, 16, 12, 0, 0, DateTimeKind.Utc);

    private static ConexaoIntegracao Nova() => ConexaoIntegracao.Criar(Guid.NewGuid(), "ifood", Merchant, Agora);

    [Fact]
    public void Desconectar_sem_pedido_aberto_vai_a_desconectado()
    {
        var c = Nova();

        c.Desconectar(false, Agora).Should().BeTrue();

        c.Modo.Should().Be(ModoConexaoIntegracao.Desconectado);
    }

    [Fact]
    public void Desconectar_com_pedido_aberto_vai_a_somente_consulta()
    {
        var c = Nova();

        c.Desconectar(true, Agora).Should().BeTrue();

        c.Modo.Should().Be(ModoConexaoIntegracao.SomenteConsulta);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Desconectar_ja_desconectada_nao_muda_nada(bool temPedidoAberto)
    {
        var c = Nova();
        c.Desconectar(false, Agora);
        var depois = Agora.AddHours(1);

        c.Desconectar(temPedidoAberto, depois).Should().BeFalse();

        c.Modo.Should().Be(ModoConexaoIntegracao.Desconectado);
        c.AlteradaEm.Should().Be(Agora);
    }

    [Fact]
    public void Desconectar_em_somente_consulta_com_pedido_aberto_fica_como_esta()
    {
        var c = Nova();
        c.Desconectar(true, Agora);

        c.Desconectar(true, Agora.AddHours(1)).Should().BeFalse();

        c.Modo.Should().Be(ModoConexaoIntegracao.SomenteConsulta);
        c.AlteradaEm.Should().Be(Agora);
    }

    [Fact]
    public void Desconectar_em_somente_consulta_sem_pedido_aberto_conclui()
    {
        var c = Nova();
        c.Desconectar(true, Agora);

        c.Desconectar(false, Agora.AddHours(1)).Should().BeTrue();

        c.Modo.Should().Be(ModoConexaoIntegracao.Desconectado);
    }

    [Fact]
    public void Reconectar_em_producao_com_o_mesmo_identificador_e_idempotente()
    {
        var c = Nova();

        c.Reconectar(Merchant, Agora.AddHours(1)).Should().BeFalse();

        c.AlteradaEm.Should().Be(Agora);
    }

    [Fact]
    public void Reconectar_com_outro_identificador_troca_e_volta_sem_teste()
    {
        var c = Saudavel(Nova());
        var outro = "7a2e2a1f-4d2c-4d66-8b8f-1c9a4a7b2222";

        c.Reconectar(outro, Agora.AddHours(1)).Should().BeTrue();

        c.IdentificadorExterno.Should().Be(outro);
        c.Modo.Should().Be(ModoConexaoIntegracao.Producao);
        c.Saude.Should().Be(SaudeConexaoIntegracao.SemTeste);
    }

    [Fact]
    public void Reconectar_a_desconectada_volta_a_producao()
    {
        var c = Nova();
        c.Desconectar(false, Agora);

        c.Reconectar(Merchant, Agora.AddHours(1)).Should().BeTrue();

        c.Modo.Should().Be(ModoConexaoIntegracao.Producao);
    }

    /// <summary>A F1.2 passa a gravar a saúde; até lá o teste a põe por reflexão.</summary>
    private static ConexaoIntegracao ComSaude(ConexaoIntegracao c, SaudeConexaoIntegracao saude)
    {
        typeof(ConexaoIntegracao).GetProperty(nameof(ConexaoIntegracao.Saude))!.SetValue(c, saude);
        return c;
    }

    private static ConexaoIntegracao Saudavel(ConexaoIntegracao c) => ComSaude(c, SaudeConexaoIntegracao.Saudavel);

    [Fact]
    public void Religar_a_mesma_loja_em_somente_consulta_mantem_a_saude_e_o_polling()
    {
        // #3917: desistiu de desvincular com pedido aberto; a conexão testada não pode parar de receber os eventos dele.
        var c = Saudavel(Nova());
        Testada(c);
        c.Desconectar(true, Agora);

        c.Reconectar(Merchant, Agora.AddHours(1)).Should().BeTrue();

        c.Modo.Should().Be(ModoConexaoIntegracao.Producao);
        c.Saude.Should().Be(SaudeConexaoIntegracao.Saudavel);
        c.UltimoTesteEm.Should().Be(Agora);
        c.FalhasSeguidas.Should().Be(2);
        c.EntraNoPolling.Should().BeTrue();
        c.AlteradaEm.Should().Be(Agora.AddHours(1));
    }

    [Theory]
    [InlineData(true, "7a2e2a1f-4d2c-4d66-8b8f-1c9a4a7b2222")]
    [InlineData(false, Merchant)]
    public void Trocar_de_loja_ou_religar_a_desconectada_exige_novo_teste(bool temPedidoAberto, string identificador)
    {
        var c = Testada(Saudavel(Nova()));
        c.Desconectar(temPedidoAberto, Agora);

        c.Reconectar(identificador, Agora.AddHours(1)).Should().BeTrue();

        c.Saude.Should().Be(SaudeConexaoIntegracao.SemTeste);
        c.UltimoTesteEm.Should().BeNull();
        c.FalhasSeguidas.Should().Be(0);
        c.EntraNoPolling.Should().BeFalse();
    }

    private static ConexaoIntegracao Testada(ConexaoIntegracao c)
    {
        typeof(ConexaoIntegracao).GetProperty(nameof(ConexaoIntegracao.UltimoTesteEm))!.SetValue(c, Agora);
        typeof(ConexaoIntegracao).GetProperty(nameof(ConexaoIntegracao.FalhasSeguidas))!.SetValue(c, 2);
        return c;
    }

    [Fact]
    public void Em_producao_e_saudavel_entra_no_polling()
        => Saudavel(Nova()).EntraNoPolling.Should().BeTrue();

    [Fact]
    public void Em_somente_consulta_e_saudavel_continua_no_polling_ate_o_ultimo_pedido()
    {
        var c = Saudavel(Nova());
        c.Desconectar(true, Agora);

        c.Modo.Should().Be(ModoConexaoIntegracao.SomenteConsulta);
        c.EntraNoPolling.Should().BeTrue();
    }

    [Theory]
    [InlineData(SaudeConexaoIntegracao.SemTeste)]
    [InlineData(SaudeConexaoIntegracao.Falhando)]
    [InlineData(SaudeConexaoIntegracao.Vencida)]
    public void Em_somente_consulta_nao_saudavel_fica_fora_do_polling(SaudeConexaoIntegracao saude)
    {
        var c = Nova();
        c.Desconectar(true, Agora);
        ComSaude(c, saude);

        c.Modo.Should().Be(ModoConexaoIntegracao.SomenteConsulta);
        c.EntraNoPolling.Should().BeFalse();
    }

    [Fact]
    public void Desconectado_nao_entra_no_polling()
    {
        var c = Saudavel(Nova());
        c.Desconectar(false, Agora);

        c.EntraNoPolling.Should().BeFalse();
    }

    [Fact]
    public void Em_producao_sem_teste_nao_entra_no_polling()
        => Nova().EntraNoPolling.Should().BeFalse();
}
