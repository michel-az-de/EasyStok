using System.Reflection;
using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Atendimento;
using EasyStock.Application.Ports.Output.Impressao;
using EasyStock.Application.Ports.Output.Pdf;
using EasyStock.Application.Ports.Output.Persistence.Pagamentos;
using EasyStock.Application.Services.Notifications.Anexos;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Application.Ports.Output.Storage;
using EasyStock.Application.Services.Atendimento;
using EasyStock.Application.Services.Pedidos;
using EasyStock.Application.UseCases.Atendimento;
using EasyStock.Application.UseCases.Atendimento.Avisos;
using EasyStock.Application.UseCases.Atendimento.Inbox;
using EasyStock.Application.UseCases.Atendimento.Programadas;
using EasyStock.Application.UseCases.Atendimento.Reenvio;
using EasyStock.Application.UseCases.Atendimento.Webhook;
using EasyStock.Application.UseCases.FeatureFlags;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Domain.Sales;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Infra.Postgre.Repositories;
using EasyStock.Infra.Postgre.Repositories.Atendimento;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using StorefrontEntity = EasyStock.Domain.Entities.Storefront.Storefront;

namespace EasyStock.Infra.Postgre.IntegrationTests.Repositories;

/// <summary>
/// #3815: o canal devolve o eco de cada envio pelo webhook, e ele pode chegar antes de o envio do sistema ser gravado. O
/// canal substituto grava o eco (como o webhook: autor da dona, mesmo id) antes de devolver o id ao envio. Em Postgres
/// real, porque quem decide é o índice único <c>(EmpresaId, ExternoId)</c>.
/// </summary>
public class EcoDosEnviosDoSistemaIntegrationTests(PostgreSqlDatabaseFixture fixture) : IClassFixture<PostgreSqlDatabaseFixture>
{
    private const string Contato = "5511999995151";

    private sealed record Cenario(Guid Empresa, Guid ConversaId, Guid ClienteId);

    private EasyStockDbContext Contexto(Guid empresa)
    {
        var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(empresa);
        return db;
    }

