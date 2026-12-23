using System.Text.Json;
using EasyStock.Application.Ports.Output.Atendimento;
using EasyStock.Application.Ports.Output.Notifications;
using EasyStock.Application.Ports.Output.Pdf;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Ports.Output.Persistence.Pagamentos;
using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Application.Ports.Output.Storage;
using EasyStock.Application.Services.Atendimento;
using EasyStock.Application.Services.Notifications.Anexos;
using EasyStock.Application.Services.Pedidos;
using EasyStock.Application.Tests.Helpers;
using EasyStock.Application.UseCases.Atendimento.Avisos;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Entities.Pagamentos;
using EasyStock.Domain.Entities.Storefront;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Domain.Sales;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using StorefrontEntity = EasyStock.Domain.Entities.Storefront.Storefront;

namespace EasyStock.Application.Tests.UseCases.Atendimento.Avisos;

/// <summary>#3538 (C1): o recibo do pedido ao cliente, em PDF, uma vez só e sem dizer "Pago" a quem ainda deve.</summary>
public sealed class EnviarReciboClienteUseCaseTests
{
    private static readonly DateTime Agora = new(2026, 11, 30, 15, 0, 0, DateTimeKind.Utc);

    private sealed class Relogio : TimeProvider
    {
        public DateTime Instante { get; set; } = Agora;
        public override DateTimeOffset GetUtcNow() => new(Instante, TimeSpan.Zero);
    }

    private sealed class Cenario
    {
        public Guid EmpresaId { get; } = Guid.NewGuid();
        public Cliente Cliente { get; }
        public Pedido Pedido { get; }
        public Conversa Conversa { get; }
        public ICanalMensageria Canal { get; }
        public INotificadorService Notificador { get; } = Substitute.For<INotificadorService>();
        public IRemetenteWhatsApp Remetente { get; } = Substitute.For<IRemetenteWhatsApp>();
        public Relogio Relogio { get; } = new();
        public List<PedidoEvento> Eventos { get; } = [];
        public List<Mensagem> Gravadas { get; } = [];
        public List<CobrancaPedido> Cobrancas { get; } = [];
        public List<ConsentimentoContato> Consentimentos { get; } = [];
        public IEmpresaRepository Empresas { get; } = Substitute.For<IEmpresaRepository>();
        public ResumoPedidoDto? Resumo { get; private set; }
        public Func<Task<string>> Envio { get; set; } = () => Task.FromResult("wamid.pdf");
        public string Codigo => ResumoPedidoAtendimento.Codigo(Pedido.Id);
        public IConversaRepository Conversas { get; } = Substitute.For<IConversaRepository>();
        public IOperacaoEventPublisher Publisher { get; } = Substitute.For<IOperacaoEventPublisher>();
        private readonly EnviarReciboClienteUseCase _useCase;

