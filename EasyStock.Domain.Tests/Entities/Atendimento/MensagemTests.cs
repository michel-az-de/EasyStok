using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Domain.Exceptions;
using FluentAssertions;

namespace EasyStock.Domain.Tests.Entities.Atendimento;

/// <summary>
/// Testes da entity <see cref="Mensagem"/> (S04, ADR-0050): entrada vem do
/// cliente e ja chegou; saida nasce pendente ate a Meta devolver o <c>wamid</c>
/// e depois so avanca de status (a Meta pode entregar "read" antes de
/// "delivered"; um status menor nunca regride o maior).
/// </summary>
public class MensagemTests
{
    [Fact]
    public void ChaveDoEnvioPreservaLegadoEAceitaLimiteRealSemTrocarAIdentidade()
    {
        var mensagem = Mensagem.Saida(Empresa, Conversa, AutorMensagem.Dona, Em, TipoConteudoMensagem.Texto, "Oi");
        mensagem.RegistrarChaveEnvio(null);
        mensagem.ChaveEnvio.Should().BeNull();
        var chave = new string('a', 120);
        mensagem.RegistrarChaveEnvio(" " + chave + " ");
        mensagem.ChaveEnvio.Should().Be(chave);
        var trocar = () => mensagem.RegistrarChaveEnvio("outra-intencao");
        trocar.Should().Throw<RegraDeDominioVioladaException>();
        mensagem.ChaveEnvio.Should().Be(chave);
    }

    [Fact]
    public void TranscricaoSoFicaEmAudioAparadaEIgnoraVazia()
    {
        var audio = Mensagem.Entrada(Empresa, Conversa, Em, TipoConteudoMensagem.Audio, externoId: "wamid.a");
        audio.RegistrarTranscricao("   ");
        audio.Transcricao.Should().BeNull();
        audio.RegistrarTranscricao("  quero um bolo  ");
        audio.Transcricao.Should().Be("quero um bolo");
        audio.RegistrarTranscricao(new string('x', Mensagem.TextoTamanhoMaximo + 50));
        audio.Transcricao.Should().HaveLength(Mensagem.TextoTamanhoMaximo);

        var texto = Mensagem.Entrada(Empresa, Conversa, Em, TipoConteudoMensagem.Texto, "oi", "wamid.t");
        var registrar = () => texto.RegistrarTranscricao("oi");
        registrar.Should().Throw<RegraDeDominioVioladaException>();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(121)]
    public void ChaveDoEnvioRecusaVaziaOuMaiorQueContrato(int tamanho)
    {
        var mensagem = Mensagem.Saida(Empresa, Conversa, AutorMensagem.Atendente, Em, TipoConteudoMensagem.Texto, "Oi");
        var registrar = () => mensagem.RegistrarChaveEnvio(new string('a', tamanho));
        registrar.Should().Throw<RegraDeDominioVioladaException>();
        mensagem.ChaveEnvio.Should().BeNull();
    }

