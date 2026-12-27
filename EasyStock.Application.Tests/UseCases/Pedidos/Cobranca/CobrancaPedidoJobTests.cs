using EasyStock.Domain.Entities.Pagamentos;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Application.Services.Atendimento;
using EasyStock.Application.Ports.Output.Pagamentos;
using EasyStock.Application.Ports.Output.Persistence.Pagamentos;
using EasyStock.Application.UseCases.Pedidos.Cobranca;
using EasyStock.Application.UseCases.Atendimento.Inbox;
using EasyStock.Application.UseCases.CriarPedido;
using EasyStock.Domain.Enums.Pagamentos;
using EasyStock.Domain.Sales;
using EasyStock.Domain.Enums.Atendimento;

namespace EasyStock.Application.Tests.UseCases.Pedidos.Cobranca;

/// <summary>
/// S11: regra do <c>CobrancaPedidoJob</c> (a cada 60 s), que vive em <see cref="ProcessarCobrancaVencidaUseCase"/>.
/// Expirada na tentativa 1 com conversa: gera a tentativa 2 e manda o link. Tentativa 2 com conversa: avisa e
/// deixa o pedido aguardando a atendente (decisão do Felipe, #1889: avisa, não trava). Pedido sem conversa (site):
/// cancela o pedido com motivo <c>pagamento_expirado</c> e libera a vaga.
/// </summary>
public class CobrancaPedidoJobTests
{
    private static CobrancaPedidoVencida Item(CobrancaPedidoFixture f, Guid cobrancaId) =>
        new(cobrancaId, f.EmpresaId, f.Pedido.Id);

    [Fact]
    public async Task PrimeiraExpiracaoComConversaReemite()
    {
        var f = new CobrancaPedidoFixture();
        f.Relogio.Agora = CobrancaPedidoFixture.Agora.AddMinutes(31);
        var vencida = f.AdicionarOnline(tentativa: 1, conversaId: Guid.NewGuid());

        var r = await f.ProcessarVencida().ExecuteAsync(Item(f, vencida.Id));

        r.Should().Be(ResultadoExpiracaoCobranca.Reemitida);
        vencida.Status.Should().Be(StatusCobrancaPedido.Expirada);
        var nova = f.Cobrancas.Should().ContainSingle(c => c.Status == StatusCobrancaPedido.Pendente).Subject;
        nova.Tentativa.Should().Be(2);
        nova.ConversaId.Should().Be(vencida.ConversaId);
        f.Pedido.Status.Should().Be(StatusPedidoMapper.AguardandoPagamento);
        await f.ConversaRepo.Received().ObterPorIdAsync(f.EmpresaId, vencida.ConversaId!.Value, Arg.Any<CancellationToken>());
    }

    /// <summary>
    /// #2992: quem desistiu do pedido na conversa não recebe link novo nem aviso de link vencido. O
    /// pedido segue aguardando pagamento sem cancelamento automático, e a equipe já foi avisada da desistência.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task ClienteQueDesistiuNaoReemiteNemAvisa(int tentativa)
    {
        var f = new CobrancaPedidoFixture();
        f.Relogio.Agora = CobrancaPedidoFixture.Agora.AddMinutes(31);
        var conversa = Conversa.Abrir(f.EmpresaId, "5511999990001", f.Relogio.Agora.AddMinutes(-5));
        conversa.RegistrarEntrada(f.Relogio.Agora.AddMinutes(-5));
        conversa.DefinirPedidoEmAndamento(f.Pedido.Id);
        conversa.MarcarClienteDesistiuDoPedido(f.Pedido.Id);
        f.ConversaRepo.ObterPorIdAsync(f.EmpresaId, conversa.Id, Arg.Any<CancellationToken>()).Returns(conversa);
        var vencida = f.AdicionarOnline(tentativa: tentativa, conversaId: conversa.Id);

        var r = await f.ProcessarVencida().ExecuteAsync(Item(f, vencida.Id));

        r.Should().Be(ResultadoExpiracaoCobranca.ClienteDesistiu);
        f.Cobrancas.Should().NotContain(c => c.Status == StatusCobrancaPedido.Pendente, "sem link novo");
        f.Pedido.Status.Should().Be(StatusPedidoMapper.AguardandoPagamento, "sem cancelamento automático");
        await f.ConversaRepo.DidNotReceiveWithAnyArgs().AddMensagemAsync(default!, default);
    }

    /// <summary>
    /// #1719: a cobrança da comanda é complementar (saldo depois do cupom). Reemitida como cobrança comum, o
    /// link novo saía pelo total e o cliente pagava de novo o que o cupom já tinha abatido.
    /// </summary>
    [Fact]
    public async Task ComplementarVencidaReemitePeloSaldo()
    {
        var f = new CobrancaPedidoFixture();
        f.Relogio.Agora = CobrancaPedidoFixture.Agora.AddMinutes(31);
        f.Creditos.TotaisDoPedidoAsync(f.EmpresaId, f.Pedido.Id, Arg.Any<CancellationToken>()).Returns((0m, 10m));
        var vencida = f.AdicionarOnline(tentativa: 1, conversaId: Guid.NewGuid(), valor: 15m);
        vencida.MarcarComplementar();

        var r = await f.ProcessarVencida().ExecuteAsync(Item(f, vencida.Id));

        r.Should().Be(ResultadoExpiracaoCobranca.Reemitida);
        var nova = f.Cobrancas.Should().ContainSingle(c => c.Status == StatusCobrancaPedido.Pendente).Subject;
        nova.Valor.Should().Be(15m, "o cupom de R$ 10 já abateu o pedido de R$ 25");
        nova.Complementar.Should().BeTrue();
        nova.Tentativa.Should().Be(2);
    }

    /// <summary>Minutos contados do instante base; o primeiro link sai em -1.</summary>
    private static Mensagem Fala(Guid empresa, Guid conversa, AutorMensagem autor, int min) => autor == AutorMensagem.Cliente
        ? Mensagem.Entrada(empresa, conversa, CobrancaPedidoFixture.Agora.AddMinutes(min), TipoConteudoMensagem.Texto, "oi")
        : Mensagem.Saida(empresa, conversa, autor, CobrancaPedidoFixture.Agora.AddMinutes(min), TipoConteudoMensagem.Texto, "oi", $"wamid.{min}");

    private static void Historico(CobrancaPedidoFixture f, Conversa conversa, params (AutorMensagem Autor, int Min)[] falas) =>
        f.ConversaRepo.ListarMensagensAsync(f.EmpresaId, conversa.Id, Arg.Any<DateTime?>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(falas.Select(x => Fala(f.EmpresaId, conversa.Id, x.Autor, x.Min)).ToArray());

    /// <summary>#4072: pedido do site com conversa, tentativa 2 e o cliente falando antes do link.</summary>
    private static (CobrancaPedidoFixture, Conversa, CobrancaPedido) SiteNaSegunda(string origem, string? conta = null)
    {
        var f = new CobrancaPedidoFixture();
        f.Pedido.Origem = origem;
        f.Relogio.Agora = CobrancaPedidoFixture.Agora.AddMinutes(31);
        var conversa = Conversa.Abrir(f.EmpresaId, "5511999990001", CobrancaPedidoFixture.Agora.AddMinutes(-10));
        conversa.RegistrarEntrada(CobrancaPedidoFixture.Agora.AddMinutes(-5));
        Historico(f, conversa, (AutorMensagem.Cliente, -5));
        f.ConversaRepo.ObterPorIdAsync(f.EmpresaId, conversa.Id, Arg.Any<CancellationToken>()).Returns(conversa);
        f.ConversaRepo.ObterPorIdComLockAsync(f.EmpresaId, conversa.Id, Arg.Any<CancellationToken>()).Returns(conversa);
        f.Canal = Substitute.For<EasyStock.Application.Ports.Output.Atendimento.ICanalMensageria>();
        f.Canal.Canal.Returns(conversa.Canal);
        f.Canal.EnviarTextoAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns("wamid.aviso");
        return (f, conversa, f.AdicionarOnline(tentativa: 2, conversaId: conversa.Id, conta: conta));
    }

    private static Task EquipeAvisadaUmaVez(CobrancaPedidoFixture f, CobrancaPedido vencida) =>
        f.Notificador.Received(1).EnfileirarEventoAsync(
            EasyStock.Domain.Enums.Notifications.TipoEventoNotificacao.CobrancaAguardandoEquipe, f.EmpresaId, Arg.Any<string>(),
            f.Pedido.Id, Arg.Any<CancellationToken>(), ProcessarCobrancaVencidaUseCase.CorrelacaoAvisoEquipe(vencida.Id));

    [Theory]
    [InlineData(OrigemPedido.Storefront)]
    [InlineData(OrigemPedido.StorefrontGuest)]
    public async Task SegundaExpiracao_PedidoDoSite_CancelaAvisaEEncerraNessaOrdem(string origem)
    {
        var (f, conversa, vencida) = SiteNaSegunda(origem);
        var textos = new List<string?>();
        f.ConversaRepo.When(r => r.AddMensagemAsync(Arg.Any<Mensagem>(), Arg.Any<CancellationToken>()))
            .Do(ci => textos.Add(ci.Arg<Mensagem>().Texto));

        var r = await f.ProcessarVencida().ExecuteAsync(Item(f, vencida.Id));

        r.Should().Be(ResultadoExpiracaoCobranca.PedidoCancelado);
        f.Pedido.Status.Should().Be(StatusPedidoMapper.Cancelado);
        textos.Should().Equal(AvisoCobrancaConversa.TextoPedidoCancelado(f.Pedido.Id), EncerrarConversasVencidasUseCase.TextoNotaPedidoCancelado);
        textos[0].Should().Contain($"#{f.Pedido.Id.ToString("N")[..8].ToUpperInvariant()} ", "é o número que o site mostrou ao cliente");
        conversa.EstaAberta.Should().BeFalse();
        await f.Notificador.DidNotReceiveWithAnyArgs().EnfileirarEventoAsync(default, default, default!, default, default, default);
    }

    [Theory]
    [InlineData("a menor")]
    [InlineData("outra cobranca paga")]
    [InlineData("in_process")]
    [InlineData("pending")]
    [InlineData("aprovado sem conciliar")]
    [InlineData("cupom")]
    [InlineData("lancado pela equipe")]
    public async Task SegundaExpiracao_PedidoDoSite_ComDinheiroEmJogoOuDaEquipe_EsperaAEquipe(string caso)
    {
        const string conta = "conta-da-loja";
        var (f, conversa, vencida) = SiteNaSegunda(OrigemPedido.Storefront, conta);
        f.MpClient.ObterContaRecebedoraAsync(Arg.Any<CancellationToken>()).Returns(conta);
        PagamentoMercadoPago NoMercadoPago(string status, string recebedora) => new("pay-1", status, null, f.Pedido.Id.ToString(), 25m,
            status == "approved" ? CobrancaPedidoFixture.Agora : null, "pix", "bank_transfer", CollectorId: recebedora);
        switch (caso)
        {
            case "a menor":
                f.Cobrancas.Add(CobrancaPedido.RegistrarPagamentoAMenor(vencida, "mp-1", 1m, "pix", CobrancaPedidoFixture.Agora, "menor"));
                break;
            case "outra cobranca paga":
                f.AdicionarOnline(conversaId: conversa.Id, referencia: "pref-1").MarcarPaga("mp-1", 25m, "pix", CobrancaPedidoFixture.Agora);
                break;
            case "aprovado sem conciliar":
                f.PagamentosNoMercadoPago.Add(NoMercadoPago("approved", "outra-conta"));
                break;
            case "cupom":
                f.Creditos.TotaisDoPedidoAsync(f.EmpresaId, f.Pedido.Id, Arg.Any<CancellationToken>()).Returns((0m, 10m));
                break;
            case "lancado pela equipe": // no chat do site a origem é a mesma do checkout; o evento de criação separa
                f.PedidoRepo.ExisteEventoAsync(f.EmpresaId, f.Pedido.Id, PedidoEvento.TipoCriado, Arg.Any<CancellationToken>()).Returns(true);
                break;
            case "in_process" or "pending":
                f.PagamentosNoMercadoPago.Add(NoMercadoPago(caso, conta));
                break;
        }

        var r = await f.ProcessarVencida().ExecuteAsync(Item(f, vencida.Id));

        r.Should().Be(ResultadoExpiracaoCobranca.AguardandoAtendente);
        f.Pedido.Status.Should().Be(StatusPedidoMapper.AguardandoPagamento);
        conversa.EstaAberta.Should().BeTrue();
        await EquipeAvisadaUmaVez(f, vencida);
    }

    /// <summary>#4072: fala sem resposta da assistente depois do link segura o pedido; vale a mensagem, não a data do pedido.</summary>
    [Theory]
    [InlineData(AutorMensagem.Cliente)]
    [InlineData(AutorMensagem.Dona)]
    [InlineData(AutorMensagem.Atendente)]
    public async Task SegundaExpiracao_PedidoDoSite_FalaDepoisDoLink_EsperaAEquipe(AutorMensagem autor)
    {
        var (f, conversa, vencida) = SiteNaSegunda(OrigemPedido.Storefront);
        Historico(f, conversa, (autor, 5), (AutorMensagem.Sistema, 30));

        var r = await f.ProcessarVencida().ExecuteAsync(Item(f, vencida.Id));

        r.Should().Be(ResultadoExpiracaoCobranca.AguardandoAtendente);
        f.Pedido.Status.Should().Be(StatusPedidoMapper.AguardandoPagamento);
        await EquipeAvisadaUmaVez(f, vencida);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SegundaExpiracao_PedidoDoSite_SemFalaPendente_CancelaEEncerra(bool assistenteRespondeu)
    {
        var (f, conversa, vencida) = SiteNaSegunda(OrigemPedido.Storefront);
        if (assistenteRespondeu) Historico(f, conversa, (AutorMensagem.Cliente, 5), (AutorMensagem.Agente, 6));
        conversa.RegistrarEntrada(CobrancaPedidoFixture.Agora.AddMinutes(5)); // o pedido pelo chat renova o campo sem ser fala

        var r = await f.ProcessarVencida().ExecuteAsync(Item(f, vencida.Id));

        r.Should().Be(ResultadoExpiracaoCobranca.PedidoCancelado);
        conversa.EstaAberta.Should().BeFalse();
    }

    /// <summary>#4072: a medida é desde o primeiro link; a fala entre o primeiro e o segundo conta.</summary>
    [Fact]
    public async Task SegundaExpiracao_PedidoDoSite_FalaAposOPrimeiroLink_EsperaAEquipe()
    {
        var (f, conversa, vencida) = SiteNaSegunda(OrigemPedido.Storefront);
        var primeira = CobrancaPedido.CriarOnline(f.EmpresaId, f.Pedido.Id, 25m, "pref-1", "https://mp.test/pref-1",
            CobrancaPedidoFixture.Agora, 1, CobrancaPedidoFixture.Agora.AddMinutes(-31), conversa.Id);
        primeira.Expirar(CobrancaPedidoFixture.Agora);
        f.Cobrancas.Insert(0, primeira);
        Historico(f, conversa, (AutorMensagem.Cliente, -20));

        var r = await f.ProcessarVencida().ExecuteAsync(Item(f, vencida.Id));

        r.Should().Be(ResultadoExpiracaoCobranca.AguardandoAtendente);
    }

    /// <summary>#4072: se alguém da loja entrou na conversa, o pedido é da equipe, mesmo que a assistente tenha falado por último.</summary>
    [Fact]
    public async Task SegundaExpiracao_PedidoDoSite_LojaFalouEAssistenteRespondeu_EsperaAEquipe()
    {
        var (f, conversa, vencida) = SiteNaSegunda(OrigemPedido.Storefront);
        Historico(f, conversa, (AutorMensagem.Cliente, 4), (AutorMensagem.Dona, 5), (AutorMensagem.Cliente, 6), (AutorMensagem.Agente, 7));

        var r = await f.ProcessarVencida().ExecuteAsync(Item(f, vencida.Id));

        r.Should().Be(ResultadoExpiracaoCobranca.AguardandoAtendente);
    }

    /// <summary>#4072: com a conversa já encerrada o aviso de cancelamento não chegaria ao cliente; a equipe decide.</summary>
    [Fact]
    public async Task SegundaExpiracao_PedidoDoSite_ConversaJaEncerrada_NaoCancelaEAvisaAEquipe()
    {
        var (f, conversa, vencida) = SiteNaSegunda(OrigemPedido.Storefront);
        conversa.Encerrar(CobrancaPedidoFixture.Agora.AddMinutes(20));

        var r = await f.ProcessarVencida().ExecuteAsync(Item(f, vencida.Id));

        r.Should().Be(ResultadoExpiracaoCobranca.AguardandoAtendente);
        f.Pedido.Status.Should().Be(StatusPedidoMapper.AguardandoPagamento);
        await EquipeAvisadaUmaVez(f, vencida);
    }

    /// <summary>#4072: o cliente escreveu entre o cancelamento e o encerramento. O pedido saiu, a conversa fica com a equipe.</summary>
    [Fact]
    public async Task SegundaExpiracao_PedidoDoSite_ClienteEscreveNoMeio_CancelaMasNaoEncerra()
    {
        var (f, conversa, vencida) = SiteNaSegunda(OrigemPedido.Storefront);
        var comFala = Conversa.Abrir(f.EmpresaId, "5511999990001", CobrancaPedidoFixture.Agora.AddMinutes(-10));
        f.ConversaRepo.ObterPorIdComLockAsync(f.EmpresaId, conversa.Id, Arg.Any<CancellationToken>()).Returns(comFala);
        f.ConversaRepo.ListarMensagensAsync(f.EmpresaId, conversa.Id, Arg.Any<DateTime?>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns([], [Fala(f.EmpresaId, conversa.Id, AutorMensagem.Cliente, 30)]);

        var r = await f.ProcessarVencida().ExecuteAsync(Item(f, vencida.Id));

        r.Should().Be(ResultadoExpiracaoCobranca.PedidoCancelado);
        comFala.EstaAberta.Should().BeTrue();
    }

    /// <summary>#4072: o aviso não saiu (canal fora). O pedido sai, mas o cliente ainda não sabe: a conversa fica com a equipe.</summary>
    [Fact]
    public async Task SegundaExpiracao_PedidoDoSite_AvisoNaoSaiu_CancelaMasNaoEncerra()
    {
        var (f, conversa, vencida) = SiteNaSegunda(OrigemPedido.Storefront);
        f.Canal = null;
        f.Pedido.ClienteNome = "Marina Souza";
        var passos = f.RegistrarGravacoes();

        var r = await f.ProcessarVencida().ExecuteAsync(Item(f, vencida.Id));

        r.Should().Be(ResultadoExpiracaoCobranca.PedidoCancelado);
        conversa.EstaAberta.Should().BeTrue();
        // O cliente não soube: a equipe é chamada uma vez.
        await f.Notificador.ReceivedWithAnyArgs(1).EnfileirarEventoAsync(default, default, default!, default, default, default);
        await f.Notificador.Received(1).EnfileirarEventoAsync(EasyStock.Domain.Enums.Notifications.TipoEventoNotificacao.AvisoEquipeProblemaPagamento, f.EmpresaId,
            Arg.Is<string>(p => p.Contains("cancelado por falta de pagamento") && p.Contains("\"cliente\":\"Marina\"")), f.Pedido.Id,
            Arg.Any<CancellationToken>(), $"aviso-equipe-pagamento:cancel:{vencida.Id:N}");
        passos.TakeLast(2).Should().Equal(["enfileirar", "gravar"], "#4106: o alerta só existe depois de gravado");
    }

    [Fact]
    public async Task SegundaExpiracao_AvisoNaoSaiuNemGravou_AindaChamaAEquipe()
    {
        var (f, _, vencida) = SiteNaSegunda(OrigemPedido.Storefront);
        f.Canal = null;
        var passos = f.RegistrarGravacoes(mensagemNaoGrava: true);

        var r = await f.ProcessarVencida().ExecuteAsync(Item(f, vencida.Id));

        r.Should().Be(ResultadoExpiracaoCobranca.PedidoCancelado);
        passos.TakeLast(2).Should().Equal("enfileirar", "gravar");
    }

    /// <summary>#4072: sem conversa também: Pix em análise pode virar dinheiro, e o sistema não cancela.</summary>
    [Fact]
    public async Task SemConversaComPagamentoEmAnalise_NaoCancelaEAvisaAEquipe()
    {
        const string conta = "conta-da-loja";
        var f = new CobrancaPedidoFixture();
        f.Relogio.Agora = CobrancaPedidoFixture.Agora.AddMinutes(31);
        f.MpClient.ObterContaRecebedoraAsync(Arg.Any<CancellationToken>()).Returns(conta);
        f.PagamentosNoMercadoPago.Add(new PagamentoMercadoPago("pay-1", "in_process", null, f.Pedido.Id.ToString(), 25m, null, "pix",
            "bank_transfer", CollectorId: conta));
        var vencida = f.AdicionarOnline(conta: conta);

        var r = await f.ProcessarVencida().ExecuteAsync(Item(f, vencida.Id));

        r.Should().Be(ResultadoExpiracaoCobranca.AguardandoAtendente);
        f.Pedido.Status.Should().Be(StatusPedidoMapper.AguardandoPagamento);
        await EquipeAvisadaUmaVez(f, vencida);
    }

    /// <summary>
    /// #1717-3, decisão do Felipe (20/10/2026): o link vencido pela segunda vez não cancela o pedido. Ele fica
    /// aguardando pagamento, a conversa recebe o aviso e a atendente reemite (<c>POST /cobranca</c>) ou cancela.
    /// </summary>
    [Fact]
    public async Task SegundaExpiracaoAvisaENaoCancela()
    {
        var f = new CobrancaPedidoFixture();
        f.Relogio.Agora = CobrancaPedidoFixture.Agora.AddMinutes(31);
        var conversa = Conversa.Abrir(f.EmpresaId, "5511999990001", f.Relogio.Agora.AddMinutes(-5));
        conversa.RegistrarEntrada(f.Relogio.Agora.AddMinutes(-5));
        f.ConversaRepo.ObterPorIdAsync(f.EmpresaId, conversa.Id, Arg.Any<CancellationToken>()).Returns(conversa);
        var vencida = f.AdicionarOnline(tentativa: 2, conversaId: conversa.Id);

        var r = await f.ProcessarVencida().ExecuteAsync(Item(f, vencida.Id));

        r.Should().Be(ResultadoExpiracaoCobranca.AguardandoAtendente);
        vencida.Status.Should().Be(StatusCobrancaPedido.Expirada);
        f.Pedido.Status.Should().Be(StatusPedidoMapper.AguardandoPagamento, "o pedido continua vivo para a atendente reemitir ou cancelar");
        f.Eventos.Should().NotContain(e => e.Tipo == "cancelado");
        await f.VagaRepo.DidNotReceiveWithAnyArgs().LiberarPorPedidoAsync(default, default, default!, default);
        await f.ConversaRepo.Received(1).AddMensagemAsync(
            Arg.Is<Mensagem>(m => m.Texto == AvisoCobrancaConversa.TextoLinkVencidoAguardandoAtendente), Arg.Any<CancellationToken>());
        f.Preferencias.Should().BeEmpty();
    }

    /// <summary>
    /// #1924: a reemissão da atendente (<c>POST /cobranca</c>) saía sem conversa. Quando esse link vencia, o job
    /// tratava o pedido da conversa como pedido do site e o cancelava sem aviso, contra o #1717-3.
    /// </summary>
    [Fact]
    public async Task ReemissaoManualDepoisDoSegundoVencimento_HerdaAConversaENaoCancela()
    {
        var f = new CobrancaPedidoFixture();
        var conversaId = Guid.NewGuid();
        var vencida = f.AdicionarOnline(tentativa: 2, conversaId: conversaId);
        vencida.Expirar(CobrancaPedidoFixture.Agora.AddMinutes(31));

        await f.Gerar().ExecuteComTravaAsync(new GerarCobrancaPedidoInput(f.EmpresaId, f.Pedido.Id));
        var nova = f.Cobrancas.Single(c => c.EstaPendente);
        f.Relogio.Agora = CobrancaPedidoFixture.Agora.AddMinutes(31);
        var r = await f.ProcessarVencida().ExecuteAsync(Item(f, nova.Id));

        nova.ConversaId.Should().Be(conversaId);
        r.Should().NotBe(ResultadoExpiracaoCobranca.PedidoCancelado);
        f.Pedido.Status.Should().Be(StatusPedidoMapper.AguardandoPagamento);
    }

    /// <summary>
    /// #1889, decisão do Felipe (21/10, caminho C): com a conversa já encerrada o aviso ao cliente se perdia e
    /// ninguém da equipe era chamado; o pedido ficava aguardando para sempre. O vencimento na última tentativa vira
    /// aviso no sino da equipe, na mesma transação, sem cancelar nem liberar a vaga. Com a conversa aberta também:
    /// o texto ao cliente promete que alguém da equipe vai agir.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SegundaExpiracao_AvisaAEquipeNoSinoSemCancelar(bool conversaEncerrada)
    {
        var f = new CobrancaPedidoFixture();
        f.Relogio.Agora = CobrancaPedidoFixture.Agora.AddMinutes(31);
        var conversa = Conversa.Abrir(f.EmpresaId, "5511999990001", f.Relogio.Agora.AddMinutes(-5));
        conversa.RegistrarEntrada(f.Relogio.Agora.AddMinutes(-5));
        if (conversaEncerrada) conversa.Encerrar(f.Relogio.Agora.AddMinutes(-2));
        f.ConversaRepo.ObterPorIdAsync(f.EmpresaId, conversa.Id, Arg.Any<CancellationToken>()).Returns(conversa);
        var vencida = f.AdicionarOnline(tentativa: 2, conversaId: conversa.Id);

        var referencia = f.Pedido.Id.ToString("N")[..8].ToUpperInvariant();
        var r = await f.ProcessarVencida().ExecuteAsync(Item(f, vencida.Id));

        r.Should().Be(ResultadoExpiracaoCobranca.AguardandoAtendente);
        f.Pedido.Status.Should().Be(StatusPedidoMapper.AguardandoPagamento);
        await f.VagaRepo.DidNotReceiveWithAnyArgs().LiberarPorPedidoAsync(default, default, default!, default);
        await f.Notificador.Received(1).EnfileirarEventoAsync(
            EasyStock.Domain.Enums.Notifications.TipoEventoNotificacao.CobrancaAguardandoEquipe, f.EmpresaId,
            Arg.Is<string>(p => p.Contains(referencia) && !p.Contains("5511999990001")),
            f.Pedido.Id, Arg.Any<CancellationToken>(), $"cobranca-aguardando-equipe:{vencida.Id:N}");
        // #2211: e o WhatsApp da equipe inscrita, uma vez por cobrança.
        await f.Notificador.Received(1).EnfileirarEventoAsync(
            EasyStock.Domain.Enums.Notifications.TipoEventoNotificacao.AvisoEquipeProblemaPagamento, f.EmpresaId,
            Arg.Is<string>(p => p.Contains("venceu")), f.Pedido.Id, Arg.Any<CancellationToken>(),
            $"aviso-equipe-pagamento:vencida:{vencida.Id:N}");
    }

    [Fact]
    public async Task PrimeiraExpiracao_NaoChamaAEquipe()
    {
        var f = new CobrancaPedidoFixture();
        f.Relogio.Agora = CobrancaPedidoFixture.Agora.AddMinutes(31);
        var vencida = f.AdicionarOnline(tentativa: 1, conversaId: Guid.NewGuid());

        (await f.ProcessarVencida().ExecuteAsync(Item(f, vencida.Id))).Should().Be(ResultadoExpiracaoCobranca.Reemitida);

        await f.Notificador.DidNotReceiveWithAnyArgs().EnfileirarEventoAsync(default, default, default!, default, default, default);
    }

    [Fact]
    public async Task SemConversaCancelaNaPrimeira()
    {
        var f = new CobrancaPedidoFixture();
        f.Relogio.Agora = CobrancaPedidoFixture.Agora.AddMinutes(31);
        var vencida = f.AdicionarOnline(tentativa: 1, conversaId: null);

        var r = await f.ProcessarVencida().ExecuteAsync(Item(f, vencida.Id));

        r.Should().Be(ResultadoExpiracaoCobranca.PedidoCancelado);
        f.Pedido.Status.Should().Be(StatusPedidoMapper.Cancelado);
        await f.VagaRepo.Received(1).LiberarPorPedidoAsync(f.Pedido.EmpresaId, f.Pedido.Id, Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PedidoJaNaFila_SoExpiraACobranca()
    {
        var f = new CobrancaPedidoFixture(StatusPedidoMapper.Aguardando);
        f.Relogio.Agora = CobrancaPedidoFixture.Agora.AddMinutes(31);
        var vencida = f.AdicionarOnline(tentativa: 2);

        var r = await f.ProcessarVencida().ExecuteAsync(Item(f, vencida.Id));

        r.Should().Be(ResultadoExpiracaoCobranca.Expirada);
        vencida.Status.Should().Be(StatusCobrancaPedido.Expirada);
        f.Pedido.Status.Should().Be(StatusPedidoMapper.Aguardando, "pedido na fila não é cancelado pelo job");
    }

    [Fact]
    public async Task AindaNaoVenceu_Ignora()
    {
        var f = new CobrancaPedidoFixture();
        var pendente = f.AdicionarOnline();

        var r = await f.ProcessarVencida().ExecuteAsync(Item(f, pendente.Id));

        r.Should().Be(ResultadoExpiracaoCobranca.Ignorada);
        pendente.Status.Should().Be(StatusCobrancaPedido.Pendente);
    }

    /// <summary>S32: webhook perdido. Antes de expirar, o job consulta <c>payments/search</c> e confirma.</summary>
    [Fact]
    public async Task VencidaComPagamentoAprovadoNoMercadoPago_ConfirmaEmVezDeExpirar()
    {
        var f = new CobrancaPedidoFixture();
        f.Relogio.Agora = CobrancaPedidoFixture.Agora.AddMinutes(31);
        var vencida = f.AdicionarOnline(tentativa: 2);
        f.PagamentosNoMercadoPago.Add(new PagamentoMercadoPago(
            "pay-perdido", "approved", "accredited", f.Pedido.Id.ToString(), 25m,
            CobrancaPedidoFixture.Agora.AddMinutes(10), "pix", "bank_transfer"));

        var r = await f.ProcessarVencida().ExecuteAsync(Item(f, vencida.Id));

        r.Should().Be(ResultadoExpiracaoCobranca.ConfirmadaPelaConsulta);
        vencida.Status.Should().Be(StatusCobrancaPedido.Paga);
        vencida.PagamentoExternoId.Should().Be("pay-perdido");
        f.Pedido.Status.Should().Be(StatusPedidoMapper.Aguardando);
        f.Pedido.Pagamentos.Should().ContainSingle(p => p.Referencia == "pay-perdido");
        await f.MpClient.Received(1).BuscarPagamentosPorReferenciaAsync(f.Pedido.Id.ToString(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task VencidaSoComPagamentoRecusado_SegueExpirando()
    {
        var f = new CobrancaPedidoFixture();
        f.Relogio.Agora = CobrancaPedidoFixture.Agora.AddMinutes(31);
        var vencida = f.AdicionarOnline(tentativa: 2);
        f.PagamentosNoMercadoPago.Add(new PagamentoMercadoPago(
            "pay-x", "rejected", "cc_rejected_other_reason", f.Pedido.Id.ToString(), 25m, null, "visa", "credit_card"));

        var r = await f.ProcessarVencida().ExecuteAsync(Item(f, vencida.Id));

        r.Should().Be(ResultadoExpiracaoCobranca.PedidoCancelado);
        vencida.Status.Should().Be(StatusCobrancaPedido.Expirada);
    }

    [Fact]
    public async Task ConsultaAoMercadoPagoFalha_NaoExpiraNemCancela()
    {
        var f = new CobrancaPedidoFixture();
        f.Relogio.Agora = CobrancaPedidoFixture.Agora.AddMinutes(31);
        var vencida = f.AdicionarOnline(tentativa: 2);
        f.MpClient.BuscarPagamentosPorReferenciaAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns<Task<IReadOnlyList<PagamentoMercadoPago>>>(_ => throw new HttpRequestException("mp fora"));

        var act = () => f.ProcessarVencida().ExecuteAsync(Item(f, vencida.Id));

        await act.Should().ThrowAsync<HttpRequestException>("sem saber se pagou, o job tenta de novo na próxima rodada");
        vencida.Status.Should().Be(StatusCobrancaPedido.Pendente);
        f.Pedido.Status.Should().Be(StatusPedidoMapper.AguardandoPagamento);
    }
}