        public Cenario(DateTime? ultimaEntrada = null, bool semModelo = false, Guid? donoDaConversa = null,
            string? vitrine = "Casa da Baba")
        {
            Cliente = Cliente.Criar(EmpresaId, "Maria Souza");
            Cliente.Telefone = "11999998888";
            Pedido = Pedido.Criar(EmpresaId, Cliente, origem: "whatsapp");
            Pedido.ClienteId = Cliente.Id;
            var item = new PedidoItem { Id = Guid.NewGuid(), PedidoId = Pedido.Id, Nome = "Lasanha Bolonhesa", Quantidade = 2, PrecoUnitario = 30m };
            item.RecalcularSubtotal();
            Pedido.Itens.Add(item);
            Pedido.RecalcularTotal();
            Conversa = Conversa.Abrir(EmpresaId, "5511999998888", Agora.AddDays(-3), "Maria", donoDaConversa ?? Cliente.Id);
            Conversa.RegistrarEntrada(ultimaEntrada ?? Agora.AddMinutes(-5));

            Canal = semModelo ? Substitute.For<ICanalMensageria, ICanalSemModeloAprovado>() : Substitute.For<ICanalMensageria>();
            Canal.Canal.Returns(CanalConversa.WhatsApp);
            Canal.EnviarDocumentoAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
                .Returns(_ => Envio());
            Remetente.ObterSessaoWebAsync(Arg.Any<CancellationToken>()).Returns((CredencialWppConnect?)null);

            var unitOfWork = Substitute.For<IUnitOfWork>();
            unitOfWork.SetupExecuteInTransactionSemRetry<Conversa>().SetupExecuteInTransactionSemRetry<ReciboClienteResult?>().SetupExecuteInTransactionSemRetry<bool>();

            var conversas = Conversas;
            conversas.ObterAbertaPorContatoAsync(EmpresaId, CanalConversa.WhatsApp, Arg.Any<string>(), Arg.Any<CancellationToken>())
                .Returns(Conversa);
            conversas.DevolverAberta(Conversa);
            conversas.ObterAbertaPorClienteNoCanalAsync(EmpresaId, Cliente.Id, CanalConversa.WhatsApp, Arg.Any<CancellationToken>())
                .Returns(Conversa);
            conversas.AddMensagemAsync(Arg.Do<Mensagem>(Gravadas.Add), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);

            var pedidos = Substitute.For<IPedidoRepository>();
            pedidos.GetByIdWithDetailsAsync(EmpresaId, Pedido.Id).Returns(Pedido);
            pedidos.GetByIdAsync(EmpresaId, Pedido.Id).Returns(Pedido);
            pedidos.AddEventoAsync(Arg.Do<PedidoEvento>(Eventos.Add)).Returns(Task.CompletedTask);
            pedidos.GetEventosAsync(Pedido.Id, Arg.Any<int>()).Returns(_ => Task.FromResult<IEnumerable<PedidoEvento>>(Eventos.ToList()));
            var trava = Substitute.For<IPedidoStorefrontRepository>();
            trava.GetForUpdateAsync(EmpresaId, Pedido.Id, Arg.Any<CancellationToken>()).Returns(Pedido);

            var clientes = Substitute.For<IClienteRepository>();
            clientes.GetByIdAsync(EmpresaId, Cliente.Id).Returns(Cliente);
            var consentimentos = Substitute.For<IConsentimentoContatoRepository>();
            consentimentos.ListarDoClienteAsync(EmpresaId, Cliente.Id, Arg.Any<CancellationToken>()).Returns(Consentimentos);
            var cobrancas = Substitute.For<ICobrancaPedidoRepository>();
            cobrancas.ListarDoPedidoAsync(EmpresaId, Pedido.Id, Arg.Any<CancellationToken>()).Returns(Cobrancas);

            var janela = JanelaEntrega.Criar(Guid.NewGuid(), 3, new TimeOnly(14, 0), new TimeOnly(18, 0), 10, "Tarde");
            var vaga = VagaOcupada.Ocupar(janela.Id, new DateOnly(2026, 12, 2), Pedido.Id);
            var vagas = Substitute.For<IVagaOcupadaRepository>();
            vagas.GetByPedidoIdsAsync(Arg.Any<Guid>(), Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>())
                .Returns(new Dictionary<Guid, (VagaOcupada Vaga, JanelaEntrega Janela)> { [Pedido.Id] = (vaga, janela) });
            var storefronts = Substitute.For<IStorefrontRepository>();
            storefronts.GetByEmpresaAsync(EmpresaId, Arg.Any<CancellationToken>())
                .Returns(vitrine is null ? null : StorefrontEntity.Criar(EmpresaId, "loja", vitrine, 0m));

            var renderizador = Substitute.For<IRenderizadorPdfPedido>();
            renderizador.RenderizarComprovanteAsync(Arg.Do<ResumoPedidoDto>(r => Resumo = r), Arg.Any<DateTime?>(), Arg.Any<CancellationToken>())
                .Returns(new AnexoGerado([0x25, 0x50, 0x44, 0x46], "application/pdf", "pdf"));
            var armazenamento = Substitute.For<IFileStorage>();
            armazenamento.UploadAsync(Arg.Any<FileUploadRequest>(), Arg.Any<CancellationToken>())
                .Returns(new StoredFileResult("k", "https://loja.exemplo/privado/k", "application/pdf", 4));
            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["App:BaseUrl"] = "https://loja.exemplo" }).Build();

