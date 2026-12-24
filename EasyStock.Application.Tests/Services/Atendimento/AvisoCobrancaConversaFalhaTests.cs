using EasyStock.Application.Tests.Helpers;
using EasyStock.Application.Ports.Output.Atendimento;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Services.Atendimento;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;
using Microsoft.Extensions.Logging.Abstractions;

namespace EasyStock.Application.Tests.Services.Atendimento;

/// <summary>
/// #1724: o aviso de cobrança que o canal não entregava só virava log. O link reemitido não chegava, o pedido
/// era cancelado 30 minutos depois e ninguém via que o cliente nunca recebeu nada.
/// </summary>
public class AvisoCobrancaConversaFalhaTests
{
    private static readonly DateTime Agora = new(2026, 10, 14, 15, 0, 0, DateTimeKind.Utc);
    private readonly Guid _empresa = Guid.NewGuid();
    private readonly IConversaRepository _conversas = Substitute.For<IConversaRepository>();
    private readonly ICanalMensageria _canal = Substitute.For<ICanalMensageria>();
    private readonly IUnitOfWork _uow = Substitute.For<IUnitOfWork>().SetupExecuteInTransactionSemRetry<bool>();
    private readonly List<Mensagem> _gravadas = [];
    private readonly IOperacaoEventPublisher _eventos = Substitute.For<IOperacaoEventPublisher>();

    private (AvisoCobrancaConversa Aviso, Conversa Conversa) Montar(DateTime ultimaEntrada)
    {
        _canal.Canal.Returns(CanalConversa.WhatsApp);
        var conversa = Conversa.Abrir(_empresa, "5511987654321", ultimaEntrada, "Maria");
        conversa.RegistrarEntrada(ultimaEntrada);
        _conversas.ObterPorIdAsync(_empresa, conversa.Id, Arg.Any<CancellationToken>()).Returns(conversa);
        _conversas.When(r => r.AddMensagemAsync(Arg.Any<Mensagem>(), Arg.Any<CancellationToken>())).Do(ci => _gravadas.Add(ci.Arg<Mensagem>()));
        return (new AvisoCobrancaConversa(_conversas, new ResolvedorCanal([_canal]), _uow, NullLogger<AvisoCobrancaConversa>.Instance, _eventos), conversa);
    }

    /// <summary>#3877: o aviso repassa <c>eventos</c>; sem isso a conversa que o eco deixou vazia (#3838) seguiria na lista do console.</summary>
    [Fact]
    public async Task EcoEmOutraConversaQueFicouVazia_AvisaOConsoleDaEncerrada()
    {
        var (aviso, conversa) = Montar(Agora.AddMinutes(-10));
        _canal.EnviarTextoAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns("wamid.aviso");
        var doEco = Conversa.Abrir(_empresa, "5511987654321", Agora.AddMinutes(-1), "Maria");
        var eco = Mensagem.Saida(_empresa, doEco.Id, AutorMensagem.Dona, Agora, TipoConteudoMensagem.Texto, "Oi", "wamid.aviso");
        _conversas.ObterMensagemPorExternoIdAsync(_empresa, "wamid.aviso", Arg.Any<CancellationToken>()).Returns(eco);
        _conversas.ObterPorIdComLockAsync(_empresa, doEco.Id, Arg.Any<CancellationToken>()).Returns(doEco);
        _conversas.ExisteOutraMensagemAsync(_empresa, doEco.Id, eco.Id, Arg.Any<CancellationToken>()).Returns(false);

        (await aviso.EnviarAsync(_empresa, conversa.Id, AvisoCobrancaConversa.TextoNovoLink("https://mp.test/x"), Agora)).Should().BeTrue();

        doEco.EstaAberta.Should().BeFalse();
        await _eventos.Received(1).PublicarAsync(EventosOperacao.ConversaAtualizada, _empresa,
            Arg.Is<ConversaAtualizadaOperacao>(e => e.ConversaId == doEco.Id), Arg.Any<CancellationToken>());
    }

    /// <summary>#3882: o aviso já saiu; a requisição cancelada antes do commit não pode descartar o registro.</summary>
    [Fact]
    public async Task Requisicao_cancelada_depois_do_envio_ainda_grava_o_aviso()
    {
        var (aviso, conversa) = Montar(Agora.AddMinutes(-10));
        using var cts = new CancellationTokenSource();
        _canal.EnviarTextoAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(_ => { cts.Cancel(); return "wamid.aviso"; });

        (await aviso.EnviarAsync(_empresa, conversa.Id, AvisoCobrancaConversa.TextoNovoLink("https://mp.test/x"), Agora, ct: cts.Token)).Should().BeTrue();

        _gravadas.Should().ContainSingle().Which.Status.Should().Be(StatusMensagem.Enviada);
        await _uow.Received(1).CommitAsync();
    }