    private static readonly Guid Empresa = Guid.NewGuid();
    private static readonly Guid Conversa = Guid.NewGuid();
    private static readonly DateTime Em = new(2026, 9, 22, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void NotaInterna_GuardaAutoriaSemMarcarComoEnviada()
    {
        var nota = Mensagem.Saida(Empresa, Conversa, AutorMensagem.Sistema, Em, TipoConteudoMensagem.Texto, "Reaberta");
        var usuario = Guid.NewGuid();
        nota.RegistrarAutorNotaInterna(usuario);
        nota.EnviadaPorUsuarioId.Should().Be(usuario);
        nota.Status.Should().Be(StatusMensagem.Pendente);
        nota.ExternoId.Should().BeNull();
    }

    [Fact]
    public void NotaInterna_NaoAtribuiMensagemExternaAutomaticaOuSemUsuario()
    {
        var nota = Mensagem.Saida(Empresa, Conversa, AutorMensagem.Sistema, Em, TipoConteudoMensagem.Texto, "Reaberta");
        var semUsuario = () => nota.RegistrarAutorNotaInterna(Guid.Empty);
        semUsuario.Should().Throw<RegraDeDominioVioladaException>();
        nota.ConfirmarEnvio("wamid.automatica");
        var externa = () => nota.RegistrarAutorNotaInterna(Guid.NewGuid());
        externa.Should().Throw<RegraDeDominioVioladaException>();
        var entrada = Mensagem.Entrada(Empresa, Conversa, Em, TipoConteudoMensagem.Texto, "Oi");
        var cliente = () => entrada.RegistrarAutorNotaInterna(Guid.NewGuid());
        cliente.Should().Throw<RegraDeDominioVioladaException>();
    }

    // #1397: o anexo pendente fica no banco; falha registra o erro e reagenda até o limite.
    [Fact]
    public void AguardarMidia_GuardaMediaIdEAgendaVarredura()
    {
        var msg = Mensagem.Entrada(Empresa, Conversa, Em, TipoConteudoMensagem.Imagem, externoId: "wamid.m");

        msg.AguardarMidia("media-1", Em);

        msg.MidiaIdExterno.Should().Be("media-1");
        msg.ProximaTentativaMidiaEm.Should().Be(Em + Mensagem.PrazoFilaMidia);
        msg.MidiaFalhou.Should().BeFalse();
    }

    [Fact]
    public void RegistrarFalhaMidia_ReagendaComEsperaCrescenteEDesisteNoLimite()
    {
        var msg = Mensagem.Entrada(Empresa, Conversa, Em, TipoConteudoMensagem.Documento, externoId: "wamid.d");
        msg.AguardarMidia("media-2", Em);

        msg.RegistrarFalhaMidia("timeout", Em);
        msg.TentativasMidia.Should().Be(1);
        msg.ErroMidia.Should().Be("timeout");
        msg.ProximaTentativaMidiaEm.Should().Be(Em + Mensagem.EsperasMidia[0]);
        msg.MidiaFalhou.Should().BeFalse();

        msg.RegistrarFalhaMidia("timeout", Em);
        msg.ProximaTentativaMidiaEm.Should().Be(Em + Mensagem.EsperasMidia[1]);

        msg.RegistrarFalhaMidia("tipo recusado", Em);
        msg.TentativasMidia.Should().Be(Mensagem.MaxTentativasMidia);
        msg.ProximaTentativaMidiaEm.Should().BeNull("falha definitiva não volta para a varredura");
        msg.MidiaFalhou.Should().BeTrue();
        msg.ErroMidia.Should().Be("tipo recusado");
    }

    [Fact]
    public void AnexarMidia_LimpaPendenciaEErro()
    {
        var msg = Mensagem.Entrada(Empresa, Conversa, Em, TipoConteudoMensagem.Imagem, externoId: "wamid.ok");
        msg.AguardarMidia("media-3", Em);
        msg.RegistrarFalhaMidia("timeout", Em);

        msg.AnexarMidia("atendimento/x.jpg", "image/jpeg");

        msg.ProximaTentativaMidiaEm.Should().BeNull();
        msg.ErroMidia.Should().BeNull();
        msg.MidiaFalhou.Should().BeFalse();
    }

    [Fact]
    public void Entrada_TemAutorClienteEStatusEntregue()
    {
        var msg = Mensagem.Entrada(Empresa, Conversa, Em, TipoConteudoMensagem.Texto, "oi, tem lasanha?", externoId: "wamid.1");

        msg.Id.Should().NotBeEmpty();
        msg.Direcao.Should().Be(DirecaoMensagem.Entrada);
        msg.Autor.Should().Be(AutorMensagem.Cliente);
        msg.Status.Should().Be(StatusMensagem.Entregue, "mensagem recebida ja esta entregue a nos");
        msg.Texto.Should().Be("oi, tem lasanha?");
        msg.ExternoId.Should().Be("wamid.1");
        msg.EnviadaEm.Should().Be(Em);
    }

    [Fact]
    public void Saida_ComAutorCliente_Lanca()
    {
        var act = () => Mensagem.Saida(Empresa, Conversa, AutorMensagem.Cliente, Em, TipoConteudoMensagem.Texto, "x");

        act.Should().Throw<RegraDeDominioVioladaException>();
    }

    [Fact]
    public void Saida_NascePendenteEConfirmaEnvioComWamid()
    {
        var msg = Mensagem.Saida(Empresa, Conversa, AutorMensagem.Agente, Em, TipoConteudoMensagem.Texto, "temos sim!");

        msg.Status.Should().Be(StatusMensagem.Pendente);
        msg.ExternoId.Should().BeNull();

        msg.ConfirmarEnvio("wamid.2");

        msg.Status.Should().Be(StatusMensagem.Enviada);
        msg.ExternoId.Should().Be("wamid.2");
    }

    [Fact]
    public void ConfirmarEnvio_EmEntrada_Lanca()
    {
        var msg = Mensagem.Entrada(Empresa, Conversa, Em, TipoConteudoMensagem.Texto, "oi");

        var act = () => msg.ConfirmarEnvio("wamid.3");

        act.Should().Throw<RegraDeDominioVioladaException>();
    }

    [Fact]
    public void StatusDeEntrega_NaoRegrideEFalhouGuardaErro()
    {
        var msg = Mensagem.Saida(Empresa, Conversa, AutorMensagem.Dona, Em, TipoConteudoMensagem.Texto, "saiu para entrega", externoId: "wamid.4");

        msg.AtualizarStatusEntrega(StatusMensagem.Lida);
        msg.AtualizarStatusEntrega(StatusMensagem.Entregue);
        msg.Status.Should().Be(StatusMensagem.Lida, "delivered depois de read nao regride");

        msg.AtualizarStatusEntrega(StatusMensagem.Falhou, erro: "131047 fora da janela");
        msg.Status.Should().Be(StatusMensagem.Falhou);
        msg.Erro.Should().Contain("131047");
    }

    [Fact]
    public void Texto_ObrigatorioParaTipoTextoELimitadoA4096()
    {
        var semTexto = () => Mensagem.Entrada(Empresa, Conversa, Em, TipoConteudoMensagem.Texto, "   ");
        semTexto.Should().Throw<RegraDeDominioVioladaException>();

        var longo = () => Mensagem.Entrada(Empresa, Conversa, Em, TipoConteudoMensagem.Texto, new string('a', Mensagem.TextoTamanhoMaximo + 1));
        longo.Should().Throw<RegraDeDominioVioladaException>();
    }

    [Fact]
    public void Botao_ExigeBotaoIdEMidiaAnexaChaveEMime()
    {
        var semId = () => Mensagem.Entrada(Empresa, Conversa, Em, TipoConteudoMensagem.Botao, "Sim");
        semId.Should().Throw<RegraDeDominioVioladaException>();

        var botao = Mensagem.Entrada(Empresa, Conversa, Em, TipoConteudoMensagem.Botao, "Sim", botaoId: "acao:confirmar_endereco:abc");
        botao.BotaoId.Should().Be("acao:confirmar_endereco:abc");

        var imagem = Mensagem.Entrada(Empresa, Conversa, Em, TipoConteudoMensagem.Imagem, texto: null, externoId: "wamid.5");
        imagem.AnexarMidia("atendimento/e/c/wamid.5.jpg", "image/jpeg");

        imagem.MidiaChave.Should().Be("atendimento/e/c/wamid.5.jpg");
        imagem.MidiaMime.Should().Be("image/jpeg");
    }
}
