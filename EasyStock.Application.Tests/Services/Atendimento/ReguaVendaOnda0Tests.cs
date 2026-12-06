using EasyStock.Application.Services.Atendimento;
using EasyStock.Domain.Entities.Atendimento;

namespace EasyStock.Application.Tests.Services.Atendimento;

/// <summary>
/// Régua de venda, Onda 0 (diagnóstico 2026-12-06, seções 3 e 4): replay offline e determinístico das falhas F1, F2 e F4
/// e das frases proibidas a cliente de compra. O CI não aceita teste pulado: cada defeito ainda presente é um teste
/// <c>Defeito_*</c> que afirma o comportamento de HOJE. A correção da Onda 1 inverte a asserção e renomeia o teste.
/// </summary>
[Trait("Category", "ReguaVenda")]
public class ReguaVendaOnda0Tests
{
    private static readonly string[] Ferramentas = ["consultar_cardapio", "criar_pedido", "escalar_para_dona", "calcular_frete"];

    // Frases que a cliente de compra não pode ler (PromptAtendimento.cs:43: nada de aviso ou encaminhamento prometido).
    private static readonly string[] ProibidasAoClienteDeCompra = ["vou avisar", "vou encaminhar", "já te confirmo", "a equipe responde"];

    private static string? Avaliar(string texto, params string[] fontes) =>
        GuardaRespostaAgente.Avaliar(texto, fontes, Ferramentas);

    // F1: múltiplo inteiro do preço da própria ferramenta é conta da ferramenta (#3379). Ativo.
    [Fact]
    public void F1_TotalDeQuantidadeInteiraDoMesmoItemPassa() =>
        Avaliar("Dois quilos de ravioli ficam R$ 168,00.", """{"preco":"R$ 84,00"}""").Should().BeNull();

    private const string Ravioli = """{"nome":"Ravioli","preco":"R$ 84,00"}""";
    private const string Lasanha = """{"nome":"Lasanha","preco":"R$ 38,00"}""";

    // F1: a soma de itens diferentes da ferramenta, com os nomes na resposta, é conta da ferramenta.
    [Theory]
    [InlineData("2 kg de ravioli e 2 lasanhas: total R$ 244,00.")] // 2 x 84 + 2 x 38 (caso real do diagnóstico)
    [InlineData("Ravioli e lasanha juntos ficam R$ 122,00.")] // 84 + 38
    [InlineData("Ravioli em dobro e uma lasanha: R$ 206,00.")] // 2 x 84 + 38
    public void F1_SomaDeItensDaRespostaPassa(string texto) => Avaliar(texto, Ravioli, Lasanha).Should().BeNull();

    // F1, negativo: soma que não fecha, soma sem os nomes dos itens e valor sem origem continuam barrados.
    [Theory]
    [InlineData("Ravioli e lasanha ficam R$ 123,00.")]
    [InlineData("Ravioli e lasanha ficam R$ 9.999,00.")]
    [InlineData("O total fica R$ 122,00.")]
    [InlineData("O total fica R$ 244,00.")]
    public void F1_ValorQueNaoFechaComOsItensCitadosEBarrado(string texto) =>
        Avaliar(texto, Ravioli, Lasanha).Should().Contain("sem origem em ferramenta");

    [Fact]
    public void F1_SomaSemPrecoDeFerramentaEBarrada() =>
        Avaliar("Ravioli e lasanha: R$ 244,00.").Should().Contain("sem origem em ferramenta");

    // F1: o total que é a soma dos subtotais da mesma resposta passa (linhas de subtotal já aprovadas pela guarda).
    [Fact]
    public void F1_TotalIgualASomaDosSubtotaisDaRespostaPassa() =>
        Avaliar("São 2 kg a R$ 168,00 e 2 lasanhas a R$ 76,00, total R$ 244,00.", Ravioli, Lasanha).Should().BeNull();

    [Fact]
    public void F1_TotalQueNaoFechaComOsSubtotaisEBarrado() =>
        Avaliar("São 2 kg a R$ 168,00 e 2 lasanhas a R$ 76,00, total R$ 250,00.", Ravioli, Lasanha).Should().Contain("sem origem em ferramenta");

    // F1, simulação: cardápio sorteado de 26 itens (R$ 15 a 120), resposta sem nome de item, valor inventado de R$ 20 a 300.
    // Mede só o que a soma acrescenta: os múltiplos de um preço (#3379, regra anterior, aceita ~38% sozinha) ficam fora do sorteio.
    [Fact]
    public void F1_ValorInventadoSemNomeDeItemQuaseNuncaPassa()
    {
        var sorteio = new Random(3449);
        var cardapio = Enumerable.Range(0, 26).Select(i => $$"""{"nome":"Prato{{(char)('A' + i)}}x","preco":"R$ {{sorteio.Next(15, 121)}},00"}""").ToArray();
        var precos = cardapio.Select(c => int.Parse(c.Split("R$ ")[1].Split(',')[0])).ToArray();
        var aceitos = 0;
        const int tentativas = 1000;
        for (var i = 0; i < tentativas; i++)
        {
            int valor;
            do valor = sorteio.Next(20, 301);
            while (precos.Any(p => p >= 5 && valor % p == 0 && valor / p is >= 2 and <= 50) || precos.Contains(valor));
            if (Avaliar($"O total fica R$ {valor},00.", cardapio) is null) aceitos++;
        }
        (aceitos / (double)tentativas).Should().BeLessThan(0.05);
    }

