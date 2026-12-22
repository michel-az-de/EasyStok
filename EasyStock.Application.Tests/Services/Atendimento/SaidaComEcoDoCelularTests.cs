using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Services.Atendimento;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;

namespace EasyStock.Application.Tests.Services.Atendimento;

public sealed class SaidaComEcoDoCelularTests
{
    private readonly Guid _empresaId = Guid.NewGuid();
    private readonly IConversaRepository _conversas = Substitute.For<IConversaRepository>();

    private Mensagem Saida(AutorMensagem autor, string externoId, string? texto = "Oi", TipoConteudoMensagem tipo = TipoConteudoMensagem.Texto) =>
        Mensagem.Saida(_empresaId, Guid.NewGuid(), autor, DateTime.UtcNow, tipo, texto, externoId);

    [Fact]
    public async Task SemEco_Adiciona()
    {
        var saida = Saida(AutorMensagem.Atendente, "wpp:s:1");

        var gravada = await _conversas.AdicionarAsync(saida, default);

        gravada.Should().BeSameAs(saida);
        await _conversas.Received(1).AddMensagemAsync(saida, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ComEco_CompletaALinhaDoEcoSemIncluirOutra()
    {
        var saida = Saida(AutorMensagem.Atendente, "wpp:s:2");
        saida.RegistrarEnviadaPor(Guid.NewGuid());
        saida.RegistrarChaveEnvio("chave-1");
        var eco = Saida(AutorMensagem.Dona, "wpp:s:2", "Oi do celular");
        eco.AtualizarStatusEntrega(StatusMensagem.Lida);
        var id = eco.Id;
        _conversas.ObterMensagemPorExternoIdAsync(_empresaId, "wpp:s:2", Arg.Any<CancellationToken>()).Returns(eco);

        var gravada = await _conversas.AdicionarAsync(saida, default);

        gravada.Should().BeSameAs(eco);
        await _conversas.DidNotReceiveWithAnyArgs().AddMensagemAsync(default!, default);
        eco.Should().BeEquivalentTo(saida, o => o.Excluding(m => m.Id).Excluding(m => m.Status));
        eco.Id.Should().Be(id, "a tela já recebeu o eco com este id");
        eco.Status.Should().Be(StatusMensagem.Lida, "o status de entrega que o eco já tinha não volta");
    }

    [Fact]
    public async Task ComEcoDeFoto_FicaComOArquivoDoConsole()
    {
        var saida = Saida(AutorMensagem.Atendente, "wpp:s:5", "Segue a foto", TipoConteudoMensagem.Imagem);
        saida.AnexarMidia("atendimento/foto.jpg", "image/jpeg");
        var eco = Saida(AutorMensagem.Dona, "wpp:s:5", null, TipoConteudoMensagem.Outro);
        _conversas.ObterMensagemPorExternoIdAsync(_empresaId, "wpp:s:5", Arg.Any<CancellationToken>()).Returns(eco);

        await _conversas.AdicionarAsync(saida, default);

        eco.Should().BeEquivalentTo(saida, o => o.Excluding(m => m.Id));
    }

    [Fact]
    public void EcoDeOutroEnvio_Recusa()
    {
        var completar = () => Saida(AutorMensagem.Dona, "wpp:s:3").CompletarComEnvioDoConsole(Saida(AutorMensagem.Atendente, "wpp:s:4"));

        completar.Should().Throw<RegraDeDominioVioladaException>();
    }

    [Fact]
    public void EcoDeOutraEmpresa_Recusa()
    {
        var deOutra = Mensagem.Saida(Guid.NewGuid(), Guid.NewGuid(), AutorMensagem.Atendente, DateTime.UtcNow, TipoConteudoMensagem.Texto, "Oi", "wpp:s:6");

        var completar = () => Saida(AutorMensagem.Dona, "wpp:s:6").CompletarComEnvioDoConsole(deOutra);

        completar.Should().Throw<RegraDeDominioVioladaException>();
    }

    [Theory]
    [InlineData(AutorMensagem.Sistema)]
    [InlineData(AutorMensagem.Agente)]
    public async Task EcoAntesDaGravacaoDoEnvioAutomatico_ConversaNaoFicaPresaNemPerdeAEscalada(AutorMensagem autor)
    {
        // #2118 I1 (revisão #3977): o eco chega antes da gravação do envio automático. Caracterização: a conversa segue sem espera,
        // sem usuário assumido e com o motivo da escalada; a gravação só troca o autor da linha do eco.
        var t0 = DateTime.UtcNow.AddMinutes(-10);
        var conversa = Conversa.Abrir(_empresaId, "5511888888888", t0);
        conversa.RegistrarEntrada(t0.AddMinutes(1));
        conversa.Escalar(t0.AddMinutes(2), "Cliente pediu atendente");
        conversa.Assumir(t0.AddMinutes(3));
        conversa.RegistrarSaida(t0.AddMinutes(3)); // o que MontarEco faz com o eco de texto

        var eco = Saida(AutorMensagem.Dona, "wpp:s:7");
        _conversas.ObterMensagemPorExternoIdAsync(_empresaId, "wpp:s:7", Arg.Any<CancellationToken>()).Returns(eco);

        await _conversas.AdicionarAsync(Saida(autor, "wpp:s:7"), default);

        eco.Autor.Should().Be(autor);
        conversa.AguardaResposta.Should().BeFalse();
        conversa.AssumidaPorUsuarioId.Should().BeNull();
        conversa.MotivoEscalada.Should().Be("Cliente pediu atendente");
    }

    [Fact]
    public void EcoSemGravacaoDoEnvio_SegueComoFalaDaDonaESemEspera()
    {
        // Caso humano: a loja respondeu pelo celular e o EasyStok não gravou envio. A linha fica como fala da dona.
        var t0 = DateTime.UtcNow.AddMinutes(-10);
        var conversa = Conversa.Abrir(_empresaId, "5511888888888", t0);
        conversa.RegistrarEntrada(t0.AddMinutes(1));
        conversa.Assumir(t0.AddMinutes(2));
        conversa.RegistrarSaida(t0.AddMinutes(2));

        var eco = Saida(AutorMensagem.Dona, "wpp:s:8");

        eco.Autor.Should().Be(AutorMensagem.Dona);
        conversa.AguardaResposta.Should().BeFalse();
    }
}
