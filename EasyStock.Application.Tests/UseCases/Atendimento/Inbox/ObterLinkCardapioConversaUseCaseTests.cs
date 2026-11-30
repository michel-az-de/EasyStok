using System.Text.Json;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Application.Services.Atendimento;
using EasyStock.Application.Services.Storefront;
using EasyStock.Application.Tests.Services.Atendimento;
using EasyStock.Application.UseCases.Atendimento.ChatSite;
using EasyStock.Application.UseCases.Atendimento.Comanda;
using EasyStock.Application.UseCases.Atendimento.Inbox;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Entities.Storefront;
using EasyStock.Domain.Enums.Atendimento;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Time.Testing;
using StorefrontEntity = EasyStock.Domain.Entities.Storefront.Storefront;

namespace EasyStock.Application.Tests.UseCases.Atendimento.Inbox;

/// <summary>#3509: consulta do link vigente para reenviar sem criar nem vencer link.</summary>
public class ObterLinkCardapioConversaUseCaseTests
{
    private static readonly Guid EmpresaId = Guid.NewGuid();
    /// <summary>00:30 em America/Sao_Paulo: 22 h depois ainda é o mesmo dia.</summary>
    private static readonly DateTime Criado = new(2026, 9, 30, 3, 30, 0, DateTimeKind.Utc);
    private const string Token = "token-de-teste-sem-valor-real-0001";
    private const string Url = "https://casadababa.com/comanda.html?c=" + Token;

    private readonly IConversaRepository _conversas = Substitute.For<IConversaRepository>();
    private readonly IStorefrontRepository _vitrines = Substitute.For<IStorefrontRepository>();
    private readonly ICardapioItemRepository _pratos = Substitute.For<ICardapioItemRepository>();
    private readonly LinkCardapioConversaServiceTests.RepositorioEmMemoria _links = new();

    private Conversa NovaConversa(DateTime? aberta = null)
    {
        var conversa = Conversa.Abrir(EmpresaId, "5511999998888", aberta ?? Criado, "Maria");
        conversa.RegistrarEntrada(aberta ?? Criado);
        _conversas.ObterPorIdAsync(EmpresaId, conversa.Id, Arg.Any<CancellationToken>()).Returns(conversa);
        _conversas.ListarMensagensDepoisAsync(EmpresaId, conversa.Id, Arg.Any<DateTime?>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns([]);
        return conversa;
    }

    private LinkCardapioConversa NovoLink(Conversa conversa)
    {
        var link = LinkCardapioConversa.Gerar(EmpresaId, conversa.Id, AcessoChatSite.HashDoToken(Token), Criado);
        _links.Links.Add(link);
        return link;
    }

    private void Enviado(Conversa conversa) =>
        _conversas.ListarMensagensDepoisAsync(EmpresaId, conversa.Id, Arg.Any<DateTime?>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns([Mensagem.Saida(EmpresaId, conversa.Id, AutorMensagem.Agente, Criado, TipoConteudoMensagem.Texto, $"Sua comanda: {Url}")]);

    private Task<LinkCardapioVigenteResult> Obter(Guid conversaId, TimeSpan depois)
    {
        var relogio = new FakeTimeProvider(Criado + depois);
        var servico = new LinkCardapioConversaService(_links,
            new SaudacaoAtendimento(_vitrines, new ConfigurationBuilder().Build()));
        // Sem cadastro nem pedido, o estado da comanda só lê conversa, vitrine, cardápio e relógio.
        var comanda = new ComandaClienteUseCase(_links, _conversas, null!, null!, _vitrines, _pratos,
            null!, null!, null!, null!, null!, null!, null!, null!, null!, relogio,
            null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!);
        return new ObterLinkCardapioConversaUseCase(_conversas, servico, comanda, relogio).ExecuteAsync(EmpresaId, conversaId);
    }

    [Fact]
    public async Task LinkEnviado_DevolveEnderecoValidadeEItensSemMexerNoLink()
    {
        var conversa = NovaConversa();
        var link = NovoLink(conversa);
        var loja = StorefrontEntity.Criar(EmpresaId, "casa-da-baba", "Casa da Baba", 0m);
        var prato = CardapioItem.CriarAvulso(loja.Id, "Coxinha", 6m);
        _vitrines.GetByEmpresaAsync(EmpresaId, Arg.Any<CancellationToken>()).Returns(loja);
        _pratos.GetTodosDoStorefrontAsync(loja.Id, Arg.Any<CancellationToken>()).Returns([prato]);
        link.SalvarRascunho(0, JsonSerializer.Serialize(
            new RascunhoComandaCliente([new ItemPedidoCheckout(prato.Id, 2, null, null)]), ComandaClienteUseCase.Json), Criado);
        Enviado(conversa);

        var resultado = await Obter(conversa.Id, TimeSpan.FromMinutes(1));

        resultado.Url.Should().Be(Url);
        resultado.ExpiraEm.Should().Be(Criado.AddHours(24));
        resultado.PodeEditar.Should().BeTrue();
        resultado.Itens.Should().ContainSingle(i => i.Nome == "Coxinha" && i.Qtd == 2);
        resultado.PodeReenviar.Should().BeTrue();
        resultado.Motivo.Should().BeNull();
        _links.Links.Should().ContainSingle().Which.ExpiraEm.Should().Be(Criado.AddHours(24));
    }

    [Theory]
    [InlineData(1, null)]                       // restam 23h59
    [InlineData(22 * 60, null)]                 // restam 2h00
    [InlineData(22 * 60 + 1, "perto_de_vencer")] // restam 1h59, mesmo dia
    public async Task ReenvioPedeDuasHorasDeFolga(int minutosDepois, string? motivo)
    {
        var conversa = NovaConversa();
        NovoLink(conversa);
        Enviado(conversa);

        var resultado = await Obter(conversa.Id, TimeSpan.FromMinutes(minutosDepois));

        resultado.Motivo.Should().Be(motivo);
        resultado.PodeReenviar.Should().Be(motivo is null);
        resultado.Url.Should().Be(Url);
    }

    [Fact]
    public async Task OutroDiaEmSaoPaulo_NaoReenviaNemEdita()
    {
        var conversa = NovaConversa();
        NovoLink(conversa);
        Enviado(conversa);

        // Criado às 23:30 e consultado às 00:31 em São Paulo: outro dia, mesmo faltando quase 23 h.
        var link = _links.Links.Single();
        typeof(LinkCardapioConversa).GetProperty(nameof(LinkCardapioConversa.CriadoEm))!.SetValue(link, Criado.AddHours(-1));

        var resultado = await Obter(conversa.Id, TimeSpan.FromMinutes(1));

        resultado.Motivo.Should().Be("outro_dia");
        resultado.PodeReenviar.Should().BeFalse();
        resultado.PodeEditar.Should().BeFalse();
    }

    [Fact]
    public async Task LinkSoCopiado_NaoDevolveEndereco()
    {
        var conversa = NovaConversa();
        NovoLink(conversa);

        var resultado = await Obter(conversa.Id, TimeSpan.FromMinutes(1));

        resultado.Url.Should().BeNull();
        resultado.ExpiraEm.Should().Be(Criado.AddHours(24));
        resultado.PodeReenviar.Should().BeFalse();
        resultado.Motivo.Should().Be("nao_enviado");
    }

    [Fact]
    public async Task SemLinkVigente_NaoHaOQueReenviar()
    {
        var conversa = NovaConversa();

        var resultado = await Obter(conversa.Id, TimeSpan.FromMinutes(1));

        resultado.Url.Should().BeNull();
        resultado.ExpiraEm.Should().BeNull();
        resultado.Motivo.Should().Be("sem_link");
    }

    [Fact]
    public async Task JanelaDoWhatsAppFechada_DesabilitaComOMotivo()
    {
        var conversa = NovaConversa(aberta: Criado.AddHours(-25));
        NovoLink(conversa);
        Enviado(conversa);

        var resultado = await Obter(conversa.Id, TimeSpan.FromMinutes(1));

        resultado.PodeReenviar.Should().BeFalse();
        resultado.Motivo.Should().Be("janela_fechada");
    }

    [Fact]
    public async Task ConversaEncerrada_NaoReenviaNemEdita()
    {
        var conversa = NovaConversa();
        NovoLink(conversa);
        Enviado(conversa);
        conversa.Encerrar(Criado);

        var resultado = await Obter(conversa.Id, TimeSpan.FromMinutes(1));

        resultado.PodeEditar.Should().BeFalse();
        resultado.PodeReenviar.Should().BeFalse();
        resultado.Motivo.Should().Be("conversa_encerrada");
    }

    /// <summary>#3509: encerrada vale antes de "não enviado": nada se envia nem se gera nela.</summary>
    [Fact]
    public async Task ConversaEncerradaComLinkSoCopiado_RespondeEncerrada()
    {
        var conversa = NovaConversa();
        NovoLink(conversa);
        conversa.Encerrar(Criado);

        var resultado = await Obter(conversa.Id, TimeSpan.FromMinutes(1));

        resultado.Url.Should().BeNull();
        resultado.PodeReenviar.Should().BeFalse();
        resultado.Motivo.Should().Be("conversa_encerrada");
    }

    [Fact]
    public async Task ConversaDeOutraEmpresa_NaoEncontrada()
    {
        var acao = () => Obter(Guid.NewGuid(), TimeSpan.Zero);

        await acao.Should().ThrowAsync<ConversaNaoEncontradaException>();
    }
}