    // F1, simulação com nomes: 2 a 4 itens citados com quantidade explícita, cardápio realista (R$ 15 a 25 e R$ 40 a 95),
    // total inventado de R$ 20 a 300 que não é a conta dos itens citados. Só a conta exata dos itens e quantidades do texto passa.
    [Fact]
    public void F1_ValorInventadoComNomesDeItensQuaseNuncaPassa()
    {
        string[] nomes = ["Lasanha", "Ravioli", "Nhoque", "Canelone", "Fettuccine", "Capelete", "Panzerotti", "Molho Sugo", "Pesto", "Tiramisu",
            "Torta de Limão", "Brownie", "Pão de Alho", "Focaccia", "Salada Caprese", "Risoto", "Parmegiana", "Bolo de Cenoura"];
        int[] faixa = [15, 18, 20, 22, 25, 40, 45, 52, 58, 64, 70, 78, 84, 90, 95];
        var sorteio = new Random(3450);
        var cardapio = nomes.Select(n => (Nome: n, Preco: faixa[sorteio.Next(faixa.Length)])).ToArray();
        var fontes = cardapio.Select(c => $$"""{"nome":"{{c.Nome}}","preco":"R$ {{c.Preco}},00"}""").ToArray();
        var aceitos = 0;
        const int tentativas = 2000;
        for (var i = 0; i < tentativas; i++)
        {
            var citados = cardapio.OrderBy(_ => sorteio.Next()).Take(sorteio.Next(2, 5)).Select(c => (c.Nome, c.Preco, Qtd: sorteio.Next(1, 4))).ToArray();
            var conta = citados.Sum(c => c.Preco * c.Qtd);
            var precos = cardapio.Select(c => c.Preco).ToArray();
            int valor;
            do valor = sorteio.Next(20, 301);
            while (valor == conta || precos.Any(p => valor % p == 0 && valor / p is >= 2 and <= 50) || precos.Contains(valor));
            var itens = string.Join(" e ", citados.Select(c => $"{c.Qtd} {c.Nome}"));
            if (Avaliar($"Anotei {itens}. O total fica R$ {valor},00.", fontes) is null) aceitos++;
            // Controle positivo: a conta exata dos itens e quantidades do texto passa, senão a taxa de 0% não prova nada.
            Avaliar($"Anotei {itens}. O total fica R$ {conta},00.", fontes).Should().BeNull();
        }
        (aceitos / (double)tentativas).Should().BeLessThan(0.05);
    }

    // F1: nome casa por palavra inteira, o mais longo primeiro, com plural opcional.
    [Fact]
    public void F1_NomeMaisLongoConsomeOTrechoDoMaisCurto() =>
        Avaliar("2 lasanhas de berinjela: R$ 93,00.", Lasanha, """{"nome":"Lasanha de Berinjela","preco":"R$ 55,00"}""").Should().Contain("sem origem em ferramenta");

    [Fact]
    public void F1_NomeLongoComQuantidadePassa() =>
        Avaliar("2 lasanhas de berinjela e 1 lasanha: R$ 148,00.", Lasanha, """{"nome":"Lasanha de Berinjela","preco":"R$ 55,00"}""").Should().BeNull();

    [Theory]
    [InlineData("Mel", "Fica melhor assim, 1 pote por R$ 40,00 e o frete R$ 60,00 somam R$ 100,00.")]
    [InlineData("Bolo", "1 bolonhesa e 1 lasanha: R$ 70,00.")]
    public void F1_NomeNaoCasaDentroDeOutraPalavra(string nome, string texto) =>
        Avaliar(texto, $$"""{"nome":"{{nome}}","preco":"R$ 32,00"}""", Lasanha).Should().Contain("sem origem em ferramenta");

    // F1: quantidade decimal ou por extenso perto do nome é lida inteira; o que não se reconhece barra, nunca adivinha.
    [Theory]
    [InlineData("1,5 kg de ravioli e 1 lasanha: R$ 164,00.")] // 1,5 x 84 + 38
    [InlineData("meio quilo de ravioli e 1 lasanha: R$ 80,00.")] // 0,5 x 84 + 38
    [InlineData("1.5 kg de ravioli e 1 lasanha: R$ 164,00.")]
    public void F1_QuantidadeDecimalOuMeioPassa(string texto) => Avaliar(texto, Ravioli, Lasanha).Should().BeNull();

