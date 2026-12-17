using EasyStock.Application.Tests.Helpers;
using EasyStock.Application.Ports.Output.Atendimento;
using EasyStock.Application.Ports.Output.Impressao;
using EasyStock.Application.Ports.Output.Pdf;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Application.Ports.Output.Storage;
using EasyStock.Application.Services.Atendimento;
using EasyStock.Application.Services.Notifications.Anexos;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using NSubstitute.ExceptionExtensions;
using StorefrontEntity = EasyStock.Domain.Entities.Storefront.Storefront;

namespace EasyStock.Application.Tests.Services.Atendimento;

/// <summary>#2962 (E3): a cobrança Pix em dois balões, a falha parcial, o fallback sem PDF e o código fora de log e de falha.</summary>
public class CobrancaPixConversaTests
{
    private const string Codigo = "00020126580014BR.GOV.BCB.PIX0136chave-secreta-da-loja5204000053039865802BR6304ABCD";
    private static readonly DateTime Agora = new(2026, 11, 20, 15, 0, 0, DateTimeKind.Utc);

    private sealed class LoggerCapturado : ILogger<CobrancaPixConversa>
    {
        public List<string> Linhas { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Linhas.Add(formatter(state, exception) + exception);
    }

    private sealed class Cenario
    {
        public Guid EmpresaId { get; } = Guid.NewGuid();
        public Pedido Pedido { get; }
        public Conversa Conversa { get; }
        public ICanalMensageria Canal { get; } = Substitute.For<ICanalMensageria>();
        public IUnitOfWork UnitOfWork { get; } = Substitute.For<IUnitOfWork>().SetupExecuteInTransactionSemRetry<bool>();
        public IRenderizadorHtml Renderizador { get; } = Substitute.For<IRenderizadorHtml>();
        public IImpressoDoPedido Impressos { get; } = Substitute.For<IImpressoDoPedido>();
        public IFileStorage Armazenamento { get; } = Substitute.For<IFileStorage>();
        public LoggerCapturado Log { get; } = new();
        public List<Mensagem> Gravadas { get; } = [];
        public List<string> Ordem { get; } = [];
        public CobrancaPixConversa Servico { get; }

        public Cenario(DateTime? ultimaEntrada = null, string? enviarPdf = null, bool comPublicador = true)
        {
            Pedido = Pedido.Criar(EmpresaId, origem: "whatsapp");
            var item = new PedidoItem { Id = Guid.NewGuid(), PedidoId = Pedido.Id, Nome = "Lasanha Bolonhesa", Quantidade = 2, PrecoUnitario = 30m };
            item.RecalcularSubtotal();
            Pedido.Itens.Add(item);
            Pedido.RecalcularTotal();
            Conversa = Conversa.Abrir(EmpresaId, "5511999998888", Agora.AddDays(-3), "Maria");
            Conversa.RegistrarEntrada(ultimaEntrada ?? Agora.AddMinutes(-5));

            Canal.Canal.Returns(CanalConversa.WhatsApp);
            Canal.EnviarTextoAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
                .Returns(ci => { Ordem.Add("texto:" + ci.ArgAt<string>(1)); return "wamid.texto"; });
            Canal.EnviarImagemAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
                .Returns(ci => { Ordem.Add("imagem"); return "wamid.png"; });

            var conversas = Substitute.For<IConversaRepository>();
            conversas.ObterPorIdAsync(EmpresaId, Conversa.Id, Arg.Any<CancellationToken>()).Returns(Conversa);
            conversas.AddMensagemAsync(Arg.Do<Mensagem>(Gravadas.Add), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
            var pedidos = Substitute.For<IPedidoRepository>();
            pedidos.GetByIdWithDetailsAsync(EmpresaId, Pedido.Id).Returns(Pedido);
            var storefronts = Substitute.For<IStorefrontRepository>();
            storefronts.GetByEmpresaAsync(EmpresaId, Arg.Any<CancellationToken>())
                .Returns(StorefrontEntity.Criar(EmpresaId, "loja", "Casa da Baba", 0m));

            Impressos.ObterComPixAsync(EmpresaId, Pedido.Id, Arg.Any<PixPdfDto>(), Arg.Any<CancellationToken>())
                .Returns(new DocumentoHtml("<html></html>", []));
            Renderizador.RenderizarPngAsync(Arg.Any<DocumentoHtml>(), PublicadorImpressoPedido.LarguraPapelMm, Arg.Any<CancellationToken>())
                .Returns(new AnexoGerado([0x89, 0x50, 0x4E, 0x47], "image/png", "png"));
            Armazenamento.UploadAsync(Arg.Any<FileUploadRequest>(), Arg.Any<CancellationToken>())
                .Returns(new StoredFileResult("k", "https://loja.exemplo/privado/k", "image/png", 4));
            Armazenamento.CreatePreSignedDownloadUrlAsync(Arg.Any<string>(), Arg.Any<TimeSpan>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
                .Returns(new Uri("https://loja.exemplo/files/assinado.pdf?sig=1"));

            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["App:BaseUrl"] = "https://loja.exemplo",
                [PublicadorDocumentoPedido.ChaveEnviarPdf] = enviarPdf,
            }).Build();
            var publicador = comPublicador ? new PublicadorImpressoPedido(Impressos, Renderizador, Armazenamento, config) : null;
            Servico = new CobrancaPixConversa(conversas, new ResolvedorCanal([Canal]), UnitOfWork, pedidos, storefronts, config, Log, publicador);
        }

