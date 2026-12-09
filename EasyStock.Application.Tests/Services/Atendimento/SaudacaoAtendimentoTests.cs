using EasyStock.Application.Services.Atendimento;
using EasyStock.Domain.Entities.Atendimento;

namespace EasyStock.Application.Tests.Services.Atendimento;

/// <summary>#2544 (S71, D1 a): o primeiro contato cumprimenta e deixa o Assistente conduzir; o link não vai junto.</summary>
public class SaudacaoAtendimentoTests
{
    private const string Link = "https://loja.exemplo/cardapio";
    private static readonly DateTime Tarde = new(2026, 12, 9, 18, 0, 0, DateTimeKind.Utc); // 15h em Brasília

    // #3681 (R01): saudação de garçom, com o período do dia no fuso da loja; faixas e viradas.
    [Theory]
    [InlineData(0, 0, "boa noite")]
    [InlineData(4, 59, "boa noite")]
    [InlineData(5, 0, "bom dia")]
    [InlineData(11, 59, "bom dia")]
    [InlineData(12, 0, "boa tarde")]
    [InlineData(17, 59, "boa tarde")]
    [InlineData(18, 0, "boa noite")]
    [InlineData(23, 59, "boa noite")]
    public void Saudacao_TrazOPeriodoDoDiaNoFusoDaLoja(int hora, int minuto, string periodo)
    {
        var utc = new DateTime(2026, 12, 9, 0, 0, 0, DateTimeKind.Utc).AddHours(hora + 3).AddMinutes(minuto);
        var configuracao = ConfiguracaoAtendimento.CriarPadrao(Guid.Empty);

        SaudacaoAtendimento.Montar(configuracao, "Maria", Link, agoraUtc: utc)
            .Should().Be($"Olá, Maria, {periodo}! Seja bem-vindo! Em que posso te ajudar?");
        SaudacaoAtendimento.Montar(configuracao, null, Link, agoraUtc: utc)
            .Should().Be($"Olá, {periodo}! Seja bem-vindo! Em que posso te ajudar?");
    }

    [Fact]
    public void ValorGravadoIgualAoPadraoAntigo_ELidoComoONovo()
    {
        var configuracao = ConfiguracaoAtendimento.CriarPadrao(Guid.Empty);
        configuracao.Atualizar(null, null, "Oi! Aqui é a Casa da Baba.", "Oi, {nome}! Que bom ter você de volta.", null, null, null, null, null);

        SaudacaoAtendimento.Montar(configuracao, null, Link, agoraUtc: Tarde)
            .Should().Be("Olá, boa tarde! Seja bem-vindo! Em que posso te ajudar?");
        SaudacaoAtendimento.Montar(configuracao, "Paula", Link, agoraUtc: Tarde)
            .Should().Be("Olá, Paula, boa tarde! Seja bem-vindo! Em que posso te ajudar?");
    }

    // #3681: todo padrão já gravado (S05, #2898, migração SaudacaoSemLinkDoCardapio) sai como o novo.
    [Theory]
    [InlineData("Oi! Aqui é a Casa da Baba.")]
    [InlineData("Oi! Seja bem-vindo(a) à Casa da Baba 🍝")]
    [InlineData("Oi! Seja bem-vindo(a) à Casa da Baba 🍝 Dá uma olhada no nosso cardápio: {link}")]
    public void PrimeiroContato_PadraoAntigoGravado_ELidoComoONovo(string gravado)
    {
        var configuracao = ConfiguracaoAtendimento.CriarPadrao(Guid.Empty);
        configuracao.Atualizar(null, null, gravado, null, null, null, null, null, null);

        SaudacaoAtendimento.Montar(configuracao, null, Link, agoraUtc: Tarde)
            .Should().Be("Olá, boa tarde! Seja bem-vindo! Em que posso te ajudar?");
    }

    [Theory]
    [InlineData("Oi, {nome}! Que bom ter você de volta.")]
    [InlineData("Oi, {nome}! Que bom te ver de novo por aqui.")]
    [InlineData("Oi, {nome}! Que bom te ver de novo por aqui. Segue nosso cardápio: {link}")]
    public void Retorno_PadraoAntigoGravado_ELidoComoONovo(string gravado)
    {
        var configuracao = ConfiguracaoAtendimento.CriarPadrao(Guid.Empty);
        configuracao.Atualizar(null, null, null, gravado, null, null, null, null, null);

        SaudacaoAtendimento.Montar(configuracao, "Paula", Link, agoraUtc: Tarde)
            .Should().Be("Olá, Paula, boa tarde! Seja bem-vindo! Em que posso te ajudar?");
    }

    [Fact]
    public void PrimeiroContato_Padrao_SaiSemLink()
    {
        var texto = SaudacaoAtendimento.Montar(ConfiguracaoAtendimento.CriarPadrao(Guid.Empty), null, Link);

        texto.Should().NotContain(Link).And.NotContain("{link}").And.NotContain("cardápio");
    }

    [Fact]
    public void Retorno_Padrao_SaiPeloNomeESemLink()
    {
        var texto = SaudacaoAtendimento.Montar(ConfiguracaoAtendimento.CriarPadrao(Guid.Empty), "Maria", Link);

        texto.Should().StartWith("Olá, Maria, ").And.NotContain(Link).And.NotContain("{link}").And.NotContain("{periodo}");
    }

    [Fact]
    public void TextoDaLojaComLink_RecebeOLink()
    {
        var configuracao = ConfiguracaoAtendimento.CriarPadrao(Guid.Empty);
        configuracao.Atualizar(null, null, "Oi! Nosso cardápio: {link}", null, null, null, null, null, null);

        SaudacaoAtendimento.Montar(configuracao, null, Link).Should().StartWith($"Oi! Nosso cardápio: {Link}");
    }

    [Fact]
    public void TextoDaLojaSemLink_NaoGanhaLinkAnexado()
    {
        var configuracao = ConfiguracaoAtendimento.CriarPadrao(Guid.Empty);
        configuracao.Atualizar(null, null, "Oi! Como posso ajudar?", null, null, null, null, null, null);

        SaudacaoAtendimento.Montar(configuracao, null, Link).Should().NotContain(Link);
    }

    // #3379: "a Casa já responde" anuncia robô; a frase de espera padrão gravada não sai mais. A da loja continua.
    [Fact]
    public void FraseDeEsperaPadrao_NaoSai()
    {
        var configuracao = ConfiguracaoAtendimento.CriarPadrao(Guid.Empty);
        configuracao.FraseEspera = ConfiguracaoAtendimento.FraseEsperaPadrao;

        SaudacaoAtendimento.Montar(configuracao, "Paula", Link, agoraUtc: Tarde).Should().Be("Olá, Paula, boa tarde! Seja bem-vindo! Em que posso te ajudar?");

        configuracao.FraseEspera = "Já te atendo.";
        SaudacaoAtendimento.Montar(configuracao, "Paula", Link, agoraUtc: Tarde).Should().EndWith("Já te atendo.");
    }
}
