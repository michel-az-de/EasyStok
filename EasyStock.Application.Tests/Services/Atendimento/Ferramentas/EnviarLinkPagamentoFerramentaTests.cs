using System.Text.Json;
using EasyStock.Application.Ports.Output.Atendimento;
using EasyStock.Application.Ports.Output.Pagamentos;
using EasyStock.Application.Services.Atendimento;
using EasyStock.Application.Services.Atendimento.Ferramentas;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.UseCases.CriarPedido;
using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Application.UseCases.Atendimento.ChatSite;
using EasyStock.Application.Tests.UseCases.Pedidos.Cobranca;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Domain.Sales;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Time.Testing;
using NSubstitute.ExceptionExtensions;

namespace EasyStock.Application.Tests.Services.Atendimento.Ferramentas;

/// <summary>
/// #2544 (S74): o link de pagamento sai por ferramenta própria e só depois de o cliente responder ao resumo do pedido.
/// Serve também para o link vencido.
/// </summary>
public class EnviarLinkPagamentoFerramentaTests
{
    private static readonly DateTime Agora = CobrancaPedidoFixture.Agora;

    private sealed class Cenario
    {
        public CobrancaPedidoFixture Cobranca { get; } = new();
        public Conversa Conversa { get; }
        public List<Mensagem> Mensagens { get; } = [];
        public EasyStock.Application.Services.Atendimento.IEscaladorConversa Escalador { get; } =
            Substitute.For<EasyStock.Application.Services.Atendimento.IEscaladorConversa>();
        private readonly EnviarLinkPagamentoFerramenta _ferramenta;
        public static readonly string TokenComanda = new('a', 43);
        public static readonly string UrlComanda = "https://casadababa.com.br/comanda.html?c=" + TokenComanda;

