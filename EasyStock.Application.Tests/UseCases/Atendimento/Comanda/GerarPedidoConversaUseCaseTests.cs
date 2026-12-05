using System.Text.Json;
using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Atendimento;
using EasyStock.Application.Ports.Output.Integration;
using EasyStock.Application.Ports.Output.Notifications;
using EasyStock.Application.Ports.Output.Pagamentos;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Ports.Output.Persistence.Pagamentos;
using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Application.Services.Atendimento;
using EasyStock.Application.Services.Storefront;
using EasyStock.Application.Tests.Helpers;
using EasyStock.Application.Tests.Services.Storefront;
using EasyStock.Application.Tests.UseCases.Pedidos.Cobranca;
using EasyStock.Application.UseCases.Atendimento;
using EasyStock.Application.UseCases.Atendimento.Comanda;
using EasyStock.Application.UseCases.Atendimento.Inbox;
using EasyStock.Application.UseCases.Pedidos.Cobranca;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Entities.Pagamentos;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Domain.Enums.Notifications;
using EasyStock.Domain.Sales;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute.ExceptionExtensions;
using PrazosOptions = EasyStock.Application.Services.Notifications.PrazosOptions;
using EasyStock.Domain.ValueObjects;
using Microsoft.Extensions.Options;
using EasyStock.Application.Ports.Output.Persistence.Operacao;
using EasyStock.Domain.Entities.Operacao;

namespace EasyStock.Application.Tests.UseCases.Atendimento.Comanda;

/// <summary>
/// F03 do console: a operadora fecha a comanda da conversa; o pedido nasce pelo caminho da conversa (S10),
/// a cobrança pela S11 e o resumo com o link sai ao cliente pelo canal da conversa.
/// </summary>
public class GerarPedidoConversaUseCaseTests
{
    private const string WaId = "5511999998888";

    private sealed class Cenario
    {
        public CheckoutCoreServiceTests.Cenario Checkout { get; } = new();
        public Cliente Cliente { get; }
        public IClienteRepository ClienteRepo { get; } = Substitute.For<IClienteRepository>();
        public Conversa Conversa { get; }
        public IConversaRepository ConversaRepo { get; } = Substitute.For<IConversaRepository>();
        public IPedidoRepository Pedidos { get; } = Substitute.For<IPedidoRepository>();
        public ICanalMensageria Canal { get; } = Substitute.For<ICanalMensageria>();
        public IMercadoPagoClient Mp { get; } = Substitute.For<IMercadoPagoClient>();
        public List<Mensagem> Mensagens { get; } = new();
        public List<CobrancaPedido> Cobrancas { get; } = new();
        public IUnitOfWork Uow { get; } = Substitute.For<IUnitOfWork>();
        public INotificadorService Notificador { get; } = Substitute.For<INotificadorService>();
        public List<(TipoEventoNotificacao Tipo, string Payload)> Fila { get; } = new();
        public List<Dictionary<string, string?>> AvisosEquipe { get; } = new();
        public IImpressaoPendenteRepository Impressoes { get; } = Substitute.For<IImpressaoPendenteRepository>();
        public GerarPedidoConversaUseCase UseCase { get; }
        public Guid EmpresaId => Checkout.Storefront.EmpresaId;