            var politica = new PoliticaEnvioCliente(consentimentos);
            var saldos = new SaldoFinanceiroPedido(pedidos, Substitute.For<IEstornoOnlineRepository>(),
                Substitute.For<ICreditoClienteComandaRepository>(), Substitute.For<IContaReceberRepository>());
            _useCase = new EnviarReciboClienteUseCase(pedidos, trava, clientes, cobrancas, vagas, storefronts, Empresas, conversas, saldos,
                politica, new ConversaWhatsAppDoCliente(conversas, unitOfWork, Relogio), new ResolvedorCanal([Canal]),
                unitOfWork, config, Relogio, NullLogger<EnviarReciboClienteUseCase>.Instance,
                new PublicadorDocumentoPedido(renderizador, armazenamento, config), Remetente, Publisher);
        }

        public void Pagar(decimal valor) =>
            Pedido.Pagamentos.Add(new PedidoPagamento { Id = Guid.NewGuid(), PedidoId = Pedido.Id, Valor = valor });

        public void CobrarOnline() => Cobrancas.Add(CobrancaPedido.CriarOnline(EmpresaId, Pedido.Id, 60m, "ref-1",
            "https://pagamento.exemplo/1", Agora.AddMinutes(30), 1, Agora));

        public Task<ReciboClienteResult?> EnviarAsync() => _useCase.ExecuteAsync(EmpresaId, Pedido.Id, Guid.NewGuid());

        public Cenario ComEmpresa(string? fantasia)
        {
            Empresas.GetByIdAsync(EmpresaId)
                .Returns(new Empresa { Id = EmpresaId, Nome = "Razão Social Ltda", NomeFantasia = fantasia });
            return this;
        }

        public string TextoDaFila()
        {
            using var payload = JsonDocument.Parse((string)Notificador.ReceivedCalls().Single().GetArguments()[2]!);
            return payload.RootElement.GetProperty("mensagem").GetString()!;
        }

        public int Envios() => Canal.ReceivedCalls().Count(c => c.GetMethodInfo().Name.StartsWith("Enviar", StringComparison.Ordinal));
    }

    private static async Task RecusaCom(Cenario c, string codigo) =>
        (await FluentActions.Awaiting(c.EnviarAsync).Should().ThrowAsync<ReciboClienteRecusadoException>())
            .Which.Codigo.Should().Be(codigo);

    [Fact]
    public async Task PedidoQuitado_MandaOPdfComALegendaERegistraNaConversa()
    {
        var c = new Cenario();
        c.Pagar(60m);

        var resultado = await c.EnviarAsync();

        resultado.Should().Be(new ReciboClienteResult("enviado", true, c.Conversa.Id));
        await c.Canal.Received(1).EnviarDocumentoAsync("5511999998888", "https://loja.exemplo/privado/k",
            $"Comprovante-{c.Codigo}.pdf", Arg.Any<string?>(), Arg.Any<CancellationToken>());
        var mensagem = c.Gravadas.Should().ContainSingle().Subject;
        mensagem.TipoConteudo.Should().Be(TipoConteudoMensagem.Documento);
        mensagem.Status.Should().Be(StatusMensagem.Enviada);
        mensagem.Texto.Should().ContainAll("Olá, Maria!", "Baba", c.Codigo, "02/12/2026, Tarde", "60,00", "Pagamento: confirmado");
        mensagem.Texto!.Length.Should().BeLessThanOrEqualTo(1024);
        c.Resumo!.SituacaoPagamento.Should().Be(new SituacaoPagamentoDto(0m));
        c.Resumo.Entrega.Should().Be("02/12/2026, Tarde");
        c.Eventos.Should().ContainSingle(e => e.Tipo == "recibo_cliente");
    }

    /// <summary>#3877: o recibo repassa <c>eventos</c>; sem isso a conversa que o eco deixou vazia (#3838) seguiria na lista do console.</summary>
    [Fact]
    public async Task EcoEmOutraConversaQueFicouVazia_AvisaOConsoleDaEncerrada()
    {
        var c = new Cenario();
        c.Pagar(60m);
        var doEco = Conversa.Abrir(c.EmpresaId, "5511999998888", Agora.AddMinutes(-1), "Maria");
        var eco = Mensagem.Saida(c.EmpresaId, doEco.Id, AutorMensagem.Dona, Agora, TipoConteudoMensagem.Documento, null, "wamid.pdf");
        c.Conversas.ObterMensagemPorExternoIdAsync(c.EmpresaId, "wamid.pdf", Arg.Any<CancellationToken>()).Returns(eco);
        c.Conversas.ObterPorIdComLockAsync(c.EmpresaId, doEco.Id, Arg.Any<CancellationToken>()).Returns(doEco);
        c.Conversas.ExisteOutraMensagemAsync(c.EmpresaId, doEco.Id, eco.Id, Arg.Any<CancellationToken>()).Returns(false);

        (await c.EnviarAsync())!.Situacao.Should().Be("enviado");

        doEco.EstaAberta.Should().BeFalse();
        await c.Publisher.Received(1).PublicarAsync(EventosOperacao.ConversaAtualizada, c.EmpresaId,
            Arg.Is<ConversaAtualizadaOperacao>(e => e.ConversaId == doEco.Id), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PedidoNaEntrega_DizQuantoFaltaESemSeloDePago()
    {
        var c = new Cenario();
        c.Cobrancas.Add(CobrancaPedido.CriarNaEntrega(c.EmpresaId, c.Pedido.Id, 60m, Agora));

        (await c.EnviarAsync())!.Situacao.Should().Be("enviado");

        c.Resumo!.SituacaoPagamento.Should().Be(new SituacaoPagamentoDto(60m));
        c.Resumo.Pago.Should().BeFalse();
        c.Gravadas.Single().Texto.Should().Contain("a pagar na entrega").And.NotContain("confirmado");
    }

    [Fact]
    public async Task CobrancaOnlinePendente_RecusaPorqueOLinkJaVaiNoResumo()
    {
        var c = new Cenario();
        c.CobrarOnline();

        await RecusaCom(c, "pagamento_pendente");

        c.Envios().Should().Be(0);
        c.Eventos.Should().BeEmpty();
    }

    [Fact]
    public async Task PedidoQuitadoComLinkSobrando_Recebe()
    {
        var c = new Cenario();
        c.CobrarOnline();
        c.Pagar(60m);

        (await c.EnviarAsync())!.Situacao.Should().Be("enviado");
    }

    [Theory]
    [InlineData("sem_celular")]
    [InlineData("cliente_bloqueado")]
    [InlineData("whatsapp_revogado")]
    [InlineData("pedido_cancelado")]
    [InlineData("pedido_rascunho")]
    [InlineData("celular_de_outro_cliente")]
    public async Task Recusa_NaoEnviaNemReserva(string codigo)
    {
        var c = new Cenario(donoDaConversa: codigo == "celular_de_outro_cliente" ? Guid.NewGuid() : null);
        if (codigo == "sem_celular") c.Cliente.Telefone = "1133334444";
        if (codigo == "cliente_bloqueado") c.Cliente.Bloquear("teste", Agora);
        if (codigo == "pedido_cancelado") c.Pedido.Cancelar();
        if (codigo == "pedido_rascunho")
        {
            c.Pedido.Status = StatusPedidoMapper.Rascunho;
            c.Pagar(60m); // pago ou não, rascunho não tem recibo
        }
        if (codigo == "whatsapp_revogado")
            c.Consentimentos.Add(ConsentimentoContato.Registrar(c.EmpresaId, c.Cliente.Id, CanalConversa.WhatsApp,
                FinalidadeContato.Transacional, SituacaoConsentimento.Revogado, "teste", Agora));

        await RecusaCom(c, codigo);

        c.Envios().Should().Be(0);
        c.Eventos.Should().BeEmpty();
    }

    /// <summary>#3538: quem assina é a loja do pedido; sem vitrine, vale o nome da empresa, como nos impressos.</summary>
    [Theory]
    [InlineData("Empório Teste", null, "Empório Teste")]
    [InlineData(null, "Cantina da Praça", "Cantina da Praça")]
    [InlineData(null, "  ", "Razão Social Ltda")]
    public async Task Mensagem_AssinaComONomeDaLoja(string? vitrine, string? fantasia, string esperado)
    {
        var c = new Cenario(vitrine: vitrine).ComEmpresa(fantasia);

        await c.EnviarAsync();

        c.Gravadas.Single().Texto.Should().Contain($"Aqui é da loja {esperado}.").And.NotContain("Baba");
        c.Resumo!.NomeLoja.Should().Be(esperado);
    }

    [Fact]
    public async Task SemNomeDeLoja_AMensagemNaoAssinaPorNinguem()
    {
        var c = new Cenario(vitrine: null);

        await c.EnviarAsync();

        c.Gravadas.Single().Texto.Should().StartWith("Olá, Maria! Este é o recibo do seu pedido").And.NotContain("Aqui é");
    }

    [Fact]
    public async Task SegundoPedidoDeEnvio_NaoDuplica()
    {
        var c = new Cenario();

        await c.EnviarAsync();
        var segundo = await c.EnviarAsync();

        segundo.Should().Be(new ReciboClienteResult("ja_enviado", true, c.Conversa.Id));
        c.Envios().Should().Be(1);
        c.Eventos.Should().ContainSingle();
    }

    [Fact]
    public async Task EnquantoOPrimeiroEnvia_OSegundoEsperaEDepoisViraIncerto()
    {
        var c = new Cenario();
        var canal = new TaskCompletionSource<string>();
        c.Envio = () => canal.Task;

        var primeiro = c.EnviarAsync();
        (await c.EnviarAsync())!.Situacao.Should().Be("em_andamento");
        c.Relogio.Instante = Agora.AddMinutes(10);
        (await c.EnviarAsync())!.Situacao.Should().Be("incerto");
        canal.SetResult("wamid.pdf");

        (await primeiro)!.Situacao.Should().Be("enviado");
        c.Envios().Should().Be(1);
    }

    [Fact]
    public async Task EnvioIncerto_MantemAReserva()
    {
        var c = new Cenario();
        c.Envio = () => throw new TimeoutException();

        (await c.EnviarAsync()).Should().Be(new ReciboClienteResult("incerto", false, c.Conversa.Id));
        (await c.EnviarAsync())!.Situacao.Should().Be("incerto");

        c.Envios().Should().Be(1);
        c.Eventos.Should().ContainSingle(e => e.Tipo == "recibo_cliente");
    }

    [Fact]
    public async Task FalhaDefinitiva_LiberaParaTentarDeNovo()
    {
        var c = new Cenario();
        c.Envio = () => throw new InvalidOperationException("recusado pelo canal");

        await RecusaCom(c, "canal_indisponivel");
        c.Eventos.Should().ContainSingle(e => e.Tipo == "recibo_cliente_falhou");
        c.Gravadas.Should().BeEmpty();

        c.Envio = () => Task.FromResult("wamid.pdf");
        (await c.EnviarAsync())!.Situacao.Should().Be("enviado");
    }

    [Fact]
    public async Task ForaDaJanelaNoCanalOficial_RecusaSemEnfileirarNada()
    {
        var c = new Cenario(ultimaEntrada: Agora.AddHours(-30));

        var act = () => c.EnviarAsync();

        (await act.Should().ThrowAsync<ReciboClienteRecusadoException>())
            .Which.Codigo.Should().Be(ReciboClienteRecusadoException.CanalIndisponivel);
        c.Envios().Should().Be(0);
        c.Notificador.ReceivedCalls().Should().BeEmpty("sem atendimento automático, o recibo não vai pela fila");
    }

    [Fact]
    public async Task SemConversaAbertaNoCanalOficial_RecusaSemDeixarConversaVazia()
    {
        var c = new Cenario();
        c.Conversas.ObterAbertaPorContatoAsync(default, default, default!, default).ReturnsForAnyArgs((Conversa?)null);
        c.Conversas.ObterAbertaPorContatoComLockAsync(default, default, default!, default).ReturnsForAnyArgs((Conversa?)null);

        await RecusaCom(c, "canal_indisponivel");

        await c.Conversas.DidNotReceiveWithAnyArgs().AddAsync(default!, default);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ForaDaJanelaPelaPonte_MandaDireto(bool canalSemModelo)
    {
        var c = new Cenario(ultimaEntrada: Agora.AddHours(-30), semModelo: canalSemModelo);
        if (!canalSemModelo)
            c.Remetente.ObterSessaoWebAsync(Arg.Any<CancellationToken>()).Returns(new CredencialWppConnect("ez-sessao", "token-de-teste"));

        (await c.EnviarAsync())!.Situacao.Should().Be("enviado");

        c.Envios().Should().Be(1);
        c.Notificador.ReceivedCalls().Should().BeEmpty();
    }

    [Fact]
    public async Task PedidoDeOutraEmpresa_NaoExiste()
    {
        var c = new Cenario();
        c.Pedido.EmpresaId = Guid.NewGuid();

        (await c.EnviarAsync()).Should().BeNull();

        c.Envios().Should().Be(0);
    }
}