        public Cenario(CanalConversa canal = CanalConversa.WhatsApp, bool comandaEnviada = false, bool conferencia = false)
        {
            var clienteId = Guid.NewGuid();
            Cobranca.Pedido.ClienteId = conferencia ? null : clienteId;
            Cobranca.Pedido.CriadoEm = Agora.AddMinutes(-10);
            // #3744: o pedido do agente leva a origem do canal da conversa; o da equipe, outra origem.
            Cobranca.Pedido.Origem = EasyStock.Application.UseCases.CriarPedido.OrigemPedido.DoCanal(canal);
            Cobranca.PedidoRepo.GetByIdAsync(Cobranca.EmpresaId, Cobranca.Pedido.Id).Returns(Cobranca.Pedido);
            Conversa = Conversa.Abrir(Cobranca.EmpresaId, "5511999998888", Agora.AddMinutes(-20), "Maria", clienteId, canal);
            if (conferencia)
            {
                // #3651: visitante do site em conferência: o pedido nasceu sem cliente e é o da conversa.
                Conversa = Conversa.Abrir(Cobranca.EmpresaId, "chatsite:abc", Agora.AddMinutes(-20), "Visitante", canal: CanalConversa.ChatSite);
                Conversa.ExigirConferenciaCliente();
                Conversa.DefinirPedidoEmAndamento(Cobranca.Pedido.Id);
            }
            Cobranca.ConversaRepo.ListarMensagensDepoisAsync(Cobranca.EmpresaId, Conversa.Id, Arg.Any<DateTime?>(),
                    Arg.Any<int>(), Arg.Any<CancellationToken>())
                .Returns(_ => (IReadOnlyList<Mensagem>)Mensagens.ToList());
            LinkCardapioConversaService? links = null;
            if (comandaEnviada)
            {
                var repo = Substitute.For<ILinkCardapioConversaRepository>();
                var link = LinkCardapioConversa.Gerar(Cobranca.EmpresaId, Conversa.Id, AcessoChatSite.HashDoToken(TokenComanda), Agora.AddMinutes(-15));
                repo.ListarDaConversaAsync(Cobranca.EmpresaId, Conversa.Id, Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
                    .Returns([link]);
                links = new LinkCardapioConversaService(repo, null!);
                Mensagens.Add(Mensagem.Saida(Cobranca.EmpresaId, Conversa.Id, AutorMensagem.Agente, Agora.AddMinutes(-15),
                    TipoConteudoMensagem.Texto, $"Sua comanda: {UrlComanda}", CanalChatSite.PrefixoIdExterno + "x"));
            }
            _ferramenta = new EnviarLinkPagamentoFerramenta(Cobranca.PedidoRepo, Cobranca.Gerar(), Cobranca.ConversaRepo, Escalador, links);
        }

        public void ResumoEnviado(bool clienteRespondeu)
        {
            ResumoSeguidoDe(clienteRespondeu ? ["ok, pode mandar"] : []);
        }

        // As respostas do cliente entram em ordem cronológica, depois do resumo.
        public void ResumoSeguidoDe(params string[] respostasDoCliente)
        {
            AdicionarResumo();
            for (var i = 0; i < respostasDoCliente.Length; i++)
                Mensagens.Add(Mensagem.Entrada(Cobranca.EmpresaId, Conversa.Id, Agora.AddSeconds(-60 + i * 10),
                    TipoConteudoMensagem.Texto, respostasDoCliente[i], $"wamid.resposta{i}"));
        }

        // #3449: o ok pode vir em áudio; o texto que vale é a transcrição.
        public void ResumoSeguidoDeAudio(string transcricao)
        {
            AdicionarResumo();
            var audio = Mensagem.Entrada(Cobranca.EmpresaId, Conversa.Id, Agora.AddSeconds(-60),
                TipoConteudoMensagem.Audio, externoId: "wamid.audio");
            audio.RegistrarTranscricao(transcricao);
            Mensagens.Add(audio);
        }

        private void AdicionarResumo() =>
            Mensagens.Add(Mensagem.Saida(Cobranca.EmpresaId, Conversa.Id, AutorMensagem.Agente, Agora.AddMinutes(-5),
                TipoConteudoMensagem.Imagem, ResumoPedidoAtendimento.Legenda(Cobranca.Pedido.Id), "wamid.resumo"));

        /// <summary>A janela real do repositório: só o que chegou depois do cursor (EnviadaEm &gt; cursor).</summary>
        public void JanelaDoRepositorio() =>
            Cobranca.ConversaRepo.ListarMensagensDepoisAsync(Cobranca.EmpresaId, Conversa.Id, Arg.Any<DateTime?>(),
                    Arg.Any<int>(), Arg.Any<CancellationToken>())
                .Returns(ci => (IReadOnlyList<Mensagem>)Mensagens
                    .Where(m => ci.ArgAt<DateTime?>(2) is not { } cursor || m.EnviadaEm > cursor).ToList());

        /// <summary>O resumo sai pelo código (EnvioResumoPedido, canal do site) no instante <paramref name="em"/>.</summary>
        public async Task EnviarResumoPeloCodigoEm(DateTime em)
        {
            Cobranca.ConversaRepo.AddMensagemAsync(Arg.Do<Mensagem>(Mensagens.Add), Arg.Any<CancellationToken>())
                .Returns(Task.CompletedTask);
            var envio = new EnvioResumoPedido(Cobranca.PedidoRepo, Substitute.For<IStorefrontRepository>(), Cobranca.ConversaRepo,
                Substitute.For<IWhatsAppCloudClient>(), new ConfigurationBuilder().Build(), relogio: new FakeTimeProvider(em));
            await envio.EnviarAsync(new ContextoTurnoAgente(Cobranca.EmpresaId, Conversa, Agora), Cobranca.Pedido, default);
        }

        public void EntradaDoCliente(DateTime em, string texto) =>
            Mensagens.Add(Mensagem.Entrada(Cobranca.EmpresaId, Conversa.Id, em, TipoConteudoMensagem.Texto, texto, "wamid." + em.Ticks));

        public ContextoTurnoAgente Contexto { get; private set; } = null!;

        public async Task<JsonElement> ExecutarComEntradaAsync(object entrada)
        {
            Contexto = new ContextoTurnoAgente(Cobranca.EmpresaId, Conversa, Agora);
            var resultado = await _ferramenta.ExecutarAsync(Contexto, JsonSerializer.SerializeToElement(entrada));
            return JsonDocument.Parse(resultado).RootElement.Clone();
        }

        public async Task<JsonElement> ExecutarAsync(Guid? pedidoId = null)
        {
            Contexto = new ContextoTurnoAgente(Cobranca.EmpresaId, Conversa, Agora);
            var resultado = await _ferramenta.ExecutarAsync(Contexto,
                JsonSerializer.SerializeToElement(new { pedidoId = pedidoId ?? Cobranca.Pedido.Id }));
            return JsonDocument.Parse(resultado).RootElement.Clone();
        }
    }