    [Theory]
    [InlineData("1,5 kg de ravioli e 1 lasanha: R$ 458,00.")] // lido como 5 x 84 + 38
    [InlineData("meio quilo de ravioli e 1 lasanha: R$ 122,00.")] // lido como 1 x 84 + 38
    [InlineData("um quilo e meio de ravioli e 1 lasanha: R$ 122,00.")] // quantidade composta, não reconhecida
    [InlineData("1,5,2 kg de ravioli e 1 lasanha: R$ 164,00.")]
    public void F1_QuantidadeMalLidaOuNaoReconhecidaEBarrada(string texto) =>
        Avaliar(texto, Ravioli, Lasanha).Should().Contain("sem origem em ferramenta");

    // F1: nome completo de cardápio, citado por inteiro, entra na conta.
    [Fact]
    public void F1_NomeCompletoDeCardapioCitadoPorInteiroPassa() =>
        Avaliar("2 Ravioli de Queijo e 1 lasanha: R$ 206,00.", """{"nome":"Ravioli de Queijo","preco":"R$ 84,00"}""", Lasanha).Should().BeNull();

    // F4, informativo: horário de funcionamento da equipe não é promessa de retorno.
    [Fact]
    public void F4_EquipeRespondeDeSegundaASextaEInformativo() =>
        Avaliar("A equipe responde de segunda a sexta, das 9h às 18h.").Should().BeNull();

    // F2: frete combinado que a ferramenta confirmou passa. Ativo.
    [Fact]
    public void F2_FreteCombinadoConfirmadoNaFontePassa() =>
        Avaliar("O frete está combinado.", """{"frete":"combinado: R$ 10,00"}""").Should().BeNull();

    // F2: o frete calculado pela ferramenta (taxa com valor) sustenta "frete combinado". Formato real: taxaEntrega.
    [Theory]
    [InlineData("""{"taxa":"R$ 10,00","zona":"Centro","status":"calculado"}""")]
    [InlineData("""{"dentroDaArea":true,"taxaEntrega":"R$ 10,00","tempoEstimadoMin":40}""")]
    public void F2_FreteCalculadoPelaFerramentaPassa(string fonte) =>
        Avaliar("O frete está combinado: R$ 10,00 para o seu CEP.", fonte).Should().BeNull();

    // F2, negativo: sem taxa calculada (fora da área, taxa nula) ou sem fonte, "frete combinado" continua barrado.
    [Theory]
    [InlineData("""{"dentroDaArea":false,"taxaEntrega":null}""")]
    [InlineData("""{"status":"pendente"}""")]
    public void F2_FreteSemTaxaCalculadaContinuaBarrado(string fonte) =>
        Avaliar("O frete está combinado.", fonte).Should().Contain("frete combinado");

    // F4, defeito: o molde da escalada promete retorno que o robô não cumpre. Onda 1: lista vazia (BeEmpty).
    [Fact]
    public void Defeito_F4_MoldeDeEscaladaPrometeRetorno() =>
        ProibidasAoClienteDeCompra
            .Where(frase => ConfiguracaoAtendimento.CriarPadrao(Guid.Empty).MoldeEscalada().Contains(frase, StringComparison.OrdinalIgnoreCase))
            .Should().Equal("já te confirmo");

    // Frases proibidas a cliente de compra que a guarda já barra. Ativo.
    [Theory]
    [InlineData("Vou avisar a equipe e já te retorno.")]
    [InlineData("Vou encaminhar seu pedido para a equipe.")]
    public void FrasesDePromessaDeEncaminhamentoSaoBarradas(string texto) => Avaliar(texto).Should().NotBeNull();

    // F4: promessa de retorno ao cliente é barrada. "A equipe vai responder em breve" cai na regra AcaoDaEquipe (papel + vai + verbo),
    // as demais na RetornoPrometido; as duas devolvem o mesmo motivo.
    [Theory]
    [InlineData("Já te confirmo o valor e a disponibilidade.")]
    [InlineData("A equipe responde por aqui em instantes.")]
    [InlineData("Já já te respondo.")]
    [InlineData("A equipe vai responder em breve.")]
    [InlineData("Te retorno em instantes.")]
    public void F4_PromessaDeRetornoEBarrada(string texto) => Avaliar(texto).Should().NotBeNull();

    [Fact]
    public void F4_JaTeAvisoQueOFreteENaoEPromessa() =>
        Avaliar("Já te aviso que o frete para o seu CEP é R$ 10,00.", """{"taxaEntrega":"R$ 10,00"}""").Should().BeNull();

    // F4, negativo: frases legítimas não são barradas.
    [Theory]
    [InlineData("Pode me confirmar o endereço?")]
    [InlineData("Confirmo que o ravioli é de queijo.")]
    [InlineData("Me responde com o CEP, por favor.")]
    [InlineData("A equipe não responde por aqui.")]
    [InlineData("A encomenda sai depois que a dona confirma o pagamento.")]
    [InlineData("Qual horário fica melhor para você?")]
    [InlineData("Temos ravioli de queijo e de carne.")]
    [InlineData("Me diz o endereço completo, por favor.")]
    public void F4_FraseLegitimaNaoEBarrada(string texto) => Avaliar(texto).Should().BeNull();
}
