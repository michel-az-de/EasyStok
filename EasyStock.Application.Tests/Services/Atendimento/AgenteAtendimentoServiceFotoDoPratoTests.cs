using EasyStock.Application.Ports.Output.Ai;
using EasyStock.Application.Ports.Output.Atendimento;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Application.Services.Atendimento.Ferramentas;
using EasyStock.Application.UseCases.Storefront.Menu;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Entities.Storefront;
using EasyStock.Domain.Enums.Atendimento;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using StorefrontEntity = EasyStock.Domain.Entities.Storefront.Storefront;

namespace EasyStock.Application.Tests.Services.Atendimento;

/// <summary>
/// #3449: prato perguntado pelo nome sai a foto antes do modelo, uma vez por conversa. O modelo é um fake que não chama
/// ferramenta nenhuma: a foto só sai pelo gatilho do turno.
/// </summary>
public partial class AgenteAtendimentoServiceTests
{
    private const string UrlRavioli = "https://cdn.exemplo/files/cardapios/ravioli.jpg";

    private EnviarFotoProdutoFerramenta FerramentaDeFotoComRavioli() => FerramentaDeFotoCom(("Ravioli de queijo", true));

    /// <summary>Cardápio de teste: cada item visível, com ou sem foto de capa.</summary>
    private EnviarFotoProdutoFerramenta FerramentaDeFotoCom(params (string Nome, bool ComFoto)[] itens)
    {
        var storefront = StorefrontEntity.Criar(_empresaId, "loja", "Loja", 0m);
        storefront.Ativar();
        var storefrontRepo = Substitute.For<IStorefrontRepository>();
        storefrontRepo.GetByEmpresaAsync(_empresaId, Arg.Any<CancellationToken>()).Returns(storefront);
        storefrontRepo.GetBySlugAsync(storefront.Slug, Arg.Any<CancellationToken>()).Returns(storefront);
        var cardapio = itens.Select(i =>
        {
            var item = CardapioItem.CriarAvulso(storefront.Id, i.Nome, 30m);
            item.TornarVisivel();
            if (i.ComFoto) item.AdicionarFotoGaleria(UrlRavioli);
            return item;
        }).ToList();
        var cardapioRepo = Substitute.For<ICardapioItemRepository>();
        cardapioRepo.GetVisiveisDoStorefrontAsync(storefront.Id, Arg.Any<CancellationToken>())
            .Returns(_ => (IReadOnlyList<CardapioItem>)cardapio);
        var listar = new ListarCardapioPublicoUseCase(storefrontRepo, cardapioRepo,
            Substitute.For<IItemEstoqueRepository>(), NullLogger<ListarCardapioPublicoUseCase>.Instance);
        var configuracao = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["App:BaseUrl"] = "https://loja.exemplo/" }).Build();

        // O histórico gravado é o que a conferência relê: a foto que sair entra nele.
        _conversaRepository.AddMensagemAsync(Arg.Do<Mensagem>(_historico.Add), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        _conversaRepository.ListarMensagensAsync(_empresaId, _conversa.Id, null, Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(_ => (IReadOnlyList<Mensagem>)_historico.ToList());
        return new EnviarFotoProdutoFerramenta(storefrontRepo, listar, _cloudClient, _conversaRepository, configuracao);
    }

    private void PerguntaDoCliente(string texto)
    {
        _historico.Add(Mensagem.Entrada(_empresaId, _conversa.Id, Agora.AddSeconds(_historico.Count), TipoConteudoMensagem.Texto,
            texto, $"wamid.in{_historico.Count + 1}"));
    }

    [Fact]
    public async Task PratoPerguntadoPeloNomeSaiAFotoAntesDaRespostaDoModelo()
    {
        var ordem = new List<string>();
        _cloudClient.EnviarImagemAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(_ => { ordem.Add("foto"); return new EnvioWhatsAppResult("wamid.foto"); });
        _cloudClient.When(c => c.EnviarTextoAsync(WaId, Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()))
            .Do(_ => ordem.Add("texto"));
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>()).Returns(Texto("Ele leva queijo ricota."));
        _historico.Clear();
        PerguntaDoCliente("como é o ravioli?");

        var resultado = await CriarServico(FerramentaDeFotoComRavioli()).ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        ordem.Should().Equal("foto", "texto");
        resultado.Respondeu.Should().BeTrue();
        resultado.Escalou.Should().BeFalse();
        _requisicoes[0].SystemVolatil.Should().Contain("A foto de Ravioli de Queijo já foi enviada neste turno; não ofereça de novo");
    }

    [Fact]
    public async Task SegundaPerguntaDoMesmoPratoNaConversaNaoRepeteAFoto()
    {
        var fotos = 0;
        _cloudClient.EnviarImagemAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(_ => { fotos++; return new EnvioWhatsAppResult("wamid.foto"); });
        _historico.Clear();
        var servico = CriarServico(FerramentaDeFotoComRavioli());

        PerguntaDoCliente("como é o ravioli?");
        await servico.ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);
        PerguntaDoCliente("tem foto do ravioli?");
        await servico.ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        fotos.Should().Be(1);
    }

    [Fact]
    public async Task FerramentaDesligadaPelaLojaNaoMandaAFotoNemFalaDela()
    {
        var fotos = 0;
        _cloudClient.EnviarImagemAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(_ => { fotos++; return new EnvioWhatsAppResult("wamid.foto"); });
        var configuracao = ConfiguracaoAtendimento.CriarPadrao(_empresaId);
        configuracao.Ativo = true;
        configuracao.DefinirFerramentasDesligadas("[\"enviar_foto_produto\"]");
        _configuracaoRepository.GetByEmpresaIdAsync(_empresaId).Returns(configuracao);
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>()).Returns(Texto("Ele leva queijo ricota."));
        _historico.Clear();
        PerguntaDoCliente("como é o ravioli?");

        await CriarServico(FerramentaDeFotoComRavioli()).ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        fotos.Should().Be(0);
        _requisicoes[0].SystemVolatil.Should().NotContain("já foi enviada");
    }

    [Fact]
    public async Task FalhaNoEnvioDaFotoNaoDerrubaOTurno()
    {
        var textos = 0;
        _cloudClient.EnviarImagemAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromException<EnvioWhatsAppResult>(new InvalidOperationException("CDN fora")));
        _cloudClient.When(c => c.EnviarTextoAsync(WaId, Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()))
            .Do(_ => textos++);
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>()).Returns(Texto("Ele leva queijo ricota."));
        _historico.Clear();
        PerguntaDoCliente("como é o ravioli?");

        var resultado = await CriarServico(FerramentaDeFotoComRavioli()).ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        resultado.Respondeu.Should().BeTrue();
        resultado.Escalou.Should().BeFalse();
        textos.Should().Be(1);
    }

    [Fact]
    public async Task ConversaQueMudaDeMaosNaFotoNaoChamaOModelo()
    {
        var travas = 0;
        _conversaRepository.ObterPorIdComLockAsync(_empresaId, _conversa.Id, Arg.Any<CancellationToken>()).Returns(_ =>
        {
            if (++travas == 1) _conversa.VincularCliente(Guid.NewGuid());
            return _conversa;
        });
        _historico.Clear();
        PerguntaDoCliente("como é o ravioli?");

        var resultado = await CriarServico(FerramentaDeFotoComRavioli()).ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        resultado.Respondeu.Should().BeFalse();
        _requisicoes.Should().BeEmpty();
        await _cloudClient.DidNotReceiveWithAnyArgs().EnviarImagemAsync(default!, default!, default, default);
        TurnoGravado().Desfecho.Should().Be(DesfechoTurnoAgente.Interrompido);
    }

    [Fact]
    public async Task SoAUltimaMensagemDoClienteContaParaAFoto()
    {
        var fotos = 0;
        _cloudClient.EnviarImagemAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(_ => { fotos++; return new EnvioWhatsAppResult("wamid.foto"); });
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>()).Returns(Texto("De nada!"));
        _historico.Clear();
        PerguntaDoCliente("como é o ravioli?");
        PerguntaDoCliente("obrigado");

        await CriarServico(FerramentaDeFotoComRavioli()).ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        fotos.Should().Be(0);
    }

    [Fact]
    public async Task ItemSemFotoTambemDisputaONomeAmbiguo()
    {
        var fotos = 0;
        _cloudClient.EnviarImagemAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(_ => { fotos++; return new EnvioWhatsAppResult("wamid.foto"); });
        _llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>()).Returns(Texto("Temos duas de lasanha."));
        _historico.Clear();
        PerguntaDoCliente("como é a lasanha?");
        var ferramenta = FerramentaDeFotoCom(("Lasanha bolonhesa", true), ("Lasanha quatro queijos", false));

        await CriarServico(ferramenta).ProcessarTurnoAsync(_empresaId, _conversa.Id, Agora);

        fotos.Should().Be(0);
    }
}