    [Fact]
    public async Task PedidoCriadoPelaEquipe_NaoMandaLink_EscalaParaAEquipe()
    {
        var c = new Cenario();
        c.ResumoEnviado(clienteRespondeu: true);
        c.Cobranca.Pedido.Origem = "mobile";

        var resultado = await c.ExecutarAsync();

        resultado.GetProperty("motivo").GetString().Should().Be("pedido_da_equipe");
        await c.Escalador.Received(1).EscalarAsync(c.Cobranca.EmpresaId, c.Conversa, Arg.Any<string>(),
            Arg.Any<DateTime>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("mobile-import")]
    [InlineData("mobile")]
    public async Task PedidoDaEquipeComOutraOrigem_NaoMandaLink(string origem)
    {
        var c = new Cenario();
        c.ResumoEnviado(clienteRespondeu: true);
        c.Cobranca.Pedido.Origem = origem;

        var resultado = await c.ExecutarAsync();

        resultado.GetProperty("motivo").GetString().Should().Be("pedido_da_equipe");
        await c.Escalador.Received(1).EscalarAsync(c.Cobranca.EmpresaId, c.Conversa, Arg.Any<string>(),
            Arg.Any<DateTime>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(OrigemPedido.Storefront)]
    [InlineData(OrigemPedido.StorefrontGuest)]
    public async Task PedidoDoSiteNoWhatsApp_RecebeOLinkSemEscalar(string origem)
    {
        var c = new Cenario(CanalConversa.WhatsApp);
        c.ResumoEnviado(clienteRespondeu: true);
        c.Cobranca.Pedido.Origem = origem;

        var resultado = await c.ExecutarAsync();

        resultado.GetProperty("linkGerado").GetBoolean().Should().BeTrue();
        await c.Escalador.DidNotReceive().EscalarAsync(Arg.Any<Guid>(), Arg.Any<Conversa>(), Arg.Any<string>(),
            Arg.Any<DateTime>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SemResumo_PedeOResumoAntesDoLink()
    {
        var c = new Cenario();

        var resultado = await c.ExecutarAsync();

        resultado.GetProperty("motivo").GetString().Should().Be("resumo_nao_enviado");
        resultado.GetProperty("orientacao").GetString().Should().Contain("enviar_resumo_pedido");
        c.Cobranca.Preferencias.Should().BeEmpty();
        c.Contexto.RespostaVerificada.Should().BeNull();
    }

    [Fact]
    public async Task ResumoSemOkDoCliente_PedeConfirmacao()
    {
        var c = new Cenario();
        c.ResumoEnviado(clienteRespondeu: false);

        var resultado = await c.ExecutarAsync();

        resultado.GetProperty("motivo").GetString().Should().Be("aguardando_ok");
        c.Cobranca.Preferencias.Should().BeEmpty();
    }

    [Fact]
    public async Task ResumoSeguidoDeOi_ContinuaAguardandoOk()
    {
        var c = new Cenario();
        c.ResumoSeguidoDe("oi");

        var resultado = await c.ExecutarAsync();

        resultado.GetProperty("motivo").GetString().Should().Be("aguardando_ok");
        c.Cobranca.Preferencias.Should().BeEmpty();
    }

    [Fact]
    public async Task ResumoSeguidoDeNao_NaoGeraLink()
    {
        var c = new Cenario();
        c.ResumoSeguidoDe("não");

        var resultado = await c.ExecutarAsync();

        resultado.GetProperty("motivo").GetString().Should().Be("aguardando_ok");
        c.Cobranca.Preferencias.Should().BeEmpty();
        c.Contexto.RespostaVerificada.Should().BeNull();
    }

    [Fact]
    public async Task ResumoSeguidoDeOkEPix_GeraOLink()
    {
        // Roteiro da etapa Pagar: o modelo pergunta a forma de pagamento depois do ok, e o cliente responde "Pix".
        var c = new Cenario();
        c.ResumoSeguidoDe("ok", "Pix");

        var resultado = await c.ExecutarAsync();

        resultado.GetProperty("linkGerado").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task ResumoSeguidoDeOkEObrigada_GeraOLink()
    {
        var c = new Cenario();
        c.ResumoSeguidoDe("ok", "obrigada");

        var resultado = await c.ExecutarAsync();

        resultado.GetProperty("linkGerado").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task ResumoSeguidoDeOkEDepoisTroca_ContinuaAguardandoOk()
    {
        var c = new Cenario();
        c.ResumoSeguidoDe("ok", "troca a lasanha");

        var resultado = await c.ExecutarAsync();

        resultado.GetProperty("motivo").GetString().Should().Be("aguardando_ok");
        c.Cobranca.Preferencias.Should().BeEmpty();
    }

    [Fact]
    public async Task ResumoSeguidoDeOkPorAudio_GeraOLink()
    {
        var c = new Cenario();
        c.ResumoSeguidoDeAudio("sim, pode mandar");

        var resultado = await c.ExecutarAsync();

        resultado.GetProperty("linkGerado").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task ResumoSemOk_OrientaPerguntarDireto()
    {
        var c = new Cenario();
        c.ResumoSeguidoDe("oi");

        var resultado = await c.ExecutarAsync();

        resultado.GetProperty("orientacao").GetString()
            .Should().Be("O cliente ainda não confirmou o resumo de forma clara. Pergunte direto: posso mandar o link de pagamento?");
    }

    [Fact]
    public async Task ResumoOkDepoisMudanca_OrientaNovoResumo()
    {
        var c = new Cenario();
        c.ResumoSeguidoDe("ok", "troca a lasanha");

        var resultado = await c.ExecutarAsync();

        resultado.GetProperty("orientacao").GetString()
            .Should().Be("O cliente pediu mudança depois do resumo. Ajuste o pedido e mande um resumo novo antes do link.");
    }

    [Fact]
    public async Task OkTrocaSim_ContinuaAguardandoOkAteNovoResumo()
    {
        var c = new Cenario();
        c.ResumoSeguidoDe("ok", "troca a lasanha", "sim");

        var resultado = await c.ExecutarAsync();

        resultado.GetProperty("motivo").GetString().Should().Be("aguardando_ok");
        c.Cobranca.Preferencias.Should().BeEmpty();
    }

    [Fact]
    public async Task ResumoSeguidoSoDeNaoEObrigada_ContinuaAguardandoOk()
    {
        var c = new Cenario();
        c.ResumoSeguidoDe("não", "obrigada");

        var resultado = await c.ExecutarAsync();

        resultado.GetProperty("motivo").GetString().Should().Be("aguardando_ok");
        c.Cobranca.Preferencias.Should().BeEmpty();
    }

    [Fact]
    public async Task ResumoComOk_GeraOLinkEMandaComoResposta()
    {
        var c = new Cenario();
        c.ResumoEnviado(clienteRespondeu: true);

        var resultado = await c.ExecutarAsync();

        resultado.GetProperty("linkGerado").GetBoolean().Should().BeTrue();
        c.Cobranca.Cobrancas.Should().ContainSingle().Which.ConversaId.Should().Be(c.Conversa.Id);
        c.Contexto.RespostaVerificada.Should().Contain("https://mp.test/pref-1").And.Contain("R$ 25,00").And.Contain("Pix");
    }

    [Fact]
    public async Task LlmLento_PedidoNascidoDepoisDoInicioDoTurno_OResumoDoCodigoFicaNaJanelaEOOkLibera()
    {
        // Pedido criado 5 s depois do início do turno (LLM lento). O resumo grava a hora real do envio, não a do turno.
        var c = new Cenario(CanalConversa.ChatSite);
        c.Cobranca.Pedido.CriadoEm = Agora.AddSeconds(5);
        c.JanelaDoRepositorio();
        await c.EnviarResumoPeloCodigoEm(Agora.AddSeconds(6));
        c.EntradaDoCliente(Agora.AddSeconds(7), "ok, pode mandar");

        var resultado = await c.ExecutarAsync();

        resultado.GetProperty("linkGerado").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task EntradaDoClienteDuranteOTurno_NaoContaComoOkDoResumo()
    {
        // O cliente escreveu enquanto o turno rodava, antes de ver o resumo: não é o ok dele.
        var c = new Cenario(CanalConversa.ChatSite);
        c.Cobranca.Pedido.CriadoEm = Agora;
        c.JanelaDoRepositorio();
        c.EntradaDoCliente(Agora.AddSeconds(3), "quero lasanha");
        await c.EnviarResumoPeloCodigoEm(Agora.AddSeconds(6));

        var resultado = await c.ExecutarAsync();

        resultado.GetProperty("motivo").GetString().Should().Be("aguardando_ok");
        c.Cobranca.Preferencias.Should().BeEmpty();
    }

    [Fact]
    public async Task NoChatDoSite_ComComandaEnviada_Manda_AUrlDaComandaEmVezDoLinkCru()
    {
        var c = new Cenario(CanalConversa.ChatSite, comandaEnviada: true);
        c.ResumoEnviado(clienteRespondeu: true);

        var resultado = await c.ExecutarAsync();

        resultado.GetProperty("linkGerado").GetBoolean().Should().BeTrue();
        c.Contexto.RespostaVerificada.Should().Contain(Cenario.UrlComanda).And.NotContain("mp.test").And.Contain("R$ 25,00");
    }

    [Fact]
    public async Task NoChatDoSite_SemComandaEnviada_MantemOLinkDoMercadoPago()
    {
        var c = new Cenario(CanalConversa.ChatSite);
        c.ResumoEnviado(clienteRespondeu: true);

        await c.ExecutarAsync();

        c.Contexto.RespostaVerificada.Should().Contain("https://mp.test/pref-1");
    }

    [Fact]
    public async Task ResumoComOk_AceitaPedidoIdNovaGrafia()
    {
        var c = new Cenario();
        c.ResumoEnviado(clienteRespondeu: true);

        var resultado = await c.ExecutarComEntradaAsync(new { pedido_id = c.Cobranca.Pedido.Id });

        resultado.GetProperty("linkGerado").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task EncomendaComSinal_NaoChamaOSinalDeTotal()
    {
        // #2544: com 2 dias ou mais de antecedência o link cobra 50%; chamar R$ 12,50 de "Total" engana o cliente.
        var c = new Cenario();
        c.Cobranca.Pedido.AgendadoParaEm = Agora.AddDays(5);
        c.ResumoEnviado(clienteRespondeu: true);

        await c.ExecutarAsync();

        c.Contexto.RespostaVerificada.Should().Contain("Total do pedido: R$ 25,00").And.Contain("sinal de R$ 12,50")
            .And.NotContain("Total: R$ 12,50");
    }

    [Fact]
    public async Task LinkVencido_GeraOutro()
    {
        var c = new Cenario();
        c.ResumoEnviado(clienteRespondeu: true);
        c.Cobranca.AdicionarOnline(conversaId: c.Conversa.Id);
        c.Cobranca.Relogio.Agora = Agora.AddMinutes(31);

        await c.ExecutarAsync();

        c.Contexto.RespostaVerificada.Should().Contain("https://mp.test/pref-1").And.NotContain("pref-antiga");
    }

    [Fact]
    public async Task PedidoPago_NaoGeraLink()
    {
        var c = new Cenario();
        c.ResumoEnviado(clienteRespondeu: true);
        c.Cobranca.AdicionarPagamento("pref-antiga", 25m);

        var resultado = await c.ExecutarAsync();

        resultado.GetProperty("motivo").GetString().Should().Be("pedido_ja_pago");
        c.Cobranca.Preferencias.Should().BeEmpty();
        c.Contexto.RespostaVerificada.Should().BeNull();
    }

    [Fact]
    public async Task MercadoPagoFora_NaoInventaLinkEOrientaTentarDeNovo()
    {
        // #1301, agora no link (#2544): o provedor caído não vira link nem resposta pronta.
        var c = new Cenario();
        c.ResumoEnviado(clienteRespondeu: true);
        c.Cobranca.MpClient.CriarPreferenceAsync(Arg.Any<CriarPreferenceCommand>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new HttpRequestException("500"));

        var resultado = await c.ExecutarAsync();

        resultado.GetProperty("motivo").GetString().Should().Be("pagamento_indisponivel");
        c.Cobranca.Cobrancas.Should().BeEmpty();
        c.Contexto.RespostaVerificada.Should().BeNull();
    }

    [Fact]
    public async Task PedidoCancelado_OrientaMontarDeNovo()
    {
        var c = new Cenario();
        c.ResumoEnviado(clienteRespondeu: true);
        c.Cobranca.Pedido.Status = StatusPedidoMapper.Cancelado;

        var resultado = await c.ExecutarAsync();

        resultado.GetProperty("motivo").GetString().Should().Be("pedido_finalizado");
        c.Cobranca.Preferencias.Should().BeEmpty();
    }

    [Fact]
    public async Task PedidoDeOutroCliente_NaoEncontrado()
    {
        var c = new Cenario();
        c.Cobranca.Pedido.ClienteId = Guid.NewGuid();
        c.ResumoEnviado(clienteRespondeu: true);

        var resultado = await c.ExecutarAsync();

        resultado.GetProperty("motivo").GetString().Should().Be("pedido_nao_encontrado");
        c.Cobranca.Preferencias.Should().BeEmpty();
    }

    [Fact]
    public async Task Conferencia_PedidoSemClienteEmAndamento_GeraOLink()
    {
        var c = new Cenario(CanalConversa.ChatSite, conferencia: true);
        c.ResumoEnviado(clienteRespondeu: true);

        var resultado = await c.ExecutarAsync();

        resultado.GetProperty("linkGerado").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task Conferencia_PedidoSemClienteQueNaoEOEmAndamento_NaoEncontrado()
    {
        var c = new Cenario(CanalConversa.ChatSite, conferencia: true);
        c.Conversa.DefinirPedidoEmAndamento(Guid.NewGuid());
        c.ResumoEnviado(clienteRespondeu: true);

        var resultado = await c.ExecutarAsync();

        resultado.GetProperty("motivo").GetString().Should().Be("pedido_nao_encontrado");
        c.Cobranca.Preferencias.Should().BeEmpty();
    }

    [Fact]
    public async Task Conferencia_PedidoDeClienteDoCadastro_NaoEncontrado()
    {
        var c = new Cenario(CanalConversa.ChatSite, conferencia: true);
        c.Cobranca.Pedido.ClienteId = Guid.NewGuid();
        c.ResumoEnviado(clienteRespondeu: true);

        var resultado = await c.ExecutarAsync();

        resultado.GetProperty("motivo").GetString().Should().Be("pedido_nao_encontrado");
        c.Cobranca.Preferencias.Should().BeEmpty();
    }
}