    [Fact]
    public async Task Canal_fora_grava_o_aviso_como_mensagem_com_falha()
    {
        var (aviso, conversa) = Montar(Agora.AddMinutes(-10));
        _canal.EnviarTextoAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns<string>(_ => throw new HttpRequestException("429 limite de taxa"));

        var enviado = await aviso.EnviarAsync(_empresa, conversa.Id, AvisoCobrancaConversa.TextoNovoLink("https://mp.test/x"), Agora);

        enviado.Should().BeFalse();
        var falhou = _gravadas.Should().ContainSingle().Subject;
        falhou.Status.Should().Be(StatusMensagem.Falhou);
        falhou.Autor.Should().Be(AutorMensagem.Sistema);
        falhou.Texto.Should().Contain("https://mp.test/x");
        await _uow.Received(1).CommitAsync();
    }

    /// <summary>
    /// #2004 atendimento-08: a mensagem com falha guarda o código estável (o console traduz), não o texto cru do
    /// provedor nem a URL da exceção.
    /// </summary>
    [Fact]
    public async Task Falha_do_canal_grava_o_codigo_estavel_e_nao_o_texto_cru_do_provedor()
    {
        var (aviso, conversa) = Montar(Agora.AddMinutes(-10));
        _canal.EnviarTextoAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns<string>(_ => throw new HttpRequestException("Connection refused (graph.facebook.com:443)"));

        await aviso.EnviarAsync(_empresa, conversa.Id, AvisoCobrancaConversa.TextoNovoLink("https://mp.test/x"), Agora);

        var falhou = _gravadas.Should().ContainSingle().Subject;
        falhou.Erro.Should().Contain("CANAL_SEM_CONEXAO").And.NotContain("graph.facebook.com");
    }

    /// <summary>
    /// #1933 (decisão do Felipe, 21/10): o reenvio automático repetia o aviso sem conferir pedido nem cobrança, e o
    /// "novo link, válido por 30 minutos" saía já vencido. A falha fica em Não entregues para a atendente decidir.
    /// </summary>
    [Fact]
    public async Task Falha_temporaria_nao_agenda_reenvio_automatico()
    {
        var (aviso, conversa) = Montar(Agora.AddMinutes(-10));
        _canal.EnviarTextoAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns<string>(_ => throw new HttpRequestException(HttpRequestError.ConnectionError, "conexão recusada"));

        await aviso.EnviarAsync(_empresa, conversa.Id, AvisoCobrancaConversa.TextoNovoLink("https://mp.test/x"), Agora);

        var falhou = _gravadas.Should().ContainSingle().Subject;
        falhou.UltimaFalhaEnvio.Should().Be(TipoFalhaEnvio.Temporaria);
        falhou.ProximoReenvioEm.Should().BeNull();
        falhou.PodeReenviar.Should().BeTrue("a atendente ainda reenvia pelo botão");
    }

    [Fact]
    public async Task Fora_da_janela_de_24_horas_grava_a_falha_sem_chamar_o_canal()
    {
        var (aviso, conversa) = Montar(Agora.AddHours(-30));

        var enviado = await aviso.EnviarAsync(_empresa, conversa.Id, AvisoCobrancaConversa.TextoPedidoCancelado(Guid.NewGuid()), Agora);

        enviado.Should().BeFalse();
        _gravadas.Should().ContainSingle().Which.Status.Should().Be(StatusMensagem.Falhou);
        await _canal.DidNotReceive().EnviarTextoAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Canal_que_entrega_grava_a_mensagem_enviada()
    {
        var (aviso, conversa) = Montar(Agora.AddMinutes(-10));
        _canal.EnviarTextoAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns("wamid.1");

        (await aviso.EnviarAsync(_empresa, conversa.Id, AvisoCobrancaConversa.TextoPedidoCancelado(Guid.NewGuid()), Agora)).Should().BeTrue();

        _gravadas.Should().ContainSingle().Which.Status.Should().Be(StatusMensagem.Enviada);
    }
}