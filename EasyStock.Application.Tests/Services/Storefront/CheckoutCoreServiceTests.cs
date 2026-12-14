using EasyStock.Application.Ports.Output.Lookup;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Application.Services.Storefront;
using EasyStock.Application.Tests.Helpers;
using EasyStock.Application.UseCases.Storefront.Frete;
using EasyStock.Domain.Entities.Storefront;
using EasyStock.Domain.Exceptions.Storefront;
using EasyStock.Domain.Sales;
using EasyStock.TestHelpers;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute.ExceptionExtensions;
using StorefrontEntity = EasyStock.Domain.Entities.Storefront.Storefront;

namespace EasyStock.Application.Tests.Services.Storefront;

/// <summary>
/// Núcleo do checkout compartilhado (S10): fases 1 e 2 do ADR-0014 num caminho só, usado pelo site e
/// pelo atendimento. Os testes do site continuam em <c>IniciarCheckoutUseCaseTests</c>.
/// </summary>
public class CheckoutCoreServiceTests
{
    private static readonly DateOnly DataEntrega = new(2026, 6, 2); // terça-feira
    private static readonly Guid JanelaId = Guid.NewGuid();
    private static readonly Guid CardapioItemId = Guid.NewGuid();
    private static readonly Guid ClienteId = Guid.NewGuid();
    private const string Cep = "01310-100";

    internal sealed class Cenario
    {
        public IStorefrontRepository StorefrontRepo { get; } = Substitute.For<IStorefrontRepository>();
        public ICardapioItemRepository CardapioRepo { get; } = Substitute.For<ICardapioItemRepository>().ListarPeloGetById();
        public IJanelaEntregaRepository JanelaRepo { get; } = Substitute.For<IJanelaEntregaRepository>();
        public IBloqueioEntregaRepository BloqueioRepo { get; } = Substitute.For<IBloqueioEntregaRepository>();
        public IFreteZonaRepository FreteZonaRepo { get; } = Substitute.For<IFreteZonaRepository>();

        /// <summary>Geocode e rota do frete por raio (#1291); sem config de raio na loja, nem são chamados.</summary>
        public IGeocodingClient Geocoding { get; } = Substitute.For<IGeocodingClient>();
        public ICepLookupClient CepLookup { get; } = Substitute.For<ICepLookupClient>();
        public IGeocodingClient EntregaGeocoding { get; } = Substitute.For<IGeocodingClient>();
        public IRotaClient Rotas { get; } = Substitute.For<IRotaClient>();
        public IVagaOcupadaRepository VagaRepo { get; } = Substitute.For<IVagaOcupadaRepository>();
        public IPedidoStorefrontRepository PedidoRepo { get; } = Substitute.For<IPedidoStorefrontRepository>();
        public IExpedienteLojaRepository ExpedienteRepo { get; } = Substitute.For<IExpedienteLojaRepository>();

        /// <summary>Configuração padrão do atendimento (preparo 60 + respiro 40), para quem cria pelo atendimento.</summary>
        public EasyStock.Application.Ports.Output.Persistence.IConfiguracaoAtendimentoRepository ConfiguracaoAtendimentoRepo { get; } =
            Substitute.For<EasyStock.Application.Ports.Output.Persistence.IConfiguracaoAtendimentoRepository>();

        /// <summary>
        /// Por padrão, véspera da entrega, 12:00 em Brasília: qualquer janela do dia seguinte atende o prazo.
        /// Quem precisa de encomenda com sinal (#2259, 2 dias ou mais) passa outro instante no construtor.
        /// </summary>
        public FakeTimeProvider Relogio { get; }
        public StorefrontEntity Storefront { get; }
        public CardapioItem CardapioItem { get; }
        public Guid JanelaId => CheckoutCoreServiceTests.JanelaId;
        public Guid CardapioItemId => CheckoutCoreServiceTests.CardapioItemId;
        public DateOnly DataEntrega => CheckoutCoreServiceTests.DataEntrega;
        /// <summary>#3651: só a flag de bloqueio por telefone é lida do cadastro, no pedido da conferência do site.</summary>
        public EasyStock.Application.Ports.Output.Persistence.Storefront.IClienteStorefrontRepository ClientesSite { get; } =
            Substitute.For<EasyStock.Application.Ports.Output.Persistence.Storefront.IClienteStorefrontRepository>();

        public List<Pedido> PedidosAdicionados { get; } = new();
        public List<PedidoItem> ItensAdicionados { get; } = new();

        /// <summary>Campanhas do cliente (S30): sem envio recente, o pedido não é atribuído a nenhuma.</summary>
        public EasyStock.Application.Ports.Output.Persistence.Campanhas.ICampanhaRepository CampanhaRepo { get; } =
            Substitute.For<EasyStock.Application.Ports.Output.Persistence.Campanhas.ICampanhaRepository>();

        public EasyStock.Application.Services.Campanhas.AtribuicaoPedidoCampanha Atribuicao() => new(CampanhaRepo, Relogio);

        /// <summary>A mesma cotação do site (<c>POST /frete/calcular</c>), que o checkout passa a cobrar (#1291).</summary>
        public CalcularFreteUseCase Frete() => new(
            StorefrontRepo, FreteZonaRepo, Substitute.For<ICepLookupClient>(), Geocoding, Rotas,
            NullLogger<CalcularFreteUseCase>.Instance);

        public Cenario(DateTimeOffset? agora = null)
        {
            Relogio = new(agora ?? new DateTimeOffset(2026, 6, 1, 15, 0, 0, TimeSpan.Zero));
            Storefront = StorefrontEntity.Criar(Guid.NewGuid(), "casa-da-baba", "Casa da Baba", 0m);
            Storefront.Ativar();
            ConfiguracaoAtendimentoRepo.GetOrDefaultAsync(Storefront.EmpresaId)
                .Returns(EasyStock.Domain.Entities.Atendimento.ConfiguracaoAtendimento.CriarPadrao(Storefront.EmpresaId));
            StorefrontRepo.GetBySlugAsync("casa-da-baba", Arg.Any<CancellationToken>()).Returns(Storefront);
            StorefrontRepo.GetByEmpresaAsync(Storefront.EmpresaId, Arg.Any<CancellationToken>()).Returns(Storefront);

            var produto = new Produto
            {
                Id = Guid.NewGuid(),
                Nome = "Brigadeiro",
                PrecoReferencia = EasyStock.Domain.ValueObjects.Dinheiro.FromDecimal(10m),
            };
            var cardapioItem = CardapioItem.CriarAPartirDeProduto(Storefront.Id, produto);
            cardapioItem.TornarVisivel();
            cardapioItem.Produto = produto;
            CardapioItem = cardapioItem;
            typeof(CardapioItem).GetProperty("Id")!.SetValue(cardapioItem, CheckoutCoreServiceTests.CardapioItemId);
            CardapioRepo.GetByIdAsync(Storefront.Id, CheckoutCoreServiceTests.CardapioItemId, Arg.Any<CancellationToken>())
                .Returns(cardapioItem);

            var janela = JanelaEntrega.Criar(Storefront.Id, 2, new TimeOnly(9, 0), new TimeOnly(12, 0), 5, "Manhã 9-12h");
            typeof(JanelaEntrega).GetProperty("Id")!.SetValue(janela, CheckoutCoreServiceTests.JanelaId);
            JanelaRepo.GetByIdAsync(CheckoutCoreServiceTests.JanelaId, Arg.Any<CancellationToken>()).Returns(janela);
            JanelaRepo.GetAtivasDoStorefrontAsync(Storefront.Id, Arg.Any<CancellationToken>())
                .Returns(new List<JanelaEntrega> { janela });

            BloqueioRepo.GetByStorefrontPeriodoAsync(
                    Storefront.Id, Arg.Any<DateOnly>(), Arg.Any<DateOnly>(), Arg.Any<CancellationToken>())
                .Returns(new List<BloqueioEntrega>());

            var zona = FreteZona.CriarPorCep(
                storefrontId: Storefront.Id,
                label: "SP Centro",
                valor: 5m,
                tempoEstimadoMinutos: 60,
                cepInicio: "01000000",
                cepFim: "01999999");
            FreteZonaRepo.GetAtivasDoStorefrontOrdenadasAsync(Storefront.Id, Arg.Any<CancellationToken>())
                .Returns(new List<FreteZona> { zona });
            FreteZonaRepo.BuscarZonaPelasAtivas();

            VagaRepo.OcuparAsync(CheckoutCoreServiceTests.JanelaId, CheckoutCoreServiceTests.DataEntrega,
                    Arg.Any<Guid>(), Arg.Any<CancellationToken>())
                .Returns(ci => VagaOcupada.Ocupar(CheckoutCoreServiceTests.JanelaId, CheckoutCoreServiceTests.DataEntrega, ci.ArgAt<Guid>(2)));
            VagaRepo.ContarPorJanelaPeriodoAsync(
                    Arg.Any<IReadOnlyList<Guid>>(), Arg.Any<DateOnly>(), Arg.Any<DateOnly>(), Arg.Any<CancellationToken>())
                .Returns(new Dictionary<(Guid, DateOnly), int>());

            PedidoRepo.When(r => r.AddAsync(Arg.Any<Pedido>(), Arg.Any<CancellationToken>()))
                .Do(ci => PedidosAdicionados.Add(ci.Arg<Pedido>()));
            PedidoRepo.When(r => r.AddItemAsync(Arg.Any<PedidoItem>(), Arg.Any<CancellationToken>()))
                .Do(ci => ItensAdicionados.Add(ci.Arg<PedidoItem>()));
        }

        public CheckoutCoreService Servico() => new(
            StorefrontRepo, CardapioRepo, JanelaRepo, BloqueioRepo, Frete(), VagaRepo, PedidoRepo,
            ExpedienteRepo, NullLogger<CheckoutCoreService>.Instance, Relogio,
            new EasyStock.Application.Services.Pedidos.EnderecoEntregaPedido(CepLookup, EntregaGeocoding, Relogio,
                NullLogger<EasyStock.Application.Services.Pedidos.EnderecoEntregaPedido>.Instance));

        /// <summary>
        /// Núcleo do pedido da conversa (S10) sobre este cenário. O mock da transação executa o bloco
        /// (#1238: a conversa é travada e o pedido criado dentro dela).
        /// </summary>
        public EasyStock.Application.UseCases.Atendimento.CriarPedidoAtendimentoUseCase CriarPedidoAtendimento(
            IConversaRepository conversas,
            IClienteRepository clientes,
            IUnitOfWork uow,
            IPedidoRepository? pedidos = null,
            ILinkCardapioConversaRepository? links = null)
        {
            uow.SetupExecuteInTransactionSemRetry<PedidoReservado>();
            return new(Servico(), conversas, clientes, pedidos ?? Substitute.For<IPedidoRepository>(),
                ConfiguracaoAtendimentoRepo, uow, Atribuicao(), links ?? Substitute.For<ILinkCardapioConversaRepository>(),
                ClientesSite, TimeProvider.System);
        }
    }

    private static CheckoutCoreInput Input(Cenario c) => new(
        ClienteId: ClienteId,
        Itens: new List<ItemPedidoCheckout> { new(CardapioItemId, 2, "sem granulado") },
        JanelaId: JanelaId,
        DataEntrega: DataEntrega,
        Cep: Cep,
        Origem: "storefront",
        Slug: "casa-da-baba");

    [Fact]
    public async Task Reserva_RecusaDataApos14DiasSemCriarPedido()
    {
        var c = new Cenario();
        var dataFora = DataEntrega.AddDays(14);

        var acao = () => c.Servico().CriarPedidoComReservaAsync(Input(c) with { DataEntrega = dataFora });

        await acao.Should().ThrowAsync<UseCaseValidationException>().WithMessage("*14 dias*");
        c.PedidosAdicionados.Should().BeEmpty();
        await c.VagaRepo.DidNotReceiveWithAnyArgs().OcuparAsync(default, default, default, default);
    }

    // ── M1.4b (#1531): vender por porção ─────────────────────────────────

    private static (CardapioItemVariacao P300, CardapioItemVariacao P800, Guid VariacaoEstoque) ComPorcoes(Cenario c)
    {
        var variacaoEstoque = Guid.NewGuid();
        var p300 = CardapioItemVariacao.Criar(c.CardapioItem.Id, "300 g", 28m, ordemExibicao: 0, ehPadrao: true);
        var p800 = CardapioItemVariacao.Criar(c.CardapioItem.Id, "800 g", 62m, ordemExibicao: 1,
            sku: EasyStock.Domain.ValueObjects.CodigoSku.From("RAV-800"), produtoVariacaoId: variacaoEstoque);
        c.CardapioItem.AdicionarVariacao(p300);
        c.CardapioItem.AdicionarVariacao(p800);
        return (p300, p800, variacaoEstoque);
    }

    private static CheckoutCoreInput InputDaPorcao(Guid? variacaoId) => new(
        ClienteId: ClienteId,
        Itens: new List<ItemPedidoCheckout> { new(CardapioItemId, 2, null, variacaoId) },
        JanelaId: JanelaId, DataEntrega: DataEntrega, Cep: Cep, Origem: "atendimento", Slug: "casa-da-baba");

    [Fact]
    public async Task PorcaoEscolhida_CobraOPrecoDela_EGravaRotuloSkuEVariacaoDoEstoque()
    {
        var c = new Cenario();
        var (_, p800, variacaoEstoque) = ComPorcoes(c);

        var reservado = await c.Servico().CriarPedidoComReservaAsync(InputDaPorcao(p800.Id));

        var item = reservado.Itens.Should().ContainSingle().Subject;
        (item.PrecoUnitario, item.Subtotal).Should().Be((62m, 124m));
        (item.CardapioItemVariacaoId, item.ProdutoVariacaoId, item.VariacaoRotuloSnapshot, item.SkuSnapshot)
            .Should().Be((p800.Id, variacaoEstoque, "800 g", "RAV-800"));
        reservado.Total.Should().Be(129m, "2 × 62 + frete 5");
        reservado.Pedido.Total.Valor.Should().Be(129m);
    }

    [Fact]
    public async Task PrecoComMaisDeDuasCasas_ArredondaOSubtotalDaLinhaComoOResto()
    {
        // #3759 dinheiro-4: 3 x 10,005 = 30,015 gravava sem arredondar; PedidoItem.RecalcularSubtotal da 30,02.
        var c = new Cenario();
        typeof(CardapioItem).GetProperty(nameof(CardapioItem.PrecoStorefront))!.SetValue(c.CardapioItem, 10.005m);
        var itens = new List<ItemPedidoCheckout> { new(CardapioItemId, 3) };

        var reservado = await c.Servico().CriarPedidoComReservaAsync(Input(c) with { Itens = itens });

        reservado.Itens.Single().Subtotal.Should().Be(30.02m);
        CheckoutCoreService.SubtotalDosItens(itens, new Dictionary<Guid, CardapioItem> { [CardapioItemId] = c.CardapioItem })
            .Should().Be(30.02m);
    }

    [Fact]
    public async Task ItemComPorcoes_SemPorcaoInformada_UsaAPadrao()
    {
        // Site e agente de hoje não conhecem porções: caem na padrão (ADR-0035).
        var c = new Cenario();
        var (p300, _, _) = ComPorcoes(c);

        var reservado = await c.Servico().CriarPedidoComReservaAsync(InputDaPorcao(null));

        var item = reservado.Itens.Single();
        (item.PrecoUnitario, item.CardapioItemVariacaoId, item.VariacaoRotuloSnapshot).Should().Be((28m, p300.Id, "300 g"));
    }

    [Fact]
    public async Task PorcaoEsgotada_Recusa_EAOutraPorcaoDoMesmoPratoEntra()
    {
        var c = new Cenario();
        var (p300, p800, _) = ComPorcoes(c);
        p800.MarcarEsgotado();

        var esgotada = () => c.Servico().CriarPedidoComReservaAsync(InputDaPorcao(p800.Id));
        await esgotada.Should().ThrowAsync<RegraDeDominioVioladaException>().WithMessage("*800 g*esgotad*");
        c.PedidosAdicionados.Should().BeEmpty("a recusa vem antes de criar o pedido e ocupar a vaga");

        (await c.Servico().CriarPedidoComReservaAsync(InputDaPorcao(p300.Id))).Itens.Single().PrecoUnitario.Should().Be(28m);
    }

    [Fact]
    public async Task PorcaoQueNaoEDoPrato_Recusa()
    {
        var c = new Cenario();
        ComPorcoes(c);

        var act = () => c.Servico().CriarPedidoComReservaAsync(InputDaPorcao(Guid.NewGuid()));

        await act.Should().ThrowAsync<RegraDeDominioVioladaException>().WithMessage("*porção*");
    }

    [Fact]
    public async Task PratoSemPorcoes_SegueCobrandoOPrecoDoItem_SemRegistroDePorcao()
    {
        var c = new Cenario();

        var item = (await c.Servico().CriarPedidoComReservaAsync(InputDaPorcao(null))).Itens.Single();

        (item.PrecoUnitario, item.CardapioItemVariacaoId, item.VariacaoRotuloSnapshot).Should().Be((10m, null, null));
    }

    [Fact]
    public async Task CriaPedidoEReservaVaga()
    {
        var c = new Cenario();

        var reservado = await c.Servico().CriarPedidoComReservaAsync(Input(c));

        reservado.Pedido.Status.Should().Be(StatusPedidoMapper.AguardandoPagamento);
        reservado.Pedido.Origem.Should().Be("storefront");
        reservado.Pedido.ClienteId.Should().Be(ClienteId);
        reservado.Pedido.Total.Valor.Should().Be(25m); // 2 x 10 + frete 5
        reservado.Total.Should().Be(25m);
        reservado.Storefront.Should().BeSameAs(c.Storefront);
        reservado.Janela!.Id.Should().Be(JanelaId, "o resumo ao cliente mostra o horário da janela (#1474)");

        reservado.Itens.Should().ContainSingle();
        var item = reservado.Itens[0];
        item.CardapioItemId.Should().Be(CardapioItemId);
        item.Observacao.Should().Be("sem granulado");
        item.Quantidade.Should().Be(2);
        item.PrecoUnitario.Should().Be(10m);
        item.Nome.Should().Be("Brigadeiro");
        reservado.ItemFrete.Subtotal.Should().Be(5m);
        c.ItensAdicionados.Should().HaveCount(2);

        await c.VagaRepo.Received(1).OcuparAsync(JanelaId, DataEntrega, reservado.Pedido.Id, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task JanelaLotadaCancelaRascunho()
    {
        var c = new Cenario();
        c.VagaRepo.OcuparAsync(JanelaId, DataEntrega, Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new JanelaSemVagasException("lotada"));

        var act = () => c.Servico().CriarPedidoComReservaAsync(Input(c));

        var erro = await act.Should().ThrowAsync<JanelaSemVagasException>();
        erro.Which.Message.Should().Contain("Manhã 9-12h").And.Contain("02/06/2026")
            .And.NotContain(JanelaId.ToString(), "o console mostra o detail para a dona (#1474)");
        var pedido = c.PedidosAdicionados.Should().ContainSingle().Subject;
        pedido.Status.Should().Be(StatusPedidoMapper.Cancelado);
        pedido.CanceladoEm.Should().NotBeNull();
    }

    [Fact]
    public async Task CopiaLinhaDoCardapioParaOItem()
    {
        var c = new Cenario();

        var reservado = await c.Servico().CriarPedidoComReservaAsync(Input(c));

        reservado.Itens[0].LinhaSnapshot.Should().Be("paraServir");
        reservado.ItemFrete.LinhaSnapshot.Should().BeNull("frete não é produto");
        // S53: a conservação vai junto (o item de teste é o padrão, ambiente); frete não tem.
        reservado.Itens[0].ConservacaoSnapshot.Should().Be("ambiente");
        reservado.ItemFrete.ConservacaoSnapshot.Should().BeNull("frete não é produto");
    }
    [Theory]
    [InlineData(true, "brigadeiro avulso", "Brigadeiro Avulso")]
    [InlineData(false, "brigadeiro da casa", "Brigadeiro da Casa")]
    public async Task PreservaNomePublicoDoCardapioNoPedido(bool avulso, string nome, string noPedido)
    {
        var c = new Cenario();
        var item = avulso ? CardapioItem.CriarAvulso(c.Storefront.Id, nome, 10m) : c.CardapioItem;
        if (!avulso) item.AtualizarMetadata(nomePublico: nome);
        item.TornarVisivel();
        typeof(CardapioItem).GetProperty("Id")!.SetValue(item, CardapioItemId);
        c.CardapioRepo.GetByIdAsync(c.Storefront.Id, CardapioItemId, Arg.Any<CancellationToken>())
            .Returns(item);

        var reservado = await c.Servico().CriarPedidoComReservaAsync(Input(c));

        // #1991-5: o pedido leva o nome como na vitrine (o cadastro guarda em minúsculas).
        reservado.Itens[0].Nome.Should().Be(noPedido);
    }

    // ── S16: antecedência mínima ─────────────────────────────────────────

    [Fact]
    public async Task RejeitaJanelaAbaixoDoPrazo()
    {
        // Janela 9-12h do dia da entrega; agora 08:00 em Brasília; prazo 60 + 40 = 100 min → 09:40 > 09:00.
        var c = new Cenario();
        c.Relogio.Advance(new DateTimeOffset(2026, 6, 2, 11, 0, 0, TimeSpan.Zero) - c.Relogio.GetUtcNow());

        var act = () => c.Servico().CriarPedidoComReservaAsync(
            Input(c) with { Prazo = new PrazoPreparoCheckout(TempoPreparoPadraoMinutos: 60, RespiroMinutos: 40) });

        (await act.Should().ThrowAsync<RegraDeDominioVioladaException>())
            .WithMessage("janela_abaixo_do_prazo");
        c.PedidosAdicionados.Should().BeEmpty();
        await c.VagaRepo.DidNotReceive().OcuparAsync(
            Arg.Any<Guid>(), Arg.Any<DateOnly>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SiteSemPrazo_RecusaJanelaQueJaTerminou()
    {
        // #1506: o site nao manda prazo; 15:00 em Brasilia, janela 9-12h do mesmo dia ja acabou.
        var c = new Cenario();
        c.Relogio.Advance(new DateTimeOffset(2026, 6, 2, 18, 0, 0, TimeSpan.Zero) - c.Relogio.GetUtcNow());

        var act = () => c.Servico().CriarPedidoComReservaAsync(Input(c));

        (await act.Should().ThrowAsync<RegraDeDominioVioladaException>()).WithMessage("*já passou*");
        c.PedidosAdicionados.Should().BeEmpty();
        await c.VagaRepo.DidNotReceive().OcuparAsync(
            Arg.Any<Guid>(), Arg.Any<DateOnly>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SiteSemPrazo_RecusaJanelaEmCurso()
    {
        // #1874: a listagem do site já tira a janela que começou; o checkout revalida igual. 10:00 em Brasília,
        // janela 9-12h do mesmo dia: começou há 1 h e ainda não terminou.
        var c = new Cenario();
        c.Relogio.Advance(new DateTimeOffset(2026, 6, 2, 13, 0, 0, TimeSpan.Zero) - c.Relogio.GetUtcNow());

        var act = () => c.Servico().CriarPedidoComReservaAsync(Input(c));

        (await act.Should().ThrowAsync<RegraDeDominioVioladaException>()).WithMessage("janela_abaixo_do_prazo");
        c.PedidosAdicionados.Should().BeEmpty();
        await c.VagaRepo.DidNotReceive().OcuparAsync(
            Arg.Any<Guid>(), Arg.Any<DateOnly>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SiteSemPrazo_AceitaJanelaQueAindaNaoComecou()
    {
        // 08:00 em Brasília, janela 9-12h do mesmo dia: ainda não começou.
        var c = new Cenario();
        c.Relogio.Advance(new DateTimeOffset(2026, 6, 2, 11, 0, 0, TimeSpan.Zero) - c.Relogio.GetUtcNow());

        var reservado = await c.Servico().CriarPedidoComReservaAsync(Input(c));

        reservado.Pedido.Status.Should().Be(StatusPedidoMapper.AguardandoPagamento);
    }

    [Fact]
    public async Task AceitaJanelaNoPrazo()
    {
        // Agora 07:00 em Brasília; 100 min → 08:40, antes das 09:00.
        var c = new Cenario();
        c.Relogio.Advance(new DateTimeOffset(2026, 6, 2, 10, 0, 0, TimeSpan.Zero) - c.Relogio.GetUtcNow());

        var reservado = await c.Servico().CriarPedidoComReservaAsync(
            Input(c) with { Prazo = new PrazoPreparoCheckout(TempoPreparoPadraoMinutos: 60, RespiroMinutos: 40) });

        reservado.Pedido.Status.Should().Be(StatusPedidoMapper.AguardandoPagamento);
    }

    [Fact]
    public async Task ItemEsgotadoRecusaOCheckout()
    {
        var c = new Cenario();
        c.CardapioItem.MarcarEsgotado();

        var act = () => c.Servico().CriarPedidoComReservaAsync(Input(c));

        // #1474: o console mostra o detail do erro para a dona; nada de GUID, o nome do item.
        var erro = await act.Should().ThrowAsync<RegraDeDominioVioladaException>();
        erro.Which.Message.Should().Contain("Brigadeiro").And.Contain("indisponível")
            .And.NotContain(CardapioItemId.ToString());
        c.PedidosAdicionados.Should().BeEmpty("item esgotado não pode virar pedido");
        await c.VagaRepo.DidNotReceive().OcuparAsync(
            Arg.Any<Guid>(), Arg.Any<DateOnly>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ItemSemPrecoRecusaOCheckout()
    {
        // #1615 (resto da #656): item do cardápio a R$ 0 virava pedido de total zero que seguia até Entregue.
        var c = new Cenario();
        typeof(CardapioItem).GetProperty(nameof(CardapioItem.PrecoStorefront))!.SetValue(c.CardapioItem, 0m);

        var act = () => c.Servico().CriarPedidoComReservaAsync(Input(c));

        var erro = await act.Should().ThrowAsync<RegraDeDominioVioladaException>();
        erro.Which.Message.Should().Contain("Brigadeiro").And.Contain("sem preço");
        c.PedidosAdicionados.Should().BeEmpty("item sem preço não pode virar pedido");
    }

    /// <summary>
    /// Cozinha em (0,0): no equador, geocode em (0; 0,025) com rota medida de 1.800 m cai na faixa até 2 km
    /// (R$ 15), diferente da zona do CEP (R$ 5).
    /// </summary>
    private static void ConfigurarRaio(Cenario c)
    {
        c.Storefront.ConfigurarFreteRaio(0, 0, 1.4, 500, 5000,
            """[{"id":"ate-2km","ateMetros":2000,"valorCentavos":1500},{"id":"ate-5km","ateMetros":5000,"valorCentavos":2500}]""");
        c.Geocoding.GeocodificarAsync(Arg.Any<GeocodeQuery>(), Arg.Any<CancellationToken>())
            .Returns(new GeocodeResultado(0, 0.025, Confiavel: true));
        c.Rotas.MedirAsync(Arg.Any<RotaQuery>(), Arg.Any<CancellationToken>())
            .Returns(new RotaResultado(DistanciaMetros: 1800, DuracaoSegundos: 720));
    }

    [Fact]
    public async Task FreteCobradoEhOMesmoDaCotacao_QuandoALojaTemRaio()
    {
        // #1291: a cotação usava o raio e o checkout cobrava a zona; a preferência saía com outro valor.
        var c = new Cenario();
        ConfigurarRaio(c);
        var cotado = await c.Frete().ExecuteAsync(new CalcularFreteInput("casa-da-baba", Cep));

        var reservado = await c.Servico().CriarPedidoComReservaAsync(Input(c));

        cotado.Valor.Should().Be(1500, "pré-condição: o raio dá valor diferente da zona de R$ 5");
        reservado.ItemFrete.PrecoUnitario.Should().Be(cotado.Valor / 100m);
        reservado.ItemFrete.Subtotal.Should().Be(15m);
        reservado.Total.Should().Be(35m, "2 x R$ 10 + frete de R$ 15");
    }

    [Fact]
    public async Task LojaSoComRaio_FechaOCheckout()
    {
        // #1291: sem zona cadastrada, todo checkout de loja com raio dava 422 de CEP sem cobertura.
        var c = new Cenario();
        ConfigurarRaio(c);
        c.FreteZonaRepo.GetAtivasDoStorefrontOrdenadasAsync(c.Storefront.Id, Arg.Any<CancellationToken>())
            .Returns(new List<FreteZona>());

        var reservado = await c.Servico().CriarPedidoComReservaAsync(Input(c));

        reservado.Pedido.Status.Should().Be(StatusPedidoMapper.AguardandoPagamento);
        reservado.ItemFrete.PrecoUnitario.Should().Be(15m);
    }

    // ── #1474: mensagens que chegam à dona pelo detail do erro, sem GUID ──────────────

    [Fact]
    public void QuantidadeInvalida_NaoMostraOIdDoItem()
    {
        var act = () => CheckoutCoreService.ValidarEntrada(Cep, new List<(Guid, int)> { (CardapioItemId, 0) });

        act.Should().Throw<RegraDeDominioVioladaException>()
            .Which.Message.Should().Contain("quantidade").And.NotContain(CardapioItemId.ToString());
    }

    [Fact]
    public async Task ItemForaDoCardapio_NaoMostraOId()
    {
        var c = new Cenario();
        c.CardapioRepo.GetByIdAsync(c.Storefront.Id, CardapioItemId, Arg.Any<CancellationToken>())
            .Returns((CardapioItem?)null);

        var act = () => c.Servico().CriarPedidoComReservaAsync(Input(c));

        var erro = await act.Should().ThrowAsync<RegraDeDominioVioladaException>();
        erro.Which.Message.Should().Contain("cardápio").And.NotContain(CardapioItemId.ToString());
    }

    [Fact]
    public async Task JanelaInexistente_DizQueNaoEstaMaisDisponivelSemId()
    {
        var c = new Cenario();
        c.JanelaRepo.GetByIdAsync(JanelaId, Arg.Any<CancellationToken>()).Returns((JanelaEntrega?)null);

        var act = () => c.Servico().CriarPedidoComReservaAsync(Input(c));

        var erro = await act.Should().ThrowAsync<RegraDeDominioVioladaException>();
        erro.Which.Message.Should().Contain("não está mais disponível").And.NotContain(JanelaId.ToString());
    }

    [Fact]
    public async Task JanelaDeOutroDia_UsaORotuloDaJanelaSemId()
    {
        var c = new Cenario();
        var input = Input(c) with { DataEntrega = DataEntrega.AddDays(1) };

        var act = () => c.Servico().CriarPedidoComReservaAsync(input);

        var erro = await act.Should().ThrowAsync<RegraDeDominioVioladaException>();
        erro.Which.Message.Should().Contain("Manhã 9-12h").And.NotContain(JanelaId.ToString());
    }
}