        public CobrancaPixAviso Aviso() => new(EmpresaId, Conversa.Id, Pedido.Id,
            new PixPdfDto(Codigo, 60m, 0m, "CASA DA BABA"), "TEXTO UNICO ANTIGO\n\n" + Codigo);

        public Task<bool> EnviarAsync(Guid? usuario = null) => Servico.EnviarAsync(Aviso(), Agora, usuario);
    }

    [Fact]
    public async Task EnviaDoisBaloesEmOrdem_ImagemComLegendaEDepoisSoOCodigo()
    {
        var c = new Cenario();

        (await c.EnviarAsync()).Should().BeTrue();

        c.Ordem.Should().Equal("imagem", "texto:" + Codigo);
        await c.Canal.Received(1).EnviarImagemAsync("5511999998888", "https://loja.exemplo/privado/k",
            Arg.Is<string?>(l => l!.StartsWith("Pedido ") && l.EndsWith("Pague em até 30 min pelo Pix abaixo") && !l.Contains(Codigo)),
            Arg.Any<CancellationToken>());
        c.Gravadas.Should().HaveCount(2);
        c.Gravadas[0].TipoConteudo.Should().Be(TipoConteudoMensagem.Imagem);
        c.Gravadas[1].TipoConteudo.Should().Be(TipoConteudoMensagem.Texto);
        c.Gravadas[1].Texto.Should().Be(Codigo);
        c.Gravadas.Should().OnlyContain(m => m.Status == StatusMensagem.Enviada);
        await c.UnitOfWork.Received(1).CommitAsync();
    }

    [Fact]
    public async Task ImagemComNomeAleatorioPublico_SemLinkAssinado()
    {
        var c = new Cenario();

        await c.EnviarAsync();

        await c.Armazenamento.Received(1).UploadAsync(
            Arg.Is<FileUploadRequest>(r => r.IsPublic && r.ContentType == "image/png" && r.FileName.EndsWith(".png")), Arg.Any<CancellationToken>());
        await c.Armazenamento.DidNotReceiveWithAnyArgs().CreatePreSignedDownloadUrlAsync(default!, default, default!, default);
    }

    private static bool NomeEGuidD(string arquivo) =>
        Guid.TryParseExact(Path.GetFileNameWithoutExtension(arquivo), "D", out var _);

