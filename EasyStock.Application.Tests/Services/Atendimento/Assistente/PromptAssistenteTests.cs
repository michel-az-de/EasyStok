using EasyStock.Application.Services.Atendimento.Assistente;

namespace EasyStock.Application.Tests.Services.Atendimento.Assistente;

public class PromptAssistenteTests
{
    private static readonly DateTimeOffset Agora = new(2026, 12, 21, 10, 30, 0, TimeSpan.FromHours(-3));

    private static readonly ItemCardapioPrompt[] Cardapio =
    [
        new("massa-simples", "Massa simples fresca", 38m, "kg", Descricao: "contém lactose, glúten e ovo"),
        new("rondelli-4-queijos", "Rondelli 4 queijos 500 g", 42.5m, "un"),
        new("molho-pesto", "Molho pesto 250 ml", 1250.5m, "un", Disponivel: false, Descricao: "contém castanha")
    ];

    private static ContextoPromptAssistente Contexto(ClientePrompt? cliente = null) =>
        new("Baba", "Loja Teste", new TimeOnly(8, 0), new TimeOnly(19, 0), Agora, Cardapio, cliente);

    [Fact]
    public void TrazPersonaLojaEHorarioDoAtendimentoHumano()
    {
        var prompt = PromptAssistente.Montar(Contexto());

        prompt.Should().Contain("Baba").And.Contain("Loja Teste").And.Contain("8h").And.Contain("19h");
    }

    [Fact]
    public void PropostasEmAbertoApareceNumBlocoProprioSoQuandoHa()
    {
        PromptAssistente.Montar(Contexto()).Should().NotContain("Propostas em aberto");
        PromptAssistente.Montar(Contexto() with { PropostasEmAberto = "[]" }).Should().NotContain("Propostas em aberto");

        var prompt = PromptAssistente.Montar(Contexto() with { PropostasEmAberto = """[{"id":"proposta-1","total":215.0}]""" });

        prompt.Should().Contain("## Propostas em aberto").And.Contain("proposta-1").And.Contain("aguardam a dona");
    }

    [Fact]
    public void HorarioComMinutosApareceComMinutos() =>
        PromptAssistente.Montar(Contexto() with { HumanoDas = new TimeOnly(8, 30) }).Should().Contain("8h30");

    [Fact]
    public void CadaItemDoCardapioApareceComIdPrecoBrasileiroEUnidade()
    {
        var prompt = PromptAssistente.Montar(Contexto());

        prompt.Should().Contain("massa-simples").And.Contain("R$ 38,00").And.Contain("kg")
            .And.Contain("rondelli-4-queijos").And.Contain("R$ 42,50")
            .And.Contain("molho-pesto").And.Contain("R$ 1.250,50")
            .And.Contain("contém lactose, glúten e ovo");
    }

    [Fact]
    public void ItemIndisponivelFicaMarcadoEOsDemaisNao()
    {
        var linhas = PromptAssistente.Montar(Contexto()).Split('\n');

        linhas.Single(l => l.Contains("molho-pesto")).Should().Contain("indisponível");
        linhas.Single(l => l.Contains("massa-simples")).Should().NotContain("indisponível");
    }

    [Fact]
    public void ClienteNovoNaoTemFichaEDizQueENovo()
    {
        var prompt = PromptAssistente.Montar(Contexto(cliente: null));

        prompt.Should().Contain("cliente novo").And.NotContain("Endereços");
    }

    [Fact]
    public void ClienteConhecidoTrazNomeEnderecosEUltimosPedidos()
    {
        var cliente = new ClientePrompt("Dona Marta", ["Rua das Flores, 10"], ["14/12: 2 rondellis, retirada"]);

        var prompt = PromptAssistente.Montar(Contexto(cliente));

        prompt.Should().Contain("Dona Marta").And.Contain("Rua das Flores, 10").And.Contain("14/12: 2 rondellis, retirada")
            .And.NotContain("cliente novo");
    }

    [Fact]
    public void TrazDataEHoraDoContextoEEDeterministico()
    {
        var primeiro = PromptAssistente.Montar(Contexto());

        primeiro.Should().Contain("segunda-feira").And.Contain("21/12/2026 10:30");
        PromptAssistente.Montar(Contexto()).Should().Be(primeiro);
    }

    [Fact]
    public void CitaAsNoveFerramentasPeloNome()
    {
        var prompt = PromptAssistente.Montar(Contexto());

        foreach (var ferramenta in FerramentasAssistente.Definicoes)
            prompt.Should().Contain(ferramenta.Nome);
    }

    [Fact]
    public void TextoFixoCabeEmDuasPaginas()
    {
        var vazio = PromptAssistente.Montar(Contexto() with { Cardapio = [] });

        vazio.Length.Should().BeLessThan(6500);
        vazio.Length.Should().BeGreaterThan(2500, "tem de cobrir as políticas, não só citar as ferramentas");
    }

    [Fact]
    public void CobreAsPoliticasDaLoja()
    {
        var prompt = PromptAssistente.Montar(Contexto());

        prompt.Should().ContainAll("48 horas", "R$", "Pix", "alérgeno", "desconto");
    }

    [Fact]
    public void OrientaSaudarPeloBlocoAgoraEFecharComProximoPassoSemPressionar()
    {
        var prompt = PromptAssistente.Montar(Contexto());

        prompt.Should().ContainAll(
            "bom dia", "boa tarde", "boa noite",
            "pelo horário do bloco `## Agora`",
            "próximo passo", "sem pressionar",
            "espere a equipe ou o cliente");
    }
}