    private async Task<Cenario> SemearAsync(DateTime? ultimaEntrada = null, bool encerrada = false)
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason);
        var empresa = Empresa.Criar("Eco dos envios", Guid.NewGuid().ToString("N")[..14]);
        await using var db = Contexto(empresa.Id);
        var cliente = new Cliente { Id = Guid.NewGuid(), EmpresaId = empresa.Id, Nome = "Maria", Telefone = "11999995151", Ativo = true };
        var conversa = Conversa.Abrir(empresa.Id, Contato, DateTime.UtcNow.AddDays(-3), "Maria", cliente.Id);
        conversa.RegistrarEntrada(ultimaEntrada ?? DateTime.UtcNow.AddMinutes(-5));
        if (encerrada) conversa.Encerrar(DateTime.UtcNow.AddMinutes(-1));
        db.Empresas.Add(empresa);
        db.Clientes.Add(cliente);
        db.AtendimentoConversas.Add(conversa);
        await db.SaveChangesAsync();
        return new(empresa.Id, conversa.Id, cliente.Id);
    }

    /// <summary>Cada envio grava o eco antes de devolver o id; <paramref name="conversaDoEco"/> é onde o webhook o grava.</summary>
    private ICanalMensageria CanalComEco(Cenario c, List<string> wamids, Guid? conversaDoEco = null,
        StatusMensagem statusDoEco = StatusMensagem.Enviada)
    {
        var canal = Substitute.For<ICanalMensageria>();
        canal.Canal.Returns(CanalConversa.WhatsApp);
        canal.EnviarTextoAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ci => EcoAsync(c, wamids, ci.ArgAt<string>(1), conversaDoEco, statusDoEco));
        canal.EnviarImagemAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(ci => EcoAsync(c, wamids, ci.ArgAt<string?>(2) ?? "[imagem]", conversaDoEco, statusDoEco));
        canal.EnviarDocumentoAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(ci => EcoAsync(c, wamids, ci.ArgAt<string?>(3) ?? "[documento]", conversaDoEco, statusDoEco));
        canal.EnviarModeloAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns(ci => EcoAsync(c, wamids, "[modelo]", conversaDoEco, statusDoEco));
        return canal;
    }

    private async Task<string> EcoAsync(Cenario c, List<string> wamids, string texto, Guid? conversaDoEco, StatusMensagem status)
    {
        var wamid = "wpp:sessao:" + Guid.NewGuid().ToString("N");
        wamids.Add(wamid);
        await using var db = Contexto(c.Empresa);
        var eco = Mensagem.Saida(c.Empresa, conversaDoEco ?? c.ConversaId, AutorMensagem.Dona, DateTime.UtcNow,
            TipoConteudoMensagem.Texto, texto, wamid);
        if (status > StatusMensagem.Enviada) eco.AtualizarStatusEntrega(status);
        db.AtendimentoMensagens.Add(eco);
        await db.SaveChangesAsync();
        return wamid;
    }

    private async Task<List<Mensagem>> LinhasAsync(Cenario c, Guid? conversaId = null)
    {
        await using var db = Contexto(c.Empresa);
        return await db.AtendimentoMensagens.AsNoTracking()
            .Where(m => m.ConversaId == (conversaId ?? c.ConversaId)).OrderBy(m => m.EnviadaEm).ToListAsync();
    }

    // ---------- Aviso de cobrança ----------

    [SkippableFact]
    public async Task Aviso_EcoAntesDaGravacao_FicaUmaLinhaDoSistemaEOAvisoSegueEnviado()
    {
        var c = await SemearAsync();
        var wamids = new List<string>();
        await using var db = Contexto(c.Empresa);
        var aviso = new AvisoCobrancaConversa(new ConversaRepository(db), new ResolvedorCanal([CanalComEco(c, wamids)]), db,
            NullLogger<AvisoCobrancaConversa>.Instance);

        var enviado = await aviso.EnviarAsync(c.Empresa, c.ConversaId, AvisoCobrancaConversa.TextoNovoLink("https://pague.exemplo/1"), DateTime.UtcNow);

        enviado.Should().BeTrue("quem enviou não vê falha num envio que saiu");
        var linha = (await LinhasAsync(c)).Should().ContainSingle().Subject;
        linha.ExternoId.Should().Be(wamids.Single());
        linha.Autor.Should().Be(AutorMensagem.Sistema, "o eco é da dona; o aviso é do sistema");
    }

    // ---------- Cobrança Pix ----------

    private CobrancaPixConversa Pix(EasyStockDbContext db, Cenario c, ICanalMensageria canal, bool balaoes, out Pedido pedido,
        IOperacaoEventPublisher? eventos = null)
    {
        pedido = Pedido.Criar(c.Empresa, origem: "whatsapp");
        var item = new PedidoItem { Id = Guid.NewGuid(), PedidoId = pedido.Id, Nome = "Lasanha Bolonhesa", Quantidade = 2, PrecoUnitario = 30m };
        item.RecalcularSubtotal();
        pedido.Itens.Add(item);
        pedido.RecalcularTotal();
        var pedidos = Substitute.For<IPedidoRepository>();
        var visto = pedido;
        pedidos.GetByIdWithDetailsAsync(c.Empresa, visto.Id).Returns(visto);
        var storefronts = Substitute.For<IStorefrontRepository>();
        storefronts.GetByEmpresaAsync(c.Empresa, Arg.Any<CancellationToken>())
            .Returns(StorefrontEntity.Criar(c.Empresa, "loja", "Casa da Baba", 0m));
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["App:BaseUrl"] = "https://loja.exemplo",
            [PublicadorDocumentoPedido.ChaveEnviarPdf] = balaoes ? null : "false",
        }).Build();
        PublicadorImpressoPedido? publicador = null;
        if (balaoes)
        {
            var impressos = Substitute.For<IImpressoDoPedido>();
            impressos.ObterComPixAsync(c.Empresa, visto.Id, Arg.Any<PixPdfDto>(), Arg.Any<CancellationToken>())
                .Returns(new DocumentoHtml("<html></html>", []));
            var renderizador = Substitute.For<IRenderizadorHtml>();
            renderizador.RenderizarPngAsync(Arg.Any<DocumentoHtml>(), PublicadorImpressoPedido.LarguraPapelMm, Arg.Any<CancellationToken>())
                .Returns(new AnexoGerado([0x89, 0x50, 0x4E, 0x47], "image/png", "png"));
            var armazenamento = Substitute.For<IFileStorage>();
            armazenamento.UploadAsync(Arg.Any<FileUploadRequest>(), Arg.Any<CancellationToken>())
                .Returns(new StoredFileResult("k", "https://loja.exemplo/privado/k", "image/png", 4));
            armazenamento.CreatePreSignedDownloadUrlAsync(Arg.Any<string>(), Arg.Any<TimeSpan>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
                .Returns(new Uri("https://loja.exemplo/files/assinado.png?sig=1"));
            publicador = new PublicadorImpressoPedido(impressos, renderizador, armazenamento, config);
        }
        return new CobrancaPixConversa(new ConversaRepository(db), new ResolvedorCanal([canal]), db, pedidos, storefronts, config,
            NullLogger<CobrancaPixConversa>.Instance, publicador, eventos);
    }

    private static CobrancaPixAviso AvisoPix(Cenario c, Pedido pedido) =>
        new(c.Empresa, c.ConversaId, pedido.Id, new PixPdfDto("00020126PIXCODIGO", 60m, 0m, "CASA DA BABA"), "TEXTO UNICO\n\n00020126PIXCODIGO");

    [SkippableFact]
    public async Task CobrancaPix_TextoUnico_EcoAntesDaGravacao_FicaUmaLinhaDoSistema()
    {
        var c = await SemearAsync();
        var wamids = new List<string>();
        await using var db = Contexto(c.Empresa);
        var pix = Pix(db, c, CanalComEco(c, wamids), balaoes: false, out var pedido);

        var enviado = await pix.EnviarAsync(AvisoPix(c, pedido), DateTime.UtcNow, null);

        enviado.Should().BeTrue();
        var linha = (await LinhasAsync(c)).Should().ContainSingle().Subject;
        linha.ExternoId.Should().Be(wamids.Single());
        linha.Autor.Should().Be(AutorMensagem.Sistema);
    }

    [SkippableFact]
    public async Task CobrancaPix_DoisBaloes_EcosAntesDaGravacao_FicamDuasLinhasDoSistema()
    {
        var c = await SemearAsync();
        var wamids = new List<string>();
        await using var db = Contexto(c.Empresa);
        var pix = Pix(db, c, CanalComEco(c, wamids), balaoes: true, out var pedido);

        var enviado = await pix.EnviarAsync(AvisoPix(c, pedido), DateTime.UtcNow, null);

        enviado.Should().BeTrue();
        wamids.Should().HaveCount(2);
        var linhas = await LinhasAsync(c);
        linhas.Select(l => l.ExternoId).Should().BeEquivalentTo(wamids, "um registro por balão, nenhum perdido");
        linhas.Should().OnlyContain(l => l.Autor == AutorMensagem.Sistema && l.Status != StatusMensagem.Falhou);
    }

    [SkippableFact]
    public async Task CobrancaPix_SegundoBalaoFalha_GravaOPrimeiroComOEcoEAFalhaDoSegundo()
    {
        var c = await SemearAsync();
        var wamids = new List<string>();
        var canal = CanalComEco(c, wamids);
        // O balão 1 é a imagem (com eco); o código vai em texto e o canal o recusa.
        canal.EnviarTextoAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns<string>(_ => throw new HttpRequestException("recusado"));
        await using var db = Contexto(c.Empresa);
        var pix = Pix(db, c, canal, balaoes: true, out var pedido);

        var enviado = await pix.EnviarAsync(AvisoPix(c, pedido), DateTime.UtcNow, null);

        enviado.Should().BeFalse();
        var linhas = await LinhasAsync(c);
        linhas.Should().HaveCount(2);
        var primeiro = linhas.Single(l => l.ExternoId == wamids.Single());
        primeiro.Autor.Should().Be(AutorMensagem.Sistema, "o balão que saiu fica gravado como do sistema, não do celular");
        linhas.Single(l => l.ExternoId is null).Status.Should().Be(StatusMensagem.Falhou);
    }

    // ---------- Canhoto do pedido ----------

    private static Pedido NovoPedido(Cenario c)
    {
        var pedido = Pedido.Criar(c.Empresa, origem: "whatsapp");
        pedido.ClienteId = c.ClienteId;
        pedido.Status = StatusPedidoMapper.Preparando;
        var item = new PedidoItem { Id = Guid.NewGuid(), PedidoId = pedido.Id, Nome = "Lasanha Bolonhesa", Quantidade = 2, PrecoUnitario = 30m };
        item.RecalcularSubtotal();
        pedido.Itens.Add(item);
        pedido.RecalcularTotal();
        return pedido;
    }

    private (CanhotoPedidoCliente Servico, Pedido Pedido, List<PedidoEvento> Eventos) Canhoto(
        EasyStockDbContext db, Cenario c, Func<string, Task<string>> aoEnviar, IUnitOfWork? uow = null,
        Pedido? pedidoSemeado = null, IPedidoRepository? pedidosReais = null, IConversaRepository? conversas = null)
    {
        var cliente = new Cliente { Id = c.ClienteId, EmpresaId = c.Empresa, Nome = "Maria", Ativo = true };
        var pedido = pedidoSemeado ?? NovoPedido(c);
        var eventos = new List<PedidoEvento>();
        var pedidos = Substitute.For<IPedidoRepository>();
        pedidos.GetByIdWithDetailsAsync(c.Empresa, pedido.Id).Returns(pedido);
        pedidos.ExisteEventoAsync(c.Empresa, pedido.Id, Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(x => eventos.Any(e => e.Tipo == x.ArgAt<string>(2)));
        pedidos.AddEventoAsync(Arg.Do<PedidoEvento>(eventos.Add)).Returns(Task.CompletedTask);
        var clientes = Substitute.For<IClienteRepository>();
        clientes.GetByIdAsync(c.Empresa, cliente.Id).Returns(cliente);
        var storefronts = Substitute.For<IStorefrontRepository>();
        storefronts.GetByEmpresaAsync(c.Empresa, Arg.Any<CancellationToken>())
            .Returns(StorefrontEntity.Criar(c.Empresa, "loja", "Casa da Massa", 0m));
        var configuracoes = Substitute.For<IConfiguracaoAtendimentoRepository>();
        configuracoes.GetOrDefaultAsync(c.Empresa).Returns(ConfiguracaoAtendimento.CriarPadrao(c.Empresa));
        var consentimentos = Substitute.For<IConsentimentoContatoRepository>();
        consentimentos.ListarDoClienteAsync(c.Empresa, cliente.Id, Arg.Any<CancellationToken>()).Returns(new List<ConsentimentoContato>());
        var renderizador = Substitute.For<IRenderizadorResumoPedido>();
        renderizador.RenderizarAsync(Arg.Any<ResumoPedidoDto>(), Arg.Any<CancellationToken>())
            .Returns(new AnexoGerado([1, 2, 3], "image/png", "png"));
        var armazenamento = Substitute.For<IFileStorage>();
        armazenamento.UploadAsync(Arg.Any<FileUploadRequest>(), Arg.Any<CancellationToken>())
            .Returns(new StoredFileResult("k", "https://loja.exemplo/files/canhoto.png", "image/png", 3));
        var cloud = Substitute.For<IWhatsAppCloudClient>();
        cloud.EnviarImagemAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(async ci => new EnvioWhatsAppResult(await aoEnviar(ci.ArgAt<string?>(2) ?? "[imagem]")));
        var appConfig = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["App:BaseUrl"] = "https://loja.exemplo",
            [PublicadorDocumentoPedido.ChaveEnviarPdf] = "false",
        }).Build();
        var servico = new CanhotoPedidoCliente(pedidosReais ?? pedidos, clientes, conversas ?? new ConversaRepository(db), Substitute.For<ICobrancaPedidoRepository>(),
            storefronts, configuracoes, new PoliticaEnvioCliente(consentimentos), cloud, appConfig, uow ?? db, TimeProvider.System,
            Substitute.For<ITenantContextAccessor>(), NullLogger<CanhotoPedidoCliente>.Instance, renderizador, armazenamento);
        return (servico, pedido, eventos);
    }

    [SkippableFact]
    public async Task Canhoto_EcoAntesDaGravacao_FicaUmaLinhaDoSistemaEOMarcoDeEnviado()
    {
        var c = await SemearAsync();
        var wamids = new List<string>();
        var canal = CanalComEco(c, wamids);
        await using var db = Contexto(c.Empresa);
        var (servico, pedido, eventos) = Canhoto(db, c, legenda => canal.EnviarTextoAsync(Contato, legenda));

        var enviado = await servico.EnviarAsync(c.Empresa, pedido.Id, GatilhoCanhoto.Pagamento, c.ConversaId, CancellationToken.None);

        enviado.Should().BeTrue();
        eventos.Should().ContainSingle(e => e.Tipo == CanhotoPedidoCliente.Marco, "a marca de já enviado não se perde");
        var linha = (await LinhasAsync(c)).Should().ContainSingle().Subject;
        linha.ExternoId.Should().Be(wamids.Single());
        linha.Autor.Should().Be(AutorMensagem.Sistema);
    }

    /// <summary>
    /// #3838: com a conversa encerrada, o eco antecipado abre uma conversa nova e a mensagem volta para a conversa certa;
    /// a nova fica vazia e é encerrada, para não aparecer na lista. A mensagem fica uma só, com a autoria certa.
    /// </summary>
    [SkippableFact]
    public async Task Canhoto_ConversaEncerrada_EcoAbreConversaNova_MensagemFicaUmaSoNaConversaCerta()
    {
        var c = await SemearAsync(encerrada: true);
        Guid novaId;
        await using (var abre = Contexto(c.Empresa))
        {
            var nova = Conversa.Abrir(c.Empresa, Contato, DateTime.UtcNow, "Maria", c.ClienteId);
            abre.AtendimentoConversas.Add(nova);
            await abre.SaveChangesAsync();
            novaId = nova.Id;
        }
        var wamids = new List<string>();
        var canal = CanalComEco(c, wamids, conversaDoEco: novaId);
        await using var db = Contexto(c.Empresa);
        var (servico, pedido, _) = Canhoto(db, c, legenda => canal.EnviarTextoAsync(Contato, legenda));

        var enviado = await servico.EnviarAsync(c.Empresa, pedido.Id, GatilhoCanhoto.Pagamento, c.ConversaId, CancellationToken.None);

        enviado.Should().BeTrue();
        var linha = (await LinhasAsync(c)).Should().ContainSingle().Subject;
        linha.ExternoId.Should().Be(wamids.Single());
        linha.Autor.Should().Be(AutorMensagem.Sistema);
        (await LinhasAsync(c, novaId)).Should().BeEmpty("a mensagem voltou para a conversa certa");
        await using var conferir = Contexto(c.Empresa);
        (await conferir.AtendimentoConversas.SingleAsync(x => x.Id == novaId)).EstaAberta.Should().BeFalse("a vazia não fica na lista (#3838)");
        (await conferir.AtendimentoConversas.SingleAsync(x => x.Id == c.ConversaId)).EstaAberta.Should().BeFalse("o envio não reabre");
    }

    // ---------- Disparo programado ----------

    private DispararMensagemProgramadaUseCase Disparo(EasyStockDbContext db, Cenario c, ICanalMensageria canal,
        IOperacaoEventPublisher eventos, out MensagemProgramada programada)
    {
        var agora = DateTime.UtcNow;
        var agendada = MensagemProgramada.Agendar(c.Empresa, c.ClienteId, c.ConversaId, CanalConversa.WhatsApp,
            FinalidadeContato.Transacional, "Seu bolo chegou", null, agora.AddMinutes(1), Guid.NewGuid(), agora.AddMinutes(-10));
        agendada.Reservar(agora);
        programada = agendada;
        var repo = Substitute.For<IMensagemProgramadaRepository>();
        repo.ObterAsync(c.Empresa, agendada.Id, Arg.Any<CancellationToken>()).Returns(agendada);
        var clientes = Substitute.For<IClienteRepository>();
        clientes.GetByIdAsync(c.Empresa, c.ClienteId).Returns(new Cliente
        {
            Id = c.ClienteId, EmpresaId = c.Empresa, Nome = "Maria", Telefone = "11999995151", Ativo = true,
        });
        var consentimentos = Substitute.For<IConsentimentoContatoRepository>();
        consentimentos.ListarDoClienteAsync(c.Empresa, c.ClienteId, Arg.Any<CancellationToken>()).Returns(new List<ConsentimentoContato>());
        return new DispararMensagemProgramadaUseCase(repo, clientes, new ConversaRepository(db),
            new PoliticaEnvioCliente(consentimentos), new ResolvedorCanal([canal]), eventos, db, TimeProvider.System,
            NullLogger<DispararMensagemProgramadaUseCase>.Instance);
    }

    [SkippableFact]
    public async Task DisparoProgramado_EcoAntesDaGravacao_FicaUmaLinhaProgramadaEMensagemEnviada()
    {
        var c = await SemearAsync();
        var wamids = new List<string>();
        await using var db = Contexto(c.Empresa);
        var disparo = Disparo(db, c, CanalComEco(c, wamids), Substitute.For<IOperacaoEventPublisher>(), out var programada);

        await disparo.ExecuteAsync(c.Empresa, programada.Id);

        programada.Situacao.Should().Be(SituacaoMensagemProgramada.Enviada, "o eco não faz a mensagem que saiu parecer falha");
        var linha = (await LinhasAsync(c)).Should().ContainSingle().Subject;
        linha.ExternoId.Should().Be(wamids.Single());
        linha.Programada.Should().BeTrue("a mensagem completada a partir do eco continua marcada como programada");
        linha.Texto.Should().Be("Seu bolo chegou");
    }

    /// <summary>#3877: o disparo repassa o publisher; sem isso a conversa que o eco deixou vazia (#3838) seguiria na lista do console.</summary>
    [SkippableFact]
    public async Task DisparoProgramado_EcoNaConversaNova_AConversaNovaFicaEncerradaEOConsoleEAvisado()
    {
        var c = await SemearAsync();
        var wamids = new List<string>();
        var novas = new List<Guid>();
        var eventos = Substitute.For<IOperacaoEventPublisher>();
        await using var db = Contexto(c.Empresa);
        var disparo = Disparo(db, c, CanalComEcosNaConversaNova(c, wamids, novas), eventos, out var programada);

        await disparo.ExecuteAsync(c.Empresa, programada.Id);

        programada.Situacao.Should().Be(SituacaoMensagemProgramada.Enviada);
        (await LinhasAsync(c)).Should().ContainSingle(l => l.ExternoId == wamids.Single());
        (await EstaAbertaAsync(c, novas.Single())).Should().BeFalse("conversa vazia não fica aberta na lista");
        await eventos.Received(1).PublicarAsync(EventosOperacao.ConversaAtualizada, c.Empresa,
            Arg.Is<object>(o => ((ConversaAtualizadaOperacao)o).ConversaId == novas.Single()), Arg.Any<CancellationToken>());
    }

    // ---------- Confirmação do "parar" ----------

    [SkippableFact]
    public async Task OptOut_EcoAntesDaGravacaoDaConfirmacao_FicaUmaLinhaDoSistema()
    {
        var c = await SemearAsync();
        var wamids = new List<string>();
        var consentimentos = Substitute.For<IConsentimentoContatoRepository>();
        consentimentos.ListarDoClienteAsync(c.Empresa, c.ClienteId, Arg.Any<CancellationToken>()).Returns(new List<ConsentimentoContato>());
        await using var db = Contexto(c.Empresa);
        var conversa = await db.AtendimentoConversas.SingleAsync(x => x.Id == c.ConversaId);
        var optOut = new OptOutPorPalavra(consentimentos, new ConversaRepository(db), new ResolvedorCanal([CanalComEco(c, wamids)]),
            db, NullLogger<OptOutPorPalavra>.Instance);

        (await optOut.TentarAsync(c.Empresa, conversa, "SAIR", DateTime.UtcNow)).Should().BeTrue();

        var linha = (await LinhasAsync(c)).Should().ContainSingle().Subject;
        linha.ExternoId.Should().Be(wamids.Single());
        linha.Autor.Should().Be(AutorMensagem.Sistema);
        linha.Texto.Should().Be(OptOutPorPalavra.Confirmacao);
    }

    /// <summary>#3877: o opt-out repassa o publisher; sem isso a conversa que o eco deixou vazia (#3838) seguiria na lista do console.</summary>
    [SkippableFact]
    public async Task OptOut_EcoNaConversaNova_AConversaNovaFicaEncerradaEOConsoleEAvisado()
    {
        var c = await SemearAsync();
        var wamids = new List<string>();
        var novas = new List<Guid>();
        var eventos = Substitute.For<IOperacaoEventPublisher>();
        var consentimentos = Substitute.For<IConsentimentoContatoRepository>();
        consentimentos.ListarDoClienteAsync(c.Empresa, c.ClienteId, Arg.Any<CancellationToken>()).Returns(new List<ConsentimentoContato>());
        await using var db = Contexto(c.Empresa);
        var conversa = await db.AtendimentoConversas.SingleAsync(x => x.Id == c.ConversaId);
        var optOut = new OptOutPorPalavra(consentimentos, new ConversaRepository(db),
            new ResolvedorCanal([CanalComEcosNaConversaNova(c, wamids, novas)]), db, NullLogger<OptOutPorPalavra>.Instance, eventos);

        (await optOut.TentarAsync(c.Empresa, conversa, "SAIR", DateTime.UtcNow)).Should().BeTrue();

        (await LinhasAsync(c)).Should().ContainSingle(l => l.ExternoId == wamids.Single());
        (await EstaAbertaAsync(c, novas.Single())).Should().BeFalse("conversa vazia não fica aberta na lista");
        await eventos.Received(1).PublicarAsync(EventosOperacao.ConversaAtualizada, c.Empresa,
            Arg.Is<object>(o => ((ConversaAtualizadaOperacao)o).ConversaId == novas.Single()), Arg.Any<CancellationToken>());
    }

    // ---------- Modelo do WhatsApp ----------

    /// <summary>#3877: o modelo avisa o console depois do commit; sem isso a conversa que o eco deixou vazia (#3838) seguiria na lista.</summary>
    [SkippableFact]
    public async Task Modelo_EcoNaConversaNova_AConversaNovaFicaEncerradaEOConsoleEAvisado()
    {
        var c = await SemearAsync(ultimaEntrada: DateTime.UtcNow.AddDays(-2));
        var wamids = new List<string>();
        var novas = new List<Guid>();
        var eventos = Substitute.For<IOperacaoEventPublisher>();
        var catalogo = Substitute.For<ICatalogoModelosAtendimento>();
        catalogo.ListarAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns([
            new ModeloAtendimento("retomar", "pt_BR", "UTILITY", "Olá {{1}}", 1)]);
        await using var db = Contexto(c.Empresa);
        var useCase = new EnviarModeloConversaUseCase(new ConversaRepository(db), new ClienteRepository(db), catalogo,
            new(Substitute.For<IConsentimentoContatoRepository>()),
            new([CanalComEcosNaConversaNova(c, wamids, novas)]), db, TimeProvider.System, eventos: eventos);

        var resultado = await useCase.ExecuteAsync(new EnviarModeloConversaCommand(
            c.Empresa, Guid.NewGuid(), c.ConversaId, Guid.NewGuid(), "retomar", "pt_BR", ["Maria"]));

        resultado.Status.Should().NotBe(StatusMensagem.Falhou);
        (await LinhasAsync(c)).Should().ContainSingle(l => l.ExternoId == wamids.Single());
        (await EstaAbertaAsync(c, novas.Single())).Should().BeFalse("conversa vazia não fica aberta na lista");
        await eventos.Received(1).PublicarAsync(EventosOperacao.ConversaAtualizada, c.Empresa,
            Arg.Is<object>(o => ((ConversaAtualizadaOperacao)o).ConversaId == novas.Single()), Arg.Any<CancellationToken>());
    }

    [SkippableFact]
    public async Task Modelo_EcoAntesDoIdNaIntencao_UneNaLinhaDaIntencaoEMantemOStatusDoEco()
    {
        var c = await SemearAsync(ultimaEntrada: DateTime.UtcNow.AddDays(-2));
        var wamids = new List<string>();
        var catalogo = Substitute.For<ICatalogoModelosAtendimento>();
        catalogo.ListarAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns([
            new ModeloAtendimento("retomar", "pt_BR", "UTILITY", "Olá {{1}}", 1)]);
        await using var db = Contexto(c.Empresa);
        var useCase = new EnviarModeloConversaUseCase(new ConversaRepository(db), new ClienteRepository(db), catalogo,
            new(Substitute.For<IConsentimentoContatoRepository>()),
            new([CanalComEco(c, wamids, statusDoEco: StatusMensagem.Entregue)]), db, TimeProvider.System);
        var tentativa = Guid.NewGuid();
        var usuario = Guid.NewGuid();

        var resultado = await useCase.ExecuteAsync(new EnviarModeloConversaCommand(
            c.Empresa, usuario, c.ConversaId, tentativa, "retomar", "pt_BR", ["Maria"]));

        resultado.Status.Should().NotBe(StatusMensagem.Falhou, "quem enviou não vê falha num envio que saiu");
        var linha = (await LinhasAsync(c)).Should().ContainSingle().Subject;
        linha.Id.Should().Be(resultado.Id, "a tela reage e apaga por este id");
        linha.ExternoId.Should().Be(wamids.Single());
        linha.Status.Should().Be(StatusMensagem.Entregue, "o status de entrega do eco não se perde");
        linha.EnviadaPorUsuarioId.Should().Be(usuario, "a intenção é de quem enviou, não do celular");
    }

    // ---------- Reenvio da mensagem que falhou ----------

    [SkippableFact]
    public async Task Reenvio_EcoAntesDoId_MensagemFicaEnviadaEOJobNaoReenvia()
    {
        var c = await SemearAsync();
        var wamids = new List<string>();
        var falhou = Mensagem.Saida(c.Empresa, c.ConversaId, AutorMensagem.Dona, DateTime.UtcNow.AddMinutes(-1),
            TipoConteudoMensagem.Texto, "Seu bolo saiu");
        falhou.RegistrarFalhaEnvio("timeout", TipoFalhaEnvio.Temporaria, DateTime.UtcNow.AddMinutes(-1));
        await using (var seed = Contexto(c.Empresa))
        {
            seed.AtendimentoMensagens.Add(falhou);
            await seed.SaveChangesAsync();
        }
        var canais = new ResolvedorCanal([CanalComEco(c, wamids, statusDoEco: StatusMensagem.Entregue)]);
        await using var db = Contexto(c.Empresa);
        var reenviar = new ReenviarMensagemUseCase(new ConversaRepository(db), Substitute.For<IConfiguracaoAtendimentoRepository>(), canais,
            new ReservaSmsAtendimento(canais, ReservaSmsOpcoes.Desligada, NullLogger<ReservaSmsAtendimento>.Instance),
            db, TimeProvider.System, Substitute.For<ICatalogoModelosAtendimento>());

        var resultado = await reenviar.ExecuteAsync(c.Empresa, c.ConversaId, falhou.Id);

        resultado.Status.Should().NotBe(StatusMensagem.Falhou);
        var linha = (await LinhasAsync(c)).Should().ContainSingle().Subject;
        linha.Id.Should().Be(falhou.Id);
        linha.ExternoId.Should().Be(wamids.Single());
        linha.Status.Should().Be(StatusMensagem.Entregue);
        linha.PodeReenviar.Should().BeFalse("o job não manda o mesmo texto de novo");
        linha.ProximoReenvioEm.Should().BeNull();
        linha.Autor.Should().Be(AutorMensagem.Dona);
    }

    // ---------- Recibo do pedido ----------

    [SkippableFact]
    public async Task Recibo_EcoAntesDaGravacao_FicaUmaLinhaDaDonaComOUsuarioEAReservaCommitada()
    {
        var c = await SemearAsync();
        var wamids = new List<string>();
        var usuario = Guid.NewGuid();
        await using var db = Contexto(c.Empresa);
        var (useCase, pedido, eventos) = Recibo(db, c, CanalComEco(c, wamids));

        var resultado = await useCase.ExecuteAsync(c.Empresa, pedido.Id, usuario);

        resultado!.Situacao.Should().NotBe("incerto");
        eventos.Should().ContainSingle(e => e.Tipo == "recibo_cliente" && e.Detalhes!.StartsWith("Recibo enviado"),
            "a reserva vira \"enviado\" antes do histórico e não se perde");
        var linha = (await LinhasAsync(c)).Should().ContainSingle().Subject;
        linha.ExternoId.Should().Be(wamids.Single());
        linha.Autor.Should().Be(AutorMensagem.Dona);
        linha.EnviadaPorUsuarioId.Should().Be(usuario, "o recibo é de quem clicou, não do celular");
    }

    private (EnviarReciboClienteUseCase UseCase, Pedido Pedido, List<PedidoEvento> Eventos) Recibo(
        EasyStockDbContext db, Cenario c, ICanalMensageria canal)
    {
        var cliente = new Cliente { Id = c.ClienteId, EmpresaId = c.Empresa, Nome = "Maria Souza", Telefone = "11999995151", Ativo = true };
        var pedido = Pedido.Criar(c.Empresa, cliente, origem: "whatsapp");
        pedido.ClienteId = cliente.Id;
        var item = new PedidoItem { Id = Guid.NewGuid(), PedidoId = pedido.Id, Nome = "Lasanha Bolonhesa", Quantidade = 2, PrecoUnitario = 30m };
        item.RecalcularSubtotal();
        pedido.Itens.Add(item);
        pedido.RecalcularTotal();
        var eventos = new List<PedidoEvento>();
        var pedidos = Substitute.For<IPedidoRepository>();
        pedidos.GetByIdWithDetailsAsync(c.Empresa, pedido.Id).Returns(pedido);
        pedidos.GetByIdAsync(c.Empresa, pedido.Id).Returns(pedido);
        pedidos.AddEventoAsync(Arg.Do<PedidoEvento>(eventos.Add)).Returns(Task.CompletedTask);
        pedidos.GetEventosAsync(pedido.Id, Arg.Any<int>()).Returns(_ => Task.FromResult<IEnumerable<PedidoEvento>>(eventos.ToList()));
        var trava = Substitute.For<IPedidoStorefrontRepository>();
        trava.GetForUpdateAsync(c.Empresa, pedido.Id, Arg.Any<CancellationToken>()).Returns(pedido);
        var clientes = Substitute.For<IClienteRepository>();
        clientes.GetByIdAsync(c.Empresa, cliente.Id).Returns(cliente);
        var consentimentos = Substitute.For<IConsentimentoContatoRepository>();
        consentimentos.ListarDoClienteAsync(c.Empresa, cliente.Id, Arg.Any<CancellationToken>()).Returns(new List<ConsentimentoContato>());
        var storefronts = Substitute.For<IStorefrontRepository>();
        storefronts.GetByEmpresaAsync(c.Empresa, Arg.Any<CancellationToken>())
            .Returns(StorefrontEntity.Criar(c.Empresa, "loja", "Casa da Baba", 0m));
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["App:BaseUrl"] = "https://loja.exemplo" }).Build();
        var conversas = new ConversaRepository(db);
        var saldos = new SaldoFinanceiroPedido(pedidos, Substitute.For<IEstornoOnlineRepository>(), Substitute.For<ICreditoClienteComandaRepository>(), Substitute.For<IContaReceberRepository>());
        var useCase = new EnviarReciboClienteUseCase(pedidos, trava, clientes, Substitute.For<ICobrancaPedidoRepository>(),
            Substitute.For<IVagaOcupadaRepository>(), storefronts, Substitute.For<IEmpresaRepository>(), conversas, saldos,
            new PoliticaEnvioCliente(consentimentos), new ConversaWhatsAppDoCliente(conversas, db, TimeProvider.System),
            new ResolvedorCanal([canal]), db, config, TimeProvider.System, NullLogger<EnviarReciboClienteUseCase>.Instance);
        return (useCase, pedido, eventos);
    }

    // ---------- Reenvio para a conversa aberta, diferente da original ----------

    private async Task<(Guid Original, Guid Aberta)> ConversaOriginalEncerradaEAbertaAsync(Cenario c)
    {
        await using var db = Contexto(c.Empresa);
        var original = await db.AtendimentoConversas.SingleAsync(x => x.Id == c.ConversaId);
        original.Encerrar(DateTime.UtcNow.AddMinutes(-1));
        var aberta = Conversa.Abrir(c.Empresa, Contato, DateTime.UtcNow.AddMinutes(-10), "Maria", c.ClienteId);
        aberta.RegistrarEntrada(DateTime.UtcNow.AddMinutes(-5));
        db.AtendimentoConversas.Add(aberta);
        await db.SaveChangesAsync();
        return (original.Id, aberta.Id);
    }

    private async Task<Mensagem> FalhadaAsync(Cenario c)
    {
        var falhou = Mensagem.Saida(c.Empresa, c.ConversaId, AutorMensagem.Dona, DateTime.UtcNow.AddMinutes(-1),
            TipoConteudoMensagem.Texto, "Seu bolo saiu");
        falhou.RegistrarFalhaEnvio("timeout", TipoFalhaEnvio.Temporaria, DateTime.UtcNow.AddMinutes(-1));
        await using var seed = Contexto(c.Empresa);
        seed.AtendimentoMensagens.Add(falhou);
        await seed.SaveChangesAsync();
        return falhou;
    }

    private ReenviarMensagemUseCase Reenviar(EasyStockDbContext db, ICanalMensageria canal, IOperacaoEventPublisher? eventos = null)
    {
        var canais = new ResolvedorCanal([canal]);
        return new ReenviarMensagemUseCase(new ConversaRepository(db), Substitute.For<IConfiguracaoAtendimentoRepository>(), canais,
            new ReservaSmsAtendimento(canais, ReservaSmsOpcoes.Desligada, NullLogger<ReservaSmsAtendimento>.Instance),
            db, TimeProvider.System, Substitute.For<ICatalogoModelosAtendimento>(), eventos: eventos);
    }

    [SkippableFact]
    public async Task Reenvio_EcoNaConversaAbertaDiferenteDaOriginal_UneNaLinhaOriginalERemoveOEco()
    {
        var c = await SemearAsync(ultimaEntrada: DateTime.UtcNow.AddDays(-2));
        var (_, aberta) = await ConversaOriginalEncerradaEAbertaAsync(c);
        var wamids = new List<string>();
        var falhou = await FalhadaAsync(c);
        await using var db = Contexto(c.Empresa);

        var resultado = await Reenviar(db, CanalComEco(c, wamids, conversaDoEco: aberta, statusDoEco: StatusMensagem.Entregue))
            .ExecuteAsync(c.Empresa, c.ConversaId, falhou.Id);

        resultado.Status.Should().NotBe(StatusMensagem.Falhou);
        var linha = (await LinhasAsync(c)).Should().ContainSingle().Subject;
        linha.Id.Should().Be(falhou.Id);
        linha.ExternoId.Should().Be(wamids.Single());
        linha.Status.Should().Be(StatusMensagem.Entregue);
        (await LinhasAsync(c, aberta)).Should().BeEmpty("a linha do eco saiu: o texto aparece uma vez só");
    }

    // ---------- Conversa vazia, releitura sob a trava, lead órfão e marco do canhoto (#3838) ----------

    /// <summary>O canal devolve o eco numa conversa nova (a original foi concluída no meio do envio), como o webhook faria.</summary>
    private ICanalMensageria CanalQueAbreConversaNova(Cenario c, string wamid, List<Guid> novas, bool encerrarOriginal, bool comOutraMensagem = false)
    {
        var canal = Substitute.For<ICanalMensageria>();
        canal.Canal.Returns(CanalConversa.WhatsApp);
        canal.EnviarTextoAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(async _ =>
        {
            await using var db = Contexto(c.Empresa);
            if (encerrarOriginal)
                (await db.AtendimentoConversas.SingleAsync(x => x.Id == c.ConversaId)).Encerrar(DateTime.UtcNow);
            var nova = Conversa.Abrir(c.Empresa, Contato, DateTime.UtcNow, "Maria", c.ClienteId);
            db.AtendimentoConversas.Add(nova);
            db.AtendimentoMensagens.Add(Mensagem.Saida(c.Empresa, nova.Id, AutorMensagem.Dona, DateTime.UtcNow,
                TipoConteudoMensagem.Texto, "eco", wamid));
            if (comOutraMensagem)
                db.AtendimentoMensagens.Add(Mensagem.Saida(c.Empresa, nova.Id, AutorMensagem.Dona, DateTime.UtcNow.AddSeconds(-5),
                    TipoConteudoMensagem.Texto, "outra pelo celular", "wpp:sessao:" + Guid.NewGuid().ToString("N")));
            await db.SaveChangesAsync();
            novas.Add(nova.Id);
            return wamid;
        });
        return canal;
    }

    private async Task<bool> EstaAbertaAsync(Cenario c, Guid conversaId)
    {
        await using var db = Contexto(c.Empresa);
        return (await db.AtendimentoConversas.AsNoTracking().SingleAsync(x => x.Id == conversaId)).EstaAberta;
    }

    [SkippableFact]
    public async Task Console_ConversaConcluidaNoMeio_EcoNaConversaNova_FicaUmaLinhaENovaConversaEncerrada()
    {
        var c = await SemearAsync();
        var wamid = "wpp:sessao:" + Guid.NewGuid().ToString("N");
        var novas = new List<Guid>();
        var eventos = Substitute.For<IOperacaoEventPublisher>();
        await using var db = Contexto(c.Empresa);
        var console = new EnviarMensagemConsoleUseCase(new ConversaRepository(db),
            new ResolvedorCanal([CanalQueAbreConversaNova(c, wamid, novas, encerrarOriginal: true)]), null!, db, eventos: eventos);

        await console.EnviarTextoAsync(new EnviarTextoConsoleCommand(c.Empresa, Guid.NewGuid(), c.ConversaId, "Seu bolo saiu"));

        var linha = (await LinhasAsync(c)).Should().ContainSingle().Subject;
        linha.ExternoId.Should().Be(wamid);
        (await LinhasAsync(c, novas.Single())).Should().BeEmpty();
        (await EstaAbertaAsync(c, novas.Single())).Should().BeFalse("conversa vazia não fica aberta na lista");
        (await EstaAbertaAsync(c, c.ConversaId)).Should().BeFalse("o envio não reabre a original");
        await eventos.Received(1).PublicarAsync(EventosOperacao.ConversaAtualizada, c.Empresa,
            Arg.Is<object>(o => ((ConversaAtualizadaOperacao)o).ConversaId == novas.Single()), Arg.Any<CancellationToken>());
    }

    [SkippableFact]
    public async Task Reenvio_DestinoEncerrado_EcoNaConversaNova_UneNaLinhaOriginalENovaConversaEncerrada()
    {
        var c = await SemearAsync(encerrada: true);
        var falhou = await FalhadaAsync(c);
        var wamid = "wpp:sessao:" + Guid.NewGuid().ToString("N");
        var novas = new List<Guid>();
        var eventos = Substitute.For<IOperacaoEventPublisher>();
        await using var db = Contexto(c.Empresa);

        var resultado = await Reenviar(db, CanalQueAbreConversaNova(c, wamid, novas, encerrarOriginal: false), eventos)
            .ExecuteAsync(c.Empresa, c.ConversaId, falhou.Id);

        resultado.Status.Should().NotBe(StatusMensagem.Falhou);
        (await LinhasAsync(c)).Should().ContainSingle(l => l.Id == falhou.Id && l.ExternoId == wamid);
        (await LinhasAsync(c, novas.Single())).Should().BeEmpty("a linha do eco saiu");
        (await EstaAbertaAsync(c, novas.Single())).Should().BeFalse("conversa vazia não fica aberta na lista");
        await eventos.Received(1).PublicarAsync(EventosOperacao.ConversaAtualizada, c.Empresa,
            Arg.Is<object>(o => ((ConversaAtualizadaOperacao)o).ConversaId == novas.Single()), Arg.Any<CancellationToken>());
    }

    [SkippableFact]
    public async Task Console_ConversaDoEcoComOutraMensagem_NaoEEncerrada()
    {
        var c = await SemearAsync();
        var wamid = "wpp:sessao:" + Guid.NewGuid().ToString("N");
        var novas = new List<Guid>();
        await using var db = Contexto(c.Empresa);
        var console = new EnviarMensagemConsoleUseCase(new ConversaRepository(db),
            new ResolvedorCanal([CanalQueAbreConversaNova(c, wamid, novas, encerrarOriginal: true, comOutraMensagem: true)]), null!, db);

        await console.EnviarTextoAsync(new EnviarTextoConsoleCommand(c.Empresa, Guid.NewGuid(), c.ConversaId, "Seu bolo saiu"));

        (await LinhasAsync(c, novas.Single())).Should().ContainSingle("a outra mensagem fica onde está");
        (await EstaAbertaAsync(c, novas.Single())).Should().BeTrue();
    }

    [SkippableFact]
    public async Task EcoDoCelular_ConversaAbertaNoMeioDaEspera_ReleSobATravaEUsaAQueSurgiu()
    {
        var c = await SemearAsync(encerrada: true);
        var wamid = "wpp:sessao:" + Guid.NewGuid().ToString("N");
        Guid surgiuId;
        var outra = Contexto(c.Empresa);
        var tx = await outra.Database.BeginTransactionAsync();
        await new ConversaRepository(outra).TravarContatoAsync(c.Empresa, Contato);
        var reaberta = Conversa.Abrir(c.Empresa, Contato, DateTime.UtcNow, "Maria", c.ClienteId);
        outra.AtendimentoConversas.Add(reaberta);
        await outra.SaveChangesAsync();
        surgiuId = reaberta.Id;
        Func<Task> liberar = async () => { await tx.CommitAsync(); await tx.DisposeAsync(); await outra.DisposeAsync(); };
        await using var db = Contexto(c.Empresa);

        await AguardarTravaELiberarAsync(WebhookDoEco(db, c.Empresa).ExecuteAsync(PayloadEco(wamid)), liberar);

        await using var conferir = Contexto(c.Empresa);
        (await conferir.AtendimentoConversas.AsNoTracking().CountAsync(x => x.EmpresaId == c.Empresa && x.Situacao != SituacaoConversa.Encerrada))
            .Should().Be(1, "o eco entra na conversa que abriu no meio, sem abrir uma segunda");
        (await conferir.AtendimentoMensagens.AsNoTracking().SingleAsync(m => m.ExternoId == wamid)).ConversaId.Should().Be(surgiuId);
    }

    [SkippableFact]
    public async Task EcoDoCelular_TelefoneSemCadastroNoMeioDaEspera_EcoDescartadoFicaSoAMensagemDoWebhook()
    {
        var c = await SemearAsync(encerrada: true);
        await using (var troca = Contexto(c.Empresa))
        {
            (await troca.Clientes.SingleAsync(x => x.Id == c.ClienteId)).Telefone = "11911112222";
            await troca.SaveChangesAsync();
        }
        var (liberar, wamid) = await WebhookAbrindoConversaNovaAsync(c);
        await using var db = Contexto(c.Empresa);

        // #2915: telefone sem cadastro e sem conversa aberta: o eco é descartado antes da trava e não grava a fala da Dona.
        (await WebhookDoEco(db, c.Empresa).ExecuteAsync(PayloadEco(wamid))).Should().BeTrue();
        await liberar();
        await db.SaveChangesAsync();

        await using var conferir = Contexto(c.Empresa);
        var mensagens = await conferir.AtendimentoMensagens.AsNoTracking().Where(m => m.ExternoId == wamid).ToListAsync();
        mensagens.Should().ContainSingle("o eco descartado não grava linha: fica só a do webhook concorrente")
            .Which.Autor.Should().Be(AutorMensagem.Dona, "a linha é a fala da Dona que o webhook gravou com esse wamid");
        mensagens[0].ConversaId.Should().NotBe(c.ConversaId, "a conversa encerrada não recebe mensagem");
        (await EstaAbertaAsync(c, mensagens[0].ConversaId)).Should().BeTrue();
    }

    [SkippableFact]
    public async Task Canhoto_FalhaNaGravacaoDaSaida_MantemOMarcoJaCommitado()
    {
        var c = await SemearAsync();
        var passos = new List<string>();
        var uow = Substitute.For<IUnitOfWork>();
        uow.CommitAsync().Returns(_ => { passos.Add("commit"); return Task.FromResult(1); });
        uow.ExecuteInTransactionSemRetryAsync(Arg.Any<Func<CancellationToken, Task<bool>>>(), Arg.Any<CancellationToken>())
            .Returns<Task<bool>>(_ => throw new InvalidOperationException("falha gravando a saída"));
        await using var db = Contexto(c.Empresa);
        var (servico, pedido, eventos) = Canhoto(db, c, _ => Task.FromResult("wpp:sessao:" + Guid.NewGuid().ToString("N")), uow);

        var enviado = await servico.EnviarAsync(c.Empresa, pedido.Id, GatilhoCanhoto.Pagamento, c.ConversaId, CancellationToken.None);

        enviado.Should().BeTrue("a imagem saiu");
        eventos.Should().ContainSingle(e => e.Tipo == CanhotoPedidoCliente.Marco);
        passos.Should().Equal("commit");
    }

    /// <summary>Repositório que delega ao real e lança ao gravar a mensagem: a falha da saída, dentro da transação.</summary>
    private class FalhaAoGravarMensagem : DispatchProxy
    {
        public IConversaRepository Real { get; set; } = null!;

        protected override object? Invoke(MethodInfo? metodo, object?[]? args)
        {
            if (metodo!.Name == nameof(IConversaRepository.AddMensagemAsync))
                throw new InvalidOperationException("falha gravando a saída");
            try { return metodo.Invoke(Real, args); }
            catch (TargetInvocationException ex) { throw ex.InnerException ?? ex; }
        }
    }

    /// <summary>
    /// #3877: o marco do canhoto é commitado antes da saída, com a transação real do Postgres. Com <c>IUnitOfWork</c> simulado
    /// a ordem não se prova: se o marco fosse no mesmo commit da saída, a falha desta o levaria junto e o outro gatilho
    /// mandaria o canhoto de novo. O marco é conferido num contexto novo.
    /// </summary>
    [SkippableFact]
    public async Task Canhoto_FalhaNaGravacaoDaSaida_MarcoFicaCommitadoNoPostgresReal()
    {
        var c = await SemearAsync();
        var semeado = NovoPedido(c);
        await using (var seed = Contexto(c.Empresa))
        {
            seed.Pedidos.Add(semeado);
            await seed.SaveChangesAsync();
        }
        await using var db = Contexto(c.Empresa);
        var comFalha = DispatchProxy.Create<IConversaRepository, FalhaAoGravarMensagem>();
        ((FalhaAoGravarMensagem)(object)comFalha).Real = new ConversaRepository(db);
        var (servico, _, _) = Canhoto(db, c, _ => Task.FromResult("wpp:sessao:" + Guid.NewGuid().ToString("N")),
            pedidoSemeado: semeado, pedidosReais: new PedidoRepository(db), conversas: comFalha);

        var enviado = await servico.EnviarAsync(c.Empresa, semeado.Id, GatilhoCanhoto.Pagamento, c.ConversaId, CancellationToken.None);

        enviado.Should().BeTrue("a imagem saiu");
        await using var leitura = Contexto(c.Empresa);
        (await leitura.Set<PedidoEvento>().AsNoTracking().CountAsync(e => e.PedidoId == semeado.Id && e.Tipo == CanhotoPedidoCliente.Marco))
            .Should().Be(1, "o marco foi commitado antes da saída e a falha desta não o leva junto");
        (await LinhasAsync(c)).Should().BeEmpty("a saída falhou e foi desfeita");
    }

    // ---------- Concorrência com o webhook ----------

    /// <summary>O webhook do eco: trava a conversa, grava o eco e segura o commit até o teste liberar.</summary>
    private async Task<(Func<Task> Liberar, string Wamid)> WebhookAbertoAsync(Cenario c, Guid conversaId, string texto)
    {
        var wamid = "wpp:sessao:" + Guid.NewGuid().ToString("N");
        var db = Contexto(c.Empresa);
        var tx = await db.Database.BeginTransactionAsync();
        await new ConversaRepository(db).ObterPorIdComLockAsync(c.Empresa, conversaId);
        db.AtendimentoMensagens.Add(Mensagem.Saida(c.Empresa, conversaId, AutorMensagem.Dona, DateTime.UtcNow,
            TipoConteudoMensagem.Texto, texto, wamid));
        await db.SaveChangesAsync();
        return (async () => { await tx.CommitAsync(); await tx.DisposeAsync(); await db.DisposeAsync(); }, wamid);
    }

    private static ICanalMensageria CanalQueDevolve(string wamid, Func<Task>? aoEnviar = null)
    {
        var canal = Substitute.For<ICanalMensageria>();
        canal.Canal.Returns(CanalConversa.WhatsApp);
        canal.EnviarTextoAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(async _ => { if (aoEnviar is not null) await aoEnviar(); return wamid; });
        return canal;
    }

    /// <summary>Espera a tarefa ficar presa na trava do webhook, libera o webhook e devolve o desfecho.</summary>
    private static async Task<T> AguardarTravaELiberarAsync<T>(Task<T> envio, Func<Task> liberar)
    {
        (await Task.WhenAny(envio, Task.Delay(1500))).Should().NotBeSameAs(envio, "o envio espera a trava do webhook, não passa por cima dele");
        await liberar();
        return await envio.WaitAsync(TimeSpan.FromSeconds(30));
    }

    [SkippableFact]
    public async Task Aviso_WebhookDoEcoComATravaDaConversa_AGravacaoEsperaEUneNaLinhaDoEco()
    {
        var c = await SemearAsync();
        var (liberar, wamid) = await WebhookAbertoAsync(c, c.ConversaId, "aviso");
        await using var db = Contexto(c.Empresa);
        var aviso = new AvisoCobrancaConversa(new ConversaRepository(db), new ResolvedorCanal([CanalQueDevolve(wamid)]), db,
            NullLogger<AvisoCobrancaConversa>.Instance);

        var enviado = await AguardarTravaELiberarAsync(
            aviso.EnviarAsync(c.Empresa, c.ConversaId, AvisoCobrancaConversa.TextoNovoLink("https://pague.exemplo/1"), DateTime.UtcNow), liberar);

        enviado.Should().BeTrue();
        var linha = (await LinhasAsync(c)).Should().ContainSingle().Subject;
        linha.ExternoId.Should().Be(wamid);
        linha.Autor.Should().Be(AutorMensagem.Sistema);
    }

    [SkippableFact]
    public async Task Reenvio_WebhookDoEcoNaConversaDeDestino_AUniaoEsperaATravaDoDestino()
    {
        var c = await SemearAsync(ultimaEntrada: DateTime.UtcNow.AddDays(-2));
        var (_, aberta) = await ConversaOriginalEncerradaEAbertaAsync(c);
        var falhou = await FalhadaAsync(c);
        var (liberar, wamid) = await WebhookAbertoAsync(c, aberta, "Seu bolo saiu");
        await using var db = Contexto(c.Empresa);

        var resultado = await AguardarTravaELiberarAsync(
            Reenviar(db, CanalQueDevolve(wamid)).ExecuteAsync(c.Empresa, c.ConversaId, falhou.Id), liberar);

        resultado.Status.Should().NotBe(StatusMensagem.Falhou, "o eco que chegou junto não derruba o reenvio no índice único");
        var linha = (await LinhasAsync(c)).Should().ContainSingle().Subject;
        linha.ExternoId.Should().Be(wamid);
        (await LinhasAsync(c, aberta)).Should().BeEmpty();
    }

    // ---------- Nenhuma trava de conversa durante o envio ----------

    /// <summary>Tenta travar a conversa de outra conexão sem esperar: verdadeiro se alguém a segura.</summary>
    private async Task<bool> ConversaTravadaAsync(Cenario c, Guid conversaId)
    {
        await using var db = Contexto(c.Empresa);
        await using var tx = await db.Database.BeginTransactionAsync();
        try
        {
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT 1 FROM atendimento_conversas WHERE \"Id\" = {conversaId} FOR UPDATE NOWAIT");
            return false;
        }
        catch (Exception ex) when (ex.ToString().Contains("55P03"))
        {
            return true;
        }
    }

    [SkippableFact]
    public async Task Aviso_DuranteOEnvioAoWhatsApp_ConversaNaoEstaTravada()
    {
        var c = await SemearAsync();
        bool? travada = null;
        await using var db = Contexto(c.Empresa);
        var canal = CanalQueDevolve("wpp:sessao:" + Guid.NewGuid().ToString("N"), async () => travada = await ConversaTravadaAsync(c, c.ConversaId));
        var aviso = new AvisoCobrancaConversa(new ConversaRepository(db), new ResolvedorCanal([canal]), db, NullLogger<AvisoCobrancaConversa>.Instance);

        (await aviso.EnviarAsync(c.Empresa, c.ConversaId, AvisoCobrancaConversa.TextoNovoLink("https://pague.exemplo/1"), DateTime.UtcNow))
            .Should().BeTrue();

        travada.Should().BeFalse("a trava da conversa só entra depois do envio (#3815)");
    }

    [SkippableFact]
    public async Task Reenvio_DuranteOEnvioAoWhatsApp_ConversaDeDestinoNaoEstaTravada()
    {
        var c = await SemearAsync();
        var falhou = await FalhadaAsync(c);
        bool? travada = null;
        await using var db = Contexto(c.Empresa);
        var canal = CanalQueDevolve("wpp:sessao:" + Guid.NewGuid().ToString("N"), async () => travada = await ConversaTravadaAsync(c, c.ConversaId));

        await Reenviar(db, canal).ExecuteAsync(c.Empresa, c.ConversaId, falhou.Id);

        travada.Should().BeFalse("o reenvio trava a mensagem por desenho (#1786), nunca a conversa durante o envio");
    }

    // ---------- Modelo de retomada do reenvio (fora da janela, sem conversa aberta) ----------

    private ReenviarMensagemUseCase ReenviarComModeloDeRetomada(EasyStockDbContext db, ICanalMensageria canal, Guid empresa)
    {
        var configuracao = ConfiguracaoAtendimento.CriarPadrao(empresa);
        configuracao.DefinirModeloRetomada("retomar", "pt_BR");
        var configuracoes = Substitute.For<IConfiguracaoAtendimentoRepository>();
        configuracoes.GetOrDefaultAsync(empresa).Returns(configuracao);
        var canais = new ResolvedorCanal([canal]);
        return new ReenviarMensagemUseCase(new ConversaRepository(db), configuracoes, canais,
            new ReservaSmsAtendimento(canais, ReservaSmsOpcoes.Desligada, NullLogger<ReservaSmsAtendimento>.Instance),
            db, TimeProvider.System, Substitute.For<ICatalogoModelosAtendimento>());
    }

    private async Task EsperaOClienteAsync(Cenario c, Guid mensagemId, string porque)
    {
        await using var db = Contexto(c.Empresa);
        var linha = await db.AtendimentoMensagens.AsNoTracking().SingleAsync(m => m.Id == mensagemId);
        linha.AguardaClienteDesde.Should().NotBeNull(porque);
    }

    private async Task<int> LinhasComExternoIdAsync(Cenario c, string wamid)
    {
        await using var db = Contexto(c.Empresa);
        return await db.AtendimentoMensagens.AsNoTracking().CountAsync(m => m.EmpresaId == c.Empresa && m.ExternoId == wamid);
    }

    [SkippableFact]
    public async Task ReenvioForaDaJanela_EcoDoModeloAntesDaGravacao_MensagemEsperaOClienteEOModeloNaoSaiDeNovo()
    {
        var c = await SemearAsync(ultimaEntrada: DateTime.UtcNow.AddDays(-2));
        var falhou = await FalhadaAsync(c);
        var wamids = new List<string>();
        await using var db = Contexto(c.Empresa);

        await ReenviarComModeloDeRetomada(db, CanalComEco(c, wamids), c.Empresa).ExecuteAsync(c.Empresa, c.ConversaId, falhou.Id);

        await EsperaOClienteAsync(c, falhou.Id, "o modelo saiu: sem isso o job manda o modelo de novo ao cliente");
        (await LinhasComExternoIdAsync(c, wamids.Single())).Should().Be(1);
    }

    /// <summary>O webhook do eco sem conversa aberta: trava o contato, abre a conversa nova com o eco e segura o commit.</summary>
    private async Task<(Func<Task> Liberar, string Wamid)> WebhookAbrindoConversaNovaAsync(Cenario c)
    {
        var wamid = "wpp:sessao:" + Guid.NewGuid().ToString("N");
        var webhook = Contexto(c.Empresa);
        var tx = await webhook.Database.BeginTransactionAsync();
        await new ConversaRepository(webhook).TravarContatoAsync(c.Empresa, Contato);
        var nova = Conversa.Abrir(c.Empresa, Contato, DateTime.UtcNow, "Maria", c.ClienteId);
        webhook.AtendimentoConversas.Add(nova);
        webhook.AtendimentoMensagens.Add(Mensagem.Saida(c.Empresa, nova.Id, AutorMensagem.Dona, DateTime.UtcNow,
            TipoConteudoMensagem.Texto, "Seu bolo saiu", wamid));
        await webhook.SaveChangesAsync();
        return (async () => { await tx.CommitAsync(); await tx.DisposeAsync(); await webhook.DisposeAsync(); }, wamid);
    }

    [SkippableFact]
    public async Task Reenvio_ConversaDeDestinoEncerradaEWebhookAbrindoConversaNova_AUniaoEsperaOContato()
    {
        var c = await SemearAsync(encerrada: true);
        var falhou = await FalhadaAsync(c);
        var (liberar, wamid) = await WebhookAbrindoConversaNovaAsync(c);
        await using var db = Contexto(c.Empresa);

        var resultado = await AguardarTravaELiberarAsync(
            Reenviar(db, CanalQueDevolve(wamid)).ExecuteAsync(c.Empresa, c.ConversaId, falhou.Id), liberar);

        resultado.Status.Should().NotBe(StatusMensagem.Falhou, "o eco ainda sem commit não derruba o reenvio no índice único");
        (await LinhasComExternoIdAsync(c, wamid)).Should().Be(1);
    }

    [SkippableFact]
    public async Task ReenvioForaDaJanela_ConversaEncerradaEWebhookAbrindoConversaNova_AGravacaoEsperaOContatoEUneNoEco()
    {
        var c = await SemearAsync(ultimaEntrada: DateTime.UtcNow.AddDays(-2), encerrada: true);
        var falhou = await FalhadaAsync(c);
        var (liberar, wamid) = await WebhookAbrindoConversaNovaAsync(c);
        await using var db = Contexto(c.Empresa);

        await AguardarTravaELiberarAsync(
            ReenviarComModeloDeRetomada(db, CanalQueDevolve(wamid), c.Empresa).ExecuteAsync(c.Empresa, c.ConversaId, falhou.Id), liberar);

        await EsperaOClienteAsync(c, falhou.Id, "o eco ainda sem commit não derruba o reenvio no índice único");
        (await LinhasComExternoIdAsync(c, wamid)).Should().Be(1);
    }

    [SkippableFact]
    public async Task EcoDoCelular_SemConversaAberta_EsperaATravaDoContatoDoEnvioDoSistema()
    {
        var c = await SemearAsync(encerrada: true);
        var wamid = "wpp:sessao:" + Guid.NewGuid().ToString("N");
        var sistema = Contexto(c.Empresa);
        var tx = await sistema.Database.BeginTransactionAsync();
        await new ConversaRepository(sistema).TravarContatoAsync(c.Empresa, Contato);
        Func<Task> liberar = async () => { await tx.CommitAsync(); await tx.DisposeAsync(); await sistema.DisposeAsync(); };
        await using var db = Contexto(c.Empresa);

        var processado = await AguardarTravaELiberarAsync(WebhookDoEco(db, c.Empresa).ExecuteAsync(PayloadEco(wamid)), liberar);

        processado.Should().BeTrue();
        (await LinhasComExternoIdAsync(c, wamid)).Should().Be(1);
    }

    private static ProcessarEventoWhatsAppUseCase WebhookDoEco(EasyStockDbContext db, Guid empresaId)
    {
        var empresa = Empresa.Criar("Casa da Baba Eco", "11111111000191");
        empresa.Id = empresaId;
        var empresas = Substitute.For<IEmpresaRepository>();
        empresas.GetByWhatsAppPhoneNumberIdAsync(PhoneNumberId, Arg.Any<CancellationToken>()).Returns(empresa);
        var flags = Substitute.For<ITenantFeatureFlagRepository>();
        flags.ListarAtivasAsync(empresaId, Arg.Any<CancellationToken>()).Returns(new[] { FeatureCatalogo.ModuloAtendimento });
        var conversas = new ConversaRepository(db);
        var canal = Substitute.For<ICanalMensageria>();
        canal.Canal.Returns(CanalConversa.WhatsApp);
        return new ProcessarEventoWhatsAppUseCase(
            empresas, flags, Substitute.For<IConfiguracaoAtendimentoRepository>(), conversas,
            new WebhookRecebidoRepository(db), Substitute.For<IQueueService>(),
            Substitute.For<IOperacaoEventPublisher>(), Substitute.For<ITenantContextAccessor>(), db,
            new IdentificarClientePorTelefoneUseCase(new ClienteRepository(db),
                Substitute.For<IClienteStorefrontRepository>(), Substitute.For<IVinculoClienteConversaRepository>(),
                NullLogger<IdentificarClientePorTelefoneUseCase>.Instance),
            new OptOutPorPalavra(Substitute.For<IConsentimentoContatoRepository>(), conversas, new ResolvedorCanal([canal]),
                db, NullLogger<OptOutPorPalavra>.Instance),
            Substitute.For<IEscaladorConversa>(), TimeProvider.System, NullLogger<ProcessarEventoWhatsAppUseCase>.Instance);
    }

    private const string PhoneNumberId = "pn-eco-envios";

    private static string PayloadEco(string wamid) => """
        {"entry":[{"changes":[{"field":"smb_message_echoes","value":{
            "messaging_product":"whatsapp",
            "metadata":{"display_phone_number":"551192703281","phone_number_id":"__PHONE__"},
            "message_echoes":[{"from":"551192703281","to":"__WAID__","id":"__WAMID__","timestamp":"1700000100","type":"text","text":{"body":"[modelo]"}}]
        }}]}]}
        """
        .Replace("__PHONE__", PhoneNumberId).Replace("__WAID__", Contato).Replace("__WAMID__", wamid);

    /// <summary>Cada envio devolve o eco numa conversa nova, aberta no primeiro envio, depois de concluída a original (#3838).</summary>
    private ICanalMensageria CanalComEcosNaConversaNova(Cenario c, List<string> wamids, List<Guid> novas)
    {
        var canal = Substitute.For<ICanalMensageria>();
        canal.Canal.Returns(CanalConversa.WhatsApp);
        async Task<string> Eco(string texto)
        {
            var wamid = "wpp:sessao:" + Guid.NewGuid().ToString("N");
            await using var db = Contexto(c.Empresa);
            if (novas.Count == 0)
            {
                (await db.AtendimentoConversas.SingleAsync(x => x.Id == c.ConversaId)).Encerrar(DateTime.UtcNow);
                var nova = Conversa.Abrir(c.Empresa, Contato, DateTime.UtcNow, "Maria", c.ClienteId);
                db.AtendimentoConversas.Add(nova);
                novas.Add(nova.Id);
            }
            db.AtendimentoMensagens.Add(Mensagem.Saida(c.Empresa, novas[0], AutorMensagem.Dona, DateTime.UtcNow,
                TipoConteudoMensagem.Texto, texto, wamid));
            await db.SaveChangesAsync();
            wamids.Add(wamid);
            return wamid;
        }
        canal.EnviarTextoAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(ci => Eco(ci.ArgAt<string>(1)));
        canal.EnviarImagemAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(ci => Eco(ci.ArgAt<string?>(2) ?? "[imagem]"));
        canal.EnviarModeloAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns(_ => Eco("[modelo]"));
        return canal;
    }

    [SkippableFact]
    public async Task CobrancaPix_DoisBaloes_EcosNaConversaNova_AConversaNovaFicaEncerradaEOConsoleEAvisado()
    {
        var c = await SemearAsync();
        var wamids = new List<string>();
        var novas = new List<Guid>();
        var eventos = Substitute.For<IOperacaoEventPublisher>();
        await using var db = Contexto(c.Empresa);
        var pix = Pix(db, c, CanalComEcosNaConversaNova(c, wamids, novas), balaoes: true, out var pedido, eventos);

        (await pix.EnviarAsync(AvisoPix(c, pedido), DateTime.UtcNow, null)).Should().BeTrue();

        wamids.Should().HaveCount(2);
        (await LinhasAsync(c)).Select(l => l.ExternoId).Should().BeEquivalentTo(wamids, "os dois ecos vieram para a conversa da saída");
        (await LinhasAsync(c, novas.Single())).Should().BeEmpty();
        (await EstaAbertaAsync(c, novas.Single())).Should().BeFalse("a 2ª saída enxerga a 1ª já movida e fecha a conversa vazia");
        await eventos.Received().PublicarAsync(EventosOperacao.ConversaAtualizada, c.Empresa,
            Arg.Is<object>(o => ((ConversaAtualizadaOperacao)o).ConversaId == novas.Single()), Arg.Any<CancellationToken>());
    }

    [SkippableFact]
    public async Task EcoDoCelular_ConversaLidaFechouNoMeioDaEspera_EcoNaoVaiParaAConversaEncerrada()
    {
        var c = await SemearAsync();
        var wamid = "wpp:sessao:" + Guid.NewGuid().ToString("N");
        var outra = Contexto(c.Empresa);
        var tx = await outra.Database.BeginTransactionAsync();
        await new ConversaRepository(outra).TravarContatoAsync(c.Empresa, Contato);
        (await outra.AtendimentoConversas.SingleAsync(x => x.Id == c.ConversaId)).Encerrar(DateTime.UtcNow);
        await outra.SaveChangesAsync();
        Func<Task> liberar = async () => { await tx.CommitAsync(); await tx.DisposeAsync(); await outra.DisposeAsync(); };
        await using var db = Contexto(c.Empresa);

        await AguardarTravaELiberarAsync(WebhookDoEco(db, c.Empresa).ExecuteAsync(PayloadEco(wamid)), liberar);

        await using var conferir = Contexto(c.Empresa);
        var eco = await conferir.AtendimentoMensagens.AsNoTracking().SingleAsync(m => m.ExternoId == wamid);
        eco.ConversaId.Should().NotBe(c.ConversaId, "a conversa que o sistema encerrou não recebe mensagem real");
        (await EstaAbertaAsync(c, eco.ConversaId)).Should().BeTrue();
    }

    [SkippableFact]
    public async Task EcoDoCelular_ConversaAbertaNoMeioDaEspera_GravaNaConversaAbertaSobATrava()
    {
        // #2915: com cadastro para o telefone do eco, o eco espera a trava e grava na conversa aberta que surgiu nela.
        var c = await SemearAsync(encerrada: true);
        var wamid = "wpp:sessao:" + Guid.NewGuid().ToString("N");
        var outra = Contexto(c.Empresa);
        var tx = await outra.Database.BeginTransactionAsync();
        await new ConversaRepository(outra).TravarContatoAsync(c.Empresa, Contato);
        var aberta = Conversa.Abrir(c.Empresa, Contato, DateTime.UtcNow, "Maria", c.ClienteId);
        outra.AtendimentoConversas.Add(aberta);
        await outra.SaveChangesAsync();
        Func<Task> liberar = async () => { await tx.CommitAsync(); await tx.DisposeAsync(); await outra.DisposeAsync(); };
        await using var db = Contexto(c.Empresa);

        await AguardarTravaELiberarAsync(WebhookDoEco(db, c.Empresa).ExecuteAsync(PayloadEco(wamid)), liberar);

        await using var conferir = Contexto(c.Empresa);
        var eco = await conferir.AtendimentoMensagens.AsNoTracking().SingleAsync(m => m.ExternoId == wamid);
        eco.ConversaId.Should().Be(aberta.Id, "o eco entra na conversa aberta, não na encerrada");
        eco.Autor.Should().Be(AutorMensagem.Dona);
        eco.Direcao.Should().Be(DirecaoMensagem.Saida);
    }
}
