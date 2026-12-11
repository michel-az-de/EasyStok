using EasyStock.Application.Services.Atendimento;
using EasyStock.Application.UseCases.Atendimento;
using EasyStock.Application.UseCases.Atendimento.Inbox;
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

        PedidoDoCliente.Montar(historico).Should().Be("[áudio] Orçamento pra evento de 50 pessoas");
    }

    [Fact]
    public void AudioSemTranscricaoNaoEntraNoPedido()
    {
        var audioSemTranscricao = Mensagem.Entrada(Empresa, Conversa, Agora, TipoConteudoMensagem.Audio, "[áudio recebido]", Guid.NewGuid().ToString());
        var historico = new[] { audioSemTranscricao, Cliente("sábado vocês conseguem?") };

        PedidoDoCliente.Montar(historico).Should().Be("sábado vocês conseguem?");
    }

    [Fact]
    public void FalaDoAssistenteNaoZeraOPedidoDoCliente()
    {
        var historico = new[] { Cliente("Orçamento pra evento de 50 pessoas"), Agente("Me passa a data?"), Cliente("sábado, conseguem?") };

        PedidoDoCliente.Montar(historico).Should().Be("Orçamento pra evento de 50 pessoas sábado, conseguem?");
    }

    [Fact]
    public void EscaladaDaGuardaNaoZeraOPedidoDoCliente()
    {
        var escalada = Mensagem.Saida(Empresa, Conversa, AutorMensagem.Sistema, Agora, TipoConteudoMensagem.Texto,
            EscalarConversaUseCase.PrefixoMotivo + GuardaRespostaAgente.MotivoEventoOuEncomenda);
        var historico = new[] { Cliente("Orçamento pra evento de 50 pessoas"), escalada, Cliente("sábado, conseguem?") };

        PedidoDoCliente.Montar(historico).Should().Be("Orçamento pra evento de 50 pessoas sábado, conseguem?");
    }

    [Fact]
    public void FalaDoSistemaNaoEntraNoPedido()
    {
        var sistema = Mensagem.Saida(Empresa, Conversa, AutorMensagem.Sistema, Agora, TipoConteudoMensagem.Texto, "Conversa reaberta");
        var historico = new[] { Cliente("Orçamento pra evento de 50 pessoas"), sistema };

        PedidoDoCliente.Montar(historico).Should().Be("Orçamento pra evento de 50 pessoas");
    }

    [Fact]
    public void EntradasDeMaisDeVinteQuatroHorasNaoEntramNoPedido()
    {
        var antiga = Mensagem.Entrada(Empresa, Conversa, Agora.AddHours(-25), TipoConteudoMensagem.Texto, "Orçamento pra evento de 50 pessoas", Guid.NewGuid().ToString());
        var historico = new[] { antiga, Cliente("sábado?") };

        PedidoDoCliente.Montar(historico).Should().Be("sábado?");
    }

    [Fact]
    public void SoAsDezUltimasEntradasDoClienteEntramNoPedido()
    {
        var historico = Enumerable.Range(1, 12).Select(i => Cliente($"mensagem {i}")).ToList();

        PedidoDoCliente.Montar(historico).Should().Be(string.Join(" ", Enumerable.Range(3, 10).Select(i => $"mensagem {i}")));
    }

    [Theory]
    [InlineData(AutorMensagem.Dona, "Oi, aqui é a equipe.")]
    [InlineData(AutorMensagem.Sistema, GerenciarConversaAtendimentoUseCase.PrefixoLiberacao + "Ana")]
    public void FalaHumanaOuDevolucaoZeraOPedidoAnterior(AutorMensagem autor, string texto)
    {
        var resposta = Mensagem.Saida(Empresa, Conversa, autor, Agora, TipoConteudoMensagem.Texto, texto);
        var historico = new[] { Cliente("Orçamento pra evento de 50 pessoas"), resposta, Cliente("2 lasanhas pra hoje") };

        PedidoDoCliente.Montar(historico).Should().Be("2 lasanhas pra hoje");
    }

    [Fact]
    public void SemMensagemDoClienteDevolveNulo() =>
        PedidoDoCliente.Montar([Agente("Oi! Como posso ajudar?")]).Should().BeNull();
}