        public Cenario(bool comEndereco = true, bool janelaFechada = false, string cep = "01310-100")
        {
            Cliente = new Cliente { Id = Guid.NewGuid(), EmpresaId = EmpresaId, Nome = "Maria", Telefone = "(11) 99999-8888" };
            if (comEndereco)
                Cliente.Enderecos.Add(new ClienteEndereco { Id = Guid.NewGuid(), ClienteId = Cliente.Id, Cep = cep, Padrao = true });
            ClienteRepo.GetByIdWithDetailsAsync(EmpresaId, Cliente.Id).Returns(Cliente);
            ClienteRepo.GetByIdAsync(EmpresaId, Cliente.Id).Returns(Cliente);

            var agora = DateTime.UtcNow.AddDays(janelaFechada ? -2 : 0);
            Conversa = Conversa.Abrir(EmpresaId, WaId, agora.AddMinutes(-2), "Maria", Cliente.Id);
            Conversa.RegistrarEntrada(agora.AddMinutes(-1));
            ConversaRepo.ObterPorIdAsync(EmpresaId, Conversa.Id, Arg.Any<CancellationToken>()).Returns(Conversa);
            ConversaRepo.EspelharLeituraComLock();
            ConversaRepo.When(r => r.AddMensagemAsync(Arg.Any<Mensagem>(), Arg.Any<CancellationToken>()))
                .Do(ci => Mensagens.Add(ci.Arg<Mensagem>()));

            Canal.Canal.Returns(CanalConversa.WhatsApp);
            Canal.EnviarTextoAsync(WaId, Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns("wamid.resumo");

            var cobrancaRepo = Substitute.For<ICobrancaPedidoRepository>();
            cobrancaRepo.ListarDoPedidoAsync(Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>())
                .Returns(_ => Cobrancas.ToList());
            cobrancaRepo.When(r => r.AddAsync(Arg.Any<CobrancaPedido>(), Arg.Any<CancellationToken>()))
                .Do(ci => Cobrancas.Add(ci.Arg<CobrancaPedido>()));

            Mp.CriarPreferenceAsync(Arg.Any<CriarPreferenceCommand>(), Arg.Any<CancellationToken>())
                .Returns(new PreferenceCriadaResult("pref-1", "https://mp.test/pref-1"));

            // Troca de forma (na entrega) trava o pedido recém-criado numa transação.
            Uow.SetupExecuteInTransactionSemRetry<(CobrancaPedidoResult, Guid?, string?, PedidoMudouStatusOperacao?, ImpressaoPendenteOperacao?)>();
            Checkout.PedidoRepo.GetForUpdateAsync(Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>())
                .Returns(ci => Checkout.PedidosAdicionados.FirstOrDefault(p => p.EmpresaId == ci.ArgAt<Guid>(0) && p.Id == ci.ArgAt<Guid>(1)));

            var aviso = new AvisoCobrancaConversa(ConversaRepo, new ResolvedorCanal([Canal]), Uow,
                NullLogger<AvisoCobrancaConversa>.Instance);
            var gerar = new GerarCobrancaPedidoUseCase(Pedidos, Checkout.StorefrontRepo, cobrancaRepo, Mp, Checkout.Servico(), Uow,
                TimeProvider.System, NullLogger<GerarCobrancaPedidoUseCase>.Instance);
            var trocar = new TrocarFormaPagamentoPedidoUseCase(Checkout.PedidoRepo, cobrancaRepo, gerar, aviso,
                Substitute.For<IPublicadorEventoIntegracao>(), Mp, Uow, TimeProvider.System,
                NullLogger<TrocarFormaPagamentoPedidoUseCase>.Instance, new EasyStock.Application.Services.Pedidos.CalculadoraInicioPrevistoPedido(Substitute.For<EasyStock.Application.Ports.Output.Persistence.IPrazoPreparoPedidoQueries>()), Substitute.For<IOperacaoEventPublisher>(), QuitacaoPedidoTeste.Criar(Substitute.For<IPedidoRepository>(), impressoes: Impressoes, notificador: Notificador),
                Substitute.For<IConferenciaPagamentoPedido>());

            // O núcleo lê o pedido em andamento do banco com a conversa travada (#1238).
            ConversaRepo.TravarParaPedidoAsync(EmpresaId, Conversa.Id, Arg.Any<CancellationToken>())
                .Returns(_ => Conversa.PedidoEmAndamentoId);

            // #2871: fora da janela de 24 h o resumo vai pela fila de avisos (modelo pedido_atualizado).
            Pedidos.GetByIdAsync(EmpresaId, Arg.Any<Guid>())
                .Returns(ci => Checkout.PedidosAdicionados.FirstOrDefault(p => p.Id == ci.ArgAt<Guid>(1)));
            Notificador.When(n => n.EnfileirarEventoAsync(Arg.Any<TipoEventoNotificacao>(), EmpresaId, Arg.Any<string>(),
                    Arg.Any<Guid?>(), Arg.Any<CancellationToken>(), Arg.Any<string?>()))
                .Do(ci =>
                {
                    // #3539: o aviso da equipe fica à parte dos avisos ao cliente.
                    var tipo = ci.ArgAt<TipoEventoNotificacao>(0);
                    if (tipo == TipoEventoNotificacao.AvisoEquipePedidoComCanhoto)
                        AvisosEquipe.Add(JsonSerializer.Deserialize<Dictionary<string, string?>>(ci.ArgAt<string>(2))!);
                    else Fila.Add((tipo, ci.ArgAt<string>(2)));
                });
            var avisoStatus = new AvisoStatusPedidoCliente(Pedidos, ClienteRepo, Substitute.For<IVagaOcupadaRepository>(),
                Substitute.For<IStorefrontRepository>(), new PoliticaEnvioCliente(Substitute.For<IConsentimentoContatoRepository>()),
                Notificador, Substitute.For<ITenantContextAccessor>(), NullLogger<AvisoStatusPedidoCliente>.Instance);

            UseCase = new GerarPedidoConversaUseCase(
                ConversaRepo, ClienteRepo,
                Checkout.CriarPedidoAtendimento(ConversaRepo, ClienteRepo, Uow, Pedidos),
                gerar, trocar, aviso, TimeProvider.System, new ResumoPedidoForaDaJanela(avisoStatus, Uow), Notificador, Uow,
                Options.Create(new PrazosOptions { ConsoleUrl = "https://console.teste/" }));
        }

        /// <summary>#3478: o desfazer relê o pedido numa transação própria.</summary>
        public void PrepararCompensacao()
        {
            Uow.SetupExecuteInTransactionSemRetry<bool>();
            Pedidos.GetByIdWithDetailsAsync(EmpresaId, Arg.Any<Guid>())
                .Returns(ci => Checkout.PedidosAdicionados.FirstOrDefault(p => p.Id == ci.ArgAt<Guid>(1)));
        }

        public GerarPedidoConversaInput Input(Guid? empresaId = null, string? forma = null) => new(
            EmpresaId: empresaId ?? EmpresaId,
            ConversaId: Conversa.Id,
            ClienteId: Cliente.Id,
            VinculoRevisao: Conversa.VinculoRevisao,
            Itens: new List<ItemPedidoCheckout> { new(Checkout.CardapioItemId, 2, "sem granulado") },
            JanelaId: Checkout.JanelaId,
            DataEntrega: Checkout.DataEntrega,
            Forma: forma);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ComandaElaboradaAntesDaCorrecaoRecusaTrocaDePessoaERevisaoAba(bool restaurarMesmaPessoa)
    {
        var c = new Cenario();
        var proposta = c.Input();
        var outra = new Cliente { Id = Guid.NewGuid(), EmpresaId = c.EmpresaId, Nome = "Outra pessoa" };
        outra.Enderecos.Add(new ClienteEndereco { Id = Guid.NewGuid(), ClienteId = outra.Id, Cep = "01310-100", Padrao = true });
        c.ClienteRepo.GetByIdWithDetailsAsync(c.EmpresaId, outra.Id).Returns(outra);
        c.Conversa.CorrigirVinculoCliente(null, proposta.VinculoRevisao);
        c.Conversa.CorrigirVinculoCliente(restaurarMesmaPessoa ? c.Cliente.Id : outra.Id, c.Conversa.VinculoRevisao);

        await c.UseCase.Invoking(u => u.ExecuteAsync(proposta)).Should().ThrowAsync<ContextoPedidoAtendimentoAlteradoException>();

        c.Checkout.PedidosAdicionados.Should().BeEmpty();
        c.Cobrancas.Should().BeEmpty();
        c.Mensagens.Should().BeEmpty();
        await c.Mp.DidNotReceiveWithAnyArgs().CriarPreferenceAsync(default!, default);
    }

    [Fact]
    public async Task CorrecaoAbaDepoisDaLeituraDaComandaAindaRecusaSobLock()
    {
        var c = new Cenario();
        var proposta = c.Input();
        var leituras = 0;
        c.ClienteRepo.GetByIdWithDetailsAsync(c.EmpresaId, c.Cliente.Id).Returns(_ =>
        {
            if (++leituras == 1)
            {
                c.Conversa.CorrigirVinculoCliente(null, proposta.VinculoRevisao);
                c.Conversa.CorrigirVinculoCliente(c.Cliente.Id, c.Conversa.VinculoRevisao);
            }
            return c.Cliente;
        });

        await c.UseCase.Invoking(u => u.ExecuteAsync(proposta)).Should().ThrowAsync<ContextoPedidoAtendimentoAlteradoException>();

        await c.ConversaRepo.Received().ObterPorIdComLockAsync(c.EmpresaId, c.Conversa.Id, Arg.Any<CancellationToken>());
        c.Checkout.PedidosAdicionados.Should().BeEmpty();
        c.Cobrancas.Should().BeEmpty();
        await c.Mp.DidNotReceiveWithAnyArgs().CriarPreferenceAsync(default!, default);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Geracao_explicita_sem_envio_cria_cobranca_sem_mensagem_nem_falha(bool janelaFechada)
    {
        var c = new Cenario(janelaFechada: janelaFechada);
        var resultado = await c.UseCase.ExecuteAsync(c.Input() with { EnviarAoCliente = false });

        resultado.Cobranca!.LinkPagamento.Should().Be("https://mp.test/pref-1");
        resultado.EnviadoAoCliente.Should().BeFalse();
        c.Conversa.PedidoEmAndamentoId.Should().Be(resultado.PedidoId);
        c.Cobrancas.Should().ContainSingle();
        c.Mensagens.Should().BeEmpty("gerar para copiar não é uma tentativa de envio");
        await c.Canal.DidNotReceiveWithAnyArgs().EnviarTextoAsync(default!, default!, default);
    }

    // #3499: a comanda da equipe tem só o teto técnico, na linha e na soma do mesmo prato.
    [Theory]
    [InlineData(new[] { 120 })]
    [InlineData(new[] { 60, 60 })]
    public async Task EquipeGeraPedidoAcimaDe99PorPrato(int[] quantidades)
    {
        var c = new Cenario();

        var resultado = await c.UseCase.ExecuteAsync(c.Input() with
        {
            Itens = quantidades.Select(q => new ItemPedidoCheckout(c.Checkout.CardapioItemId, q)).ToList(),
        });

        c.Checkout.PedidosAdicionados.Should().ContainSingle(p => p.Id == resultado.PedidoId);
        c.Checkout.ItensAdicionados.Where(i => i.CardapioItemId == c.Checkout.CardapioItemId)
            .Sum(i => i.Quantidade).Should().Be(120);
    }

    [Theory]
    [InlineData(new[] { 10_000 })]
    [InlineData(new[] { 5_000, 5_000 })]
    public async Task EquipeNaoPassaDoTetoTecnico(int[] quantidades)
    {
        var c = new Cenario();

        var agir = () => c.UseCase.ExecuteAsync(c.Input() with
        {
            Itens = quantidades.Select(q => new ItemPedidoCheckout(c.Checkout.CardapioItemId, q)).ToList(),
        });

        await agir.Should().ThrowAsync<EasyStock.Domain.Exceptions.RegraDeDominioVioladaException>().WithMessage("*até 9999.*");
        c.Checkout.PedidosAdicionados.Should().BeEmpty();
    }

    [Fact]
    public async Task CriaPedidoCobraEEnviaOLinkAoCliente()
    {
        var c = new Cenario();

        var resultado = await c.UseCase.ExecuteAsync(c.Input());

        c.Conversa.PedidoEmAndamentoId.Should().Be(resultado.PedidoId);
        resultado.Total.Should().Be(25m);
        resultado.Forma.Should().Be(TrocarFormaPagamentoPedidoUseCase.FormaOnline);
        resultado.Cobranca!.LinkPagamento.Should().Be("https://mp.test/pref-1");
        resultado.EnviadoAoCliente.Should().BeTrue();
        c.Cobrancas.Should().ContainSingle().Which.ConversaId.Should().Be(c.Conversa.Id);

        await c.Canal.Received(1).EnviarTextoAsync(WaId,
            Arg.Is<string>(t => t.Contains("2x Brigadeiro") && t.Contains("25,00") && t.Contains("https://mp.test/pref-1")),
            Arg.Any<CancellationToken>());
        var saida = c.Mensagens.Should().ContainSingle().Subject;
        saida.Direcao.Should().Be(DirecaoMensagem.Saida);
        saida.ExternoId.Should().Be("wamid.resumo");
    }

    // #2871: o cliente falou no WhatsApp pessoal da dona e a equipe registrou o pedido pelo Console. A conversa da
    // loja está fora da janela de 24 h (ou nunca teve mensagem): o resumo sai pela fila de avisos, no modelo
    // pedido_atualizado, numa linha só (a Meta recusa quebra de linha no parâmetro).
    [Fact]
    public async Task ForaDaJanela_ResumoVaiPelaFilaDeAvisosEmUmaLinha()
    {
        var c = new Cenario(janelaFechada: true);

        var resultado = await c.UseCase.ExecuteAsync(c.Input());

        resultado.ResumoNaFila.Should().BeTrue();
        resultado.EnviadoAoCliente.Should().BeFalse();
        var (tipo, payload) = c.Fila.Should().ContainSingle().Subject;
        tipo.Should().Be(TipoEventoNotificacao.ComandaAtualizada);
        using var json = JsonDocument.Parse(payload);
        var mensagem = json.RootElement.GetProperty("mensagem").GetString()!;
        mensagem.Should().StartWith("Resumo do seu pedido: 2x Brigadeiro")
            .And.Contain("Total: R$ 25,00")
            .And.Contain("https://mp.test/pref-1")
            .And.EndWith("Obrigado pelo pedido!")
            .And.NotContain("\n");
        mensagem.Length.Should().BeLessThanOrEqualTo(ResumoPedidoConversa.TamanhoMaximoEmUmaLinha);
        json.RootElement.GetProperty("telefone").GetString().Should().Be("+5511999998888");
        json.RootElement.GetProperty(EasyStock.Application.Services.Notifications.NotificadorService.ChaveIdempotenciaPayload).GetString()
            .Should().Be($"{resultado.PedidoId:N}|resumo");
        c.Mensagens.Should().BeEmpty("a mensagem entra no histórico quando o envio da fila sai");
        await c.Canal.DidNotReceiveWithAnyArgs().EnviarTextoAsync(default!, default!, default);
    }

    [Fact]
    public async Task DentroDaJanela_ResumoSaiNaConversaENaoVaiPelaFila()
    {
        var c = new Cenario();

        var resultado = await c.UseCase.ExecuteAsync(c.Input());

        resultado.EnviadoAoCliente.Should().BeTrue();
        resultado.ResumoNaFila.Should().BeFalse();
        c.Fila.Should().BeEmpty();
    }

    [Fact]
    public async Task Resumo_AgradeceNoFim()
    {
        var c = new Cenario();

        await c.UseCase.ExecuteAsync(c.Input());

        await c.Canal.Received(1).EnviarTextoAsync(WaId, Arg.Is<string>(t => t.EndsWith("\n\nObrigado pelo pedido!")),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ForaDaJanela_SemTelefone_RegistraFalhaComoAntes()
    {
        var c = new Cenario(janelaFechada: true);
        c.Cliente.Telefone = null;

        var resultado = await c.UseCase.ExecuteAsync(c.Input());

        resultado.ResumoNaFila.Should().BeFalse();
        resultado.EnviadoAoCliente.Should().BeFalse();
        c.Fila.Should().BeEmpty();
        c.Mensagens.Should().ContainSingle().Which.Status.Should().Be(StatusMensagem.Falhou);
    }

    // #1991-7 (#1989-6): o resumo que a atendente manda pelo console é dela, não "automática": autor humano e quem enviou.
    [Fact]
    public async Task ResumoEnviadoPeloConsole_GuardaQuemEnviou()
    {
        var c = new Cenario();
        var atendente = Guid.NewGuid();

        await c.UseCase.ExecuteAsync(c.Input() with { UsuarioId = atendente });

        var saida = c.Mensagens.Should().ContainSingle().Subject;
        saida.Autor.Should().Be(AutorMensagem.Dona);
        saida.EnviadaPorUsuarioId.Should().Be(atendente);
    }

    [Fact]
    public async Task ResumoSemUsuario_SegueDoSistema()
    {
        var c = new Cenario();

        await c.UseCase.ExecuteAsync(c.Input());

        var saida = c.Mensagens.Should().ContainSingle().Subject;
        saida.Autor.Should().Be(AutorMensagem.Sistema);
        saida.EnviadaPorUsuarioId.Should().BeNull();
    }

    // #3539: o registro avisa a equipe uma vez, com os dados do pedido e o link, também aguardando pagamento.
    [Theory]
    [InlineData("online", true, "link online")]
    [InlineData("na_entrega", false, "na entrega")]
    public async Task Registro_AvisaAEquipeUmaVezComDadosELink(string forma, bool aguardando, string pagamento)
    {
        var c = new Cenario();

        var resultado = await c.UseCase.ExecuteAsync(c.Input(forma: forma) with { Observacoes = "Interfone 12" });

        var aviso = c.AvisosEquipe.Should().ContainSingle().Subject;
        aviso["chaveIdempotencia"].Should().Be($"aviso-equipe-registro:{resultado.PedidoId:N}");
        aviso["numero"].Should().Be(CodigoCurto.De(resultado.PedidoId));
        aviso["cliente"].Should().Be("Maria");
        aviso["telefone"].Should().Contain("99999");
        aviso["itens"].Should().Contain("2x Brigadeiro").And.Contain("sem granulado");
        aviso["frete"].Should().StartWith("R$");
        aviso["total"].Should().Contain("25,00");
        aviso["endereco"].Should().NotBeNullOrWhiteSpace();
        aviso["entrega"].Should().Contain($"{c.Checkout.DataEntrega:dd/MM}").And.Contain(" às ");
        aviso["observacoes"].Should().Contain("Interfone 12");
        aviso["pagamento"].Should().Contain(pagamento);
        aviso["link"].Should().Be($"https://console.teste/#/cozinha/pedido/{resultado.PedidoId}");
        aviso.ContainsKey("aguardando").Should().Be(aguardando);
        // Aguardando pagamento também leva o total como a receber: modelo antigo (sem o ramo do registro) diz "a receber", nunca "pago".
        aviso.Should().ContainKey("aReceber");
        if (aguardando) aviso["aReceber"].Should().Be(aviso["total"]);
        // Na entrega o canhoto continua nascendo, agora sem o aviso antigo junto.
        await c.Impressoes.Received(aguardando ? 0 : 1).AddAsync(Arg.Any<ImpressaoPendente>(), Arg.Any<CancellationToken>());
    }

    // #3539: o caminho pelos casos de uso reais: a comanda registra o pedido online, o webhook do Mercado Pago o quita
    // pela QuitacaoPedido, e nem a reentrega do webhook nem uma baixa manual a mais repetem o aviso de "pago".
    [Fact]
    public async Task RegistroOnline_AoPagarSaiUmAvisoDePago_EQuitarDeNovoNaoRepete()
    {
        var c = new Cenario();
        var gerado = await c.UseCase.ExecuteAsync(c.Input(forma: "online"));
        c.AvisosEquipe.Should().ContainSingle().Which["chaveIdempotencia"]
            .Should().Be($"aviso-equipe-registro:{gerado.PedidoId:N}");

        var f = new CobrancaPedidoFixture(pedido: c.Checkout.PedidosAdicionados.Single());
        f.Cobrancas.AddRange(c.Cobrancas);
        // O marco e o canhoto gravados no pagamento valem nas tentativas seguintes, como no banco.
        const string marco = EasyStock.Application.Services.Pedidos.QuitacaoPedido.Marco;
        var temCanhoto = false;
        f.ImpressaoRepo.ExisteCanhotoAsync(f.EmpresaId, f.Pedido.Id, Arg.Any<CancellationToken>()).Returns(_ => temCanhoto);
        f.ImpressaoRepo.When(r => r.AddAsync(Arg.Any<ImpressaoPendente>(), Arg.Any<CancellationToken>()))
            .Do(_ => temCanhoto = true);
        f.PedidoRepo.ExisteEventoAsync(f.EmpresaId, f.Pedido.Id, marco, Arg.Any<CancellationToken>())
            .Returns(_ => f.Eventos.Any(e => e.Tipo == marco));
        var webhook = new ConfirmarPagamentoPedidoInput(f.Pedido.Id, "20359978", "approved", f.Pedido.Total.Valor,
            "visa", "credit_card", CobrancaPedidoFixture.Agora);

        (await f.Confirmar().ExecuteAsync(webhook)).Confirmado.Should().BeTrue();
        await f.Confirmar().ExecuteAsync(webhook);
        await f.RegistrarManual().ExecuteAsync(new(f.EmpresaId, f.Pedido.Id, "pix", f.Pedido.Total.Valor, PermitirExcedente: true));

        var pago = f.Notificador.ReceivedCalls()
            .Where(x => x.GetArguments()[0] is TipoEventoNotificacao.AvisoEquipePedidoComCanhoto)
            .Select(x => JsonSerializer.Deserialize<Dictionary<string, string?>>((string)x.GetArguments()[2]!)!)
            .Should().ContainSingle().Subject;
        pago["chaveIdempotencia"].Should().Be($"aviso-equipe-canhoto:{f.Pedido.Id:N}");
        pago.Should().NotContainKey("registrado").And.NotContainKey("aguardando").And.NotContainKey("aReceber");
        c.AvisosEquipe.Should().ContainSingle("o pagamento não repete o aviso do registro");
        f.Eventos.Should().ContainSingle(e => e.Tipo == marco);
    }

    [Fact]
    public async Task FalhaNoAvisoDaEquipe_NaoDerrubaOPedido()
    {
        var c = new Cenario();
        c.Notificador.When(n => n.EnfileirarEventoAsync(TipoEventoNotificacao.AvisoEquipePedidoComCanhoto, Arg.Any<Guid>(),
                Arg.Any<string>(), Arg.Any<Guid?>(), Arg.Any<CancellationToken>(), Arg.Any<string?>()))
            .Do(_ => throw new InvalidOperationException("fila fora"));

        var resultado = await c.UseCase.ExecuteAsync(c.Input());

        resultado.EnviadoAoCliente.Should().BeTrue();
        c.Cobrancas.Should().ContainSingle();
        c.Uow.Received(1).DescartarAlteracoesPendentes();
    }

    // #3539: na entrega, o canhoto nasce sem o aviso antigo. Se o aviso do registro não grava, o antigo sai como reserva.
    [Fact]
    public async Task NaEntregaSemAvisoDoRegistro_SaiOCanhotoAntigoComoReserva()
    {
        var c = new Cenario();
        var tentativas = 0;
        c.Notificador.When(n => n.EnfileirarEventoAsync(TipoEventoNotificacao.AvisoEquipePedidoComCanhoto, Arg.Any<Guid>(),
                Arg.Any<string>(), Arg.Any<Guid?>(), Arg.Any<CancellationToken>(), Arg.Any<string?>()))
            .Do(_ => { if (++tentativas == 1) throw new InvalidOperationException("fila fora"); });

        var resultado = await c.UseCase.ExecuteAsync(c.Input(forma: "na_entrega"));

        // O cenário grava cada envio da equipe: o do registro (que falhou) e a reserva do canhoto, nessa ordem.
        tentativas.Should().Be(2);
        c.AvisosEquipe.Should().HaveCount(2);
        c.AvisosEquipe[0]["registrado"].Should().Be("sim");
        var reserva = c.AvisosEquipe[1];
        reserva["chaveIdempotencia"].Should().Be($"aviso-equipe-canhoto:{resultado.PedidoId:N}");
        reserva["aReceber"].Should().NotBeNullOrWhiteSpace();
        c.Uow.Received().DescartarAlteracoesPendentes();
    }

    [Fact]
    public async Task NaEntrega_EnviaResumoSemLink()
    {
        var c = new Cenario();

        var resultado = await c.UseCase.ExecuteAsync(c.Input(forma: "na_entrega"));

        resultado.Forma.Should().Be(TrocarFormaPagamentoPedidoUseCase.FormaNaEntrega);
        resultado.Cobranca!.LinkPagamento.Should().BeNull();
        await c.Mp.DidNotReceiveWithAnyArgs().CriarPreferenceAsync(default!, default);
        await c.Canal.Received(1).EnviarTextoAsync(WaId, Arg.Is<string>(t => t.Contains("na entrega")), Arg.Any<CancellationToken>());
    }

    // #3478: na entrega, a cobrança que não grava deixava o pedido esperando pagamento sem cobrança.
    [Fact]
    public async Task NaEntregaQueNaoGrava_DesfazOPedidoEAVaga()
    {
        var c = new Cenario();
        c.PrepararCompensacao();
        c.Uow.ExecuteInTransactionSemRetryAsync(
                Arg.Any<Func<CancellationToken, Task<(CobrancaPedidoResult, Guid?, string?, PedidoMudouStatusOperacao?, ImpressaoPendenteOperacao?)>>>(),
                Arg.Any<CancellationToken>())
            .Returns(Task.FromException<(CobrancaPedidoResult, Guid?, string?, PedidoMudouStatusOperacao?, ImpressaoPendenteOperacao?)>(
                new InvalidOperationException("banco caiu")));

        var act = () => c.UseCase.ExecuteAsync(c.Input(forma: "na_entrega"));

        await act.Should().ThrowAsync<InvalidOperationException>();
        var pedido = c.Checkout.PedidosAdicionados.Should().ContainSingle().Subject;
        pedido.Status.Should().Be(StatusPedidoMapper.Cancelado);
        await c.Checkout.VagaRepo.Received(1).LiberarPorPedidoAsync(
            pedido.Id, Arg.Is<string>(m => m.Contains("cobranca_falhou")), Arg.Any<CancellationToken>());
    }

    // #3478: com a cobrança gravada o erro veio depois do commit; cancelar apagaria um pedido que vale.
    // A encomenda com sinal continua esperando pagamento depois de gravada: ali só a cobrança gravada a segura.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NaEntregaGravada_ErroDepois_PedidoSegue(bool encomenda)
    {
        var c = new Cenario();
        c.PrepararCompensacao();
        c.Uow.ExecuteInTransactionSemRetryAsync(
                Arg.Any<Func<CancellationToken, Task<(CobrancaPedidoResult, Guid?, string?, PedidoMudouStatusOperacao?, ImpressaoPendenteOperacao?)>>>(),
                Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                if (encomenda) c.Checkout.PedidosAdicionados.Single().AgendadoParaEm = c.Checkout.PedidosAdicionados.Single().CriadoEm.AddDays(5);
                return GravarEFalhar(
                    ci.Arg<Func<CancellationToken, Task<(CobrancaPedidoResult, Guid?, string?, PedidoMudouStatusOperacao?, ImpressaoPendenteOperacao?)>>>());
            });

        var act = () => c.UseCase.ExecuteAsync(c.Input(forma: "na_entrega"));

        await act.Should().ThrowAsync<InvalidOperationException>();
        c.Checkout.PedidosAdicionados.Should().ContainSingle().Which.Status.Should().NotBe(StatusPedidoMapper.Cancelado);
        c.Cobrancas.Should().ContainSingle().Which.EstaPendente.Should().BeTrue();
        await c.Checkout.VagaRepo.DidNotReceiveWithAnyArgs().LiberarPorPedidoAsync(default, default!, default);
    }

    // #3478: o desfazer relê o pedido sob trava e só alcança o que ainda espera pagamento.
    [Fact]
    public async Task PedidoQueJaAndou_NaoEDesfeito()
    {
        var c = new Cenario();
        c.PrepararCompensacao();
        c.Pedidos.GetByIdWithDetailsAsync(c.EmpresaId, Arg.Any<Guid>()).Returns(ci =>
        {
            var andou = c.Checkout.PedidosAdicionados.Single(p => p.Id == ci.ArgAt<Guid>(1));
            andou.MudarStatus(StatusPedido.Aguardando);
            return andou;
        });
        c.Uow.ExecuteInTransactionSemRetryAsync(
                Arg.Any<Func<CancellationToken, Task<(CobrancaPedidoResult, Guid?, string?, PedidoMudouStatusOperacao?, ImpressaoPendenteOperacao?)>>>(),
                Arg.Any<CancellationToken>())
            .Returns(Task.FromException<(CobrancaPedidoResult, Guid?, string?, PedidoMudouStatusOperacao?, ImpressaoPendenteOperacao?)>(
                new InvalidOperationException("banco caiu")));

        var act = () => c.UseCase.ExecuteAsync(c.Input(forma: "na_entrega"));

        await act.Should().ThrowAsync<InvalidOperationException>();
        await c.Checkout.VagaRepo.DidNotReceiveWithAnyArgs().LiberarPorPedidoAsync(default, default!, default);
    }

    private static async Task<T> GravarEFalhar<T>(Func<CancellationToken, Task<T>> gravar)
    {
        await gravar(CancellationToken.None);
        throw new InvalidOperationException("caiu depois do commit");
    }

    [Fact]
    public async Task ConversaDeOutraEmpresa_NaoEncontrada()
    {
        var c = new Cenario();

        var act = () => c.UseCase.ExecuteAsync(c.Input(empresaId: Guid.NewGuid()));

        await act.Should().ThrowAsync<ConversaNaoEncontradaException>();
        await c.Checkout.VagaRepo.DidNotReceiveWithAnyArgs().OcuparAsync(default, default, default, default);
    }

    [Fact]
    public async Task PedidoEmAndamentoAberto_RecusaSegundoPedido()
    {
        var c = new Cenario();
        var anterior = new Pedido { Id = Guid.NewGuid(), EmpresaId = c.EmpresaId, Status = StatusPedidoMapper.AguardandoPagamento };
        c.Conversa.DefinirPedidoEmAndamento(anterior.Id);
        c.Pedidos.GetByIdWithDetailsAsync(c.EmpresaId, anterior.Id).Returns(anterior);

        var act = () => c.UseCase.ExecuteAsync(c.Input());

        await act.Should().ThrowAsync<RegraDeDominioVioladaException>().WithMessage("*pedido em andamento*");
        await c.Checkout.VagaRepo.DidNotReceiveWithAnyArgs().OcuparAsync(default, default, default, default);
    }

    [Fact]
    public async Task PedidoAnteriorEntregue_PermiteNovo()
    {
        var c = new Cenario();
        var anterior = new Pedido { Id = Guid.NewGuid(), EmpresaId = c.EmpresaId, Status = StatusPedidoMapper.Entregue };
        c.Conversa.DefinirPedidoEmAndamento(anterior.Id);
        c.Pedidos.GetByIdWithDetailsAsync(c.EmpresaId, anterior.Id).Returns(anterior);

        var resultado = await c.UseCase.ExecuteAsync(c.Input());

        resultado.PedidoId.Should().NotBe(anterior.Id);
    }

    [Fact]
    public async Task ClienteSemEndereco_RecusaComOrientacao()
    {
        var c = new Cenario(comEndereco: false);

        var act = () => c.UseCase.ExecuteAsync(c.Input());

        await act.Should().ThrowAsync<RegraDeDominioVioladaException>().WithMessage("*endereço*");
    }

    [Fact]
    public async Task MercadoPagoFora_DesfazPedidoEVagaSemAvisarOCliente()
    {
        // #1301: antes o pedido ficava sem cobrança e a vaga presa, prometendo um link que nenhum job reemitia.
        var c = new Cenario();
        c.Mp.CriarPreferenceAsync(Arg.Any<CriarPreferenceCommand>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new HttpRequestException("fora"));

        var act = () => c.UseCase.ExecuteAsync(c.Input());

        await act.Should().ThrowAsync<EasyStock.Domain.Exceptions.Storefront.MercadoPagoIndisponivelException>(
            "a operadora recebe 503 e tenta de novo");
        var pedido = c.Checkout.PedidosAdicionados.Should().ContainSingle().Subject;
        pedido.Status.Should().Be(StatusPedidoMapper.Cancelado);
        await c.Checkout.VagaRepo.Received(1).LiberarPorPedidoAsync(
            pedido.Id, Arg.Is<string>(m => m.Contains("mercado_pago_indisponivel")), Arg.Any<CancellationToken>());
        await c.Canal.DidNotReceiveWithAnyArgs().EnviarTextoAsync(default!, default!, default);
    }

    [Fact]
    public async Task CepForaDaArea_SemFreteCombinado_RecusaComoAntes()
    {
        var c = new Cenario(cep: "99999-999");

        var act = () => c.UseCase.ExecuteAsync(c.Input());

        await act.Should().ThrowAsync<EasyStock.Domain.Exceptions.Storefront.CepSemCoberturaException>();
        c.Checkout.PedidosAdicionados.Should().BeEmpty();
    }

    [Fact]
    public async Task CepForaDaArea_ComFreteCombinado_CriaPedidoECobraComOValorDaEquipe()
    {
        // #2219: fora da área a atendente combina R$ 8,00 com o cliente e a cobrança sai pelo console.
        var c = new Cenario(cep: "99999-999");

        var resultado = await c.UseCase.ExecuteAsync(c.Input() with { FreteCombinado = 8m });

        resultado.Total.Should().Be(28m, "2 x R$ 10,00 + frete combinado de R$ 8,00");
        resultado.Cobranca!.LinkPagamento.Should().Be("https://mp.test/pref-1");
        c.Conversa.PedidoEmAndamentoId.Should().Be(resultado.PedidoId);
        await c.Canal.Received(1).EnviarTextoAsync(WaId,
            Arg.Is<string>(t => t.Contains("28,00") && t.Contains("https://mp.test/pref-1")), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task FormaInvalida_Recusa()
    {
        var c = new Cenario();

        var act = () => c.UseCase.ExecuteAsync(c.Input(forma: "fiado"));

        await act.Should().ThrowAsync<UseCaseValidationException>();
    }
}