    [Fact]
    public async Task NomeDoArquivoEGuidFormatoD_SenaoOPublicUploadFileProviderDa404()
    {
        var c = new Cenario();

        await c.EnviarAsync();

        await c.Armazenamento.Received(1).UploadAsync(
            Arg.Is<FileUploadRequest>(r => r.BucketPath.StartsWith("atendimento/") && NomeEGuidD(r.FileName)), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ImagemQueNaoGera_SaiALegendaEmTextoEOCodigoSegue()
    {
        var c = new Cenario();
        c.Renderizador.RenderizarPngAsync(Arg.Any<DocumentoHtml>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Throws(new InvalidOperationException("falhou " + Codigo));

        (await c.EnviarAsync()).Should().BeTrue();

        c.Ordem.Should().HaveCount(2);
        c.Ordem[0].Should().StartWith("texto:Pedido ").And.NotContain(Codigo);
        c.Ordem[1].Should().Be("texto:" + Codigo);
        c.Gravadas[0].TipoConteudo.Should().Be(TipoConteudoMensagem.Texto);
        c.Log.Linhas.Should().NotContain(l => l.Contains(Codigo));
    }

    [Fact]
    public async Task UploadQueFalha_SaiALegendaEmTextoEOCodigoSegue_SemOCodigoNoLog()
    {
        var c = new Cenario();
        c.Armazenamento.UploadAsync(Arg.Any<FileUploadRequest>(), Arg.Any<CancellationToken>())
            .Throws(new HttpRequestException("storage fora " + Codigo));

        (await c.EnviarAsync()).Should().BeTrue();

        c.Ordem.Should().HaveCount(2);
        c.Ordem[0].Should().StartWith("texto:Pedido ").And.NotContain(Codigo);
        c.Ordem[1].Should().Be("texto:" + Codigo);
        c.Gravadas[0].TipoConteudo.Should().Be(TipoConteudoMensagem.Texto);
        c.Log.Linhas.Should().NotContain(l => l.Contains(Codigo));
    }

    [Fact]
    public async Task PedidoQueNaoE_DaEmpresa_SaiALegendaEmTexto()
    {
        var c = new Cenario();
        c.Impressos.ObterComPixAsync(Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<PixPdfDto>(), Arg.Any<CancellationToken>())
            .Returns((DocumentoHtml?)null);

        (await c.EnviarAsync()).Should().BeTrue();

        c.Ordem.Should().HaveCount(2);
        c.Ordem[0].Should().StartWith("texto:Pedido ");
        await c.Canal.DidNotReceive().EnviarImagemAsync(
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task FalhaParcial_BalaoDoCodigoNaoSai_GravaOPrimeiroEAFalhaFixaSemOCodigoENaoRepete()
    {
        var c = new Cenario();
        c.Canal.EnviarTextoAsync(Arg.Any<string>(), Codigo, Arg.Any<CancellationToken>())
            .Throws(new HttpRequestException("Connection refused " + Codigo));

        (await c.EnviarAsync()).Should().BeFalse();

        c.Gravadas.Should().HaveCount(2);
        c.Gravadas[0].Status.Should().Be(StatusMensagem.Enviada);
        var falha = c.Gravadas[1];
        falha.Status.Should().Be(StatusMensagem.Falhou);
        falha.Texto.Should().Be(CobrancaPixConversa.TextoFalhaCodigo).And.NotContain(Codigo);
        falha.Erro.Should().NotContain(Codigo);
        falha.UltimaFalhaEnvio.Should().Be(TipoFalhaEnvio.Permanente);
        falha.ProximoReenvioEm.Should().BeNull();
        await c.Canal.Received(1).EnviarTextoAsync(Arg.Any<string>(), Codigo, Arg.Any<CancellationToken>());
        c.Log.Linhas.Should().NotContain(l => l.Contains(Codigo));
    }

    [Fact]
    public async Task RequisicaoCanceladaDepoisDosDoisEnvios_AindaGravaOsDoisBaloes()
    {
        var c = new Cenario();
        using var cts = new CancellationTokenSource();
        c.Canal.EnviarTextoAsync(Arg.Any<string>(), Codigo, Arg.Any<CancellationToken>())
            .Returns(_ => { cts.Cancel(); return "wamid.codigo"; });

        (await c.Servico.EnviarAsync(c.Aviso(), Agora, null, cts.Token)).Should().BeTrue();

        c.Gravadas.Should().HaveCount(2);
        c.Gravadas.Should().OnlyContain(m => m.Status == StatusMensagem.Enviada);
    }

    [Fact]
    public async Task RequisicaoCanceladaDepoisDoTextoUnico_AindaGravaAMensagem()
    {
        var c = new Cenario(enviarPdf: "false");
        using var cts = new CancellationTokenSource();
        c.Canal.EnviarTextoAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(_ => { cts.Cancel(); return "wamid.texto"; });

        (await c.Servico.EnviarAsync(c.Aviso(), Agora, null, cts.Token)).Should().BeTrue();

        c.Gravadas.Should().ContainSingle().Which.Status.Should().Be(StatusMensagem.Enviada);
    }

    [Fact]
    public async Task RequisicaoCanceladaNaFalhaParcial_AindaGravaOPrimeiroBalaoEAFalha()
    {
        var c = new Cenario();
        using var cts = new CancellationTokenSource();
        c.Canal.EnviarTextoAsync(Arg.Any<string>(), Codigo, Arg.Any<CancellationToken>())
            .Returns<string>(_ => { cts.Cancel(); throw new HttpRequestException("fora"); });

        (await c.Servico.EnviarAsync(c.Aviso(), Agora, null, cts.Token)).Should().BeFalse();

        c.Gravadas.Should().HaveCount(2);
        c.Gravadas[0].Status.Should().Be(StatusMensagem.Enviada);
        c.Gravadas[1].Status.Should().Be(StatusMensagem.Falhou);
    }

    [Fact]
    public async Task RequisicaoCanceladaNoEnvioDoCodigo_GravaOBalao1ESobeOCancelamento()
    {
        var c = new Cenario();
        using var cts = new CancellationTokenSource();
        c.Canal.EnviarTextoAsync(Arg.Any<string>(), Codigo, Arg.Any<CancellationToken>())
            .Returns<string>(_ => { cts.Cancel(); throw new OperationCanceledException(cts.Token); });

        var act = () => c.Servico.EnviarAsync(c.Aviso(), Agora, null, cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        c.Gravadas.Should().ContainSingle().Which.TipoConteudo.Should().Be(TipoConteudoMensagem.Imagem);
    }

    [Fact]
    public async Task PrimeiroBalaoNaoSaiNemEmTexto_SoFicaAFalha_SemEnviarOCodigo()
    {
        var c = new Cenario();
        c.Canal.EnviarImagemAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Throws(new HttpRequestException("x"));
        c.Canal.EnviarTextoAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Throws(new HttpRequestException("x " + Codigo));

        (await c.EnviarAsync()).Should().BeFalse();

        var falha = c.Gravadas.Should().ContainSingle().Subject;
        falha.Texto.Should().Be(CobrancaPixConversa.TextoFalhaResumo).And.NotContain(Codigo);
        falha.UltimaFalhaEnvio.Should().Be(TipoFalhaEnvio.Permanente);
        c.Log.Linhas.Should().NotContain(l => l.Contains(Codigo));
    }

    [Fact]
    public async Task EnviarPdfDesligado_VoltaAoTextoUnicoDeAntes()
    {
        var c = new Cenario(enviarPdf: "false");

        (await c.EnviarAsync()).Should().BeTrue();

        c.Ordem.Should().ContainSingle().Which.Should().StartWith("texto:TEXTO UNICO ANTIGO");
        await c.Canal.DidNotReceive().EnviarImagemAsync(
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
        c.Gravadas.Should().ContainSingle();
    }

    [Fact]
    public async Task SemPublicador_VoltaAoTextoUnico()
    {
        var c = new Cenario(comPublicador: false);

        (await c.EnviarAsync()).Should().BeTrue();

        c.Ordem.Should().ContainSingle().Which.Should().StartWith("texto:TEXTO UNICO ANTIGO");
    }

    [Fact]
    public async Task ForaDaJanela_GravaFalhaFixaSemOCodigoENadaSai()
    {
        var c = new Cenario(ultimaEntrada: Agora.AddHours(-30));

        (await c.EnviarAsync()).Should().BeFalse();

        c.Ordem.Should().BeEmpty();
        var falha = c.Gravadas.Should().ContainSingle().Subject;
        falha.Texto.Should().Be(CobrancaPixConversa.TextoFalhaResumo).And.NotContain(Codigo);
        falha.Status.Should().Be(StatusMensagem.Falhou);
    }

    [Fact]
    public async Task ConversaInexistente_NaoEnviaNada()
    {
        var c = new Cenario();
        var aviso = c.Aviso() with { ConversaId = Guid.NewGuid() };

        (await c.Servico.EnviarAsync(aviso, Agora, null)).Should().BeFalse();

        c.Ordem.Should().BeEmpty();
        c.Gravadas.Should().BeEmpty();
    }

    [Fact]
    public async Task MensagemDisparadaNoConsole_FicaDaDona()
    {
        var c = new Cenario();

        await c.EnviarAsync(Guid.NewGuid());

        c.Gravadas.Should().OnlyContain(m => m.Autor == AutorMensagem.Dona);
    }
}
