using EasyStock.Application.Services.Atendimento;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;

namespace EasyStock.Application.Tests.Services.Atendimento;

/// <summary>#3721: o pedido que a guarda lê é o texto do cliente desde a última fala da equipe, áudio pela transcrição.</summary>
public class PedidoDoClienteTests
{
    private static readonly Guid Empresa = Guid.NewGuid();
    private static readonly Guid Conversa = Guid.NewGuid();
    private static readonly DateTime Agora = new(2026, 12, 10, 21, 30, 0, DateTimeKind.Utc);

    private static Mensagem Cliente(string? texto, string? transcricao = null)
    {
        if (transcricao is null)
            return Mensagem.Entrada(Empresa, Conversa, Agora, TipoConteudoMensagem.Texto, texto, Guid.NewGuid().ToString());
        var audio = Mensagem.Entrada(Empresa, Conversa, Agora, TipoConteudoMensagem.Audio, texto, Guid.NewGuid().ToString());
        audio.RegistrarTranscricao(transcricao);
        return audio;
    }

    private static Mensagem Agente(string texto) =>
        Mensagem.Saida(Empresa, Conversa, AutorMensagem.Agente, Agora, TipoConteudoMensagem.Texto, texto);

    [Fact]
    public void DuasMensagensSeguidasDoClienteSaoJuntas()
    {
        var historico = new[] { Cliente("Orçamento pra evento de 50 pessoas"), Cliente("sábado vocês conseguem?") };

        PedidoDoCliente.Montar(historico).Should().Be("Orçamento pra evento de 50 pessoas sábado vocês conseguem?");
    }

    [Fact]
    public void AudioEntraPelaTranscricao()
    {
        var historico = new[] { Cliente("[áudio] Orçamento pra evento de 50 pessoas", "Orçamento pra evento de 50 pessoas") };

        PedidoDoCliente.Montar(historico).Should().Be("Orçamento pra evento de 50 pessoas");
    }

    [Fact]
    public void AudioSemTranscricaoNaoEntraNoPedido()
    {
        var historico = new[] { Cliente("[áudio recebido]"), Cliente("sábado vocês conseguem?") };

        PedidoDoCliente.Montar(historico).Should().Be("sábado vocês conseguem?");
    }

    [Fact]
    public void FalaDaEquipeZeraOPedidoAnterior()
    {
        var historico = new[] { Cliente("Orçamento pra evento de 50 pessoas"), Agente("Vou passar para a dona."), Cliente("sábado?") };

        PedidoDoCliente.Montar(historico).Should().Be("sábado?");
    }

    [Fact]
    public void SemMensagemDoClienteDevolveNulo() =>
        PedidoDoCliente.Montar([Agente("Oi! Como posso ajudar?")]).Should().BeNull();
}
