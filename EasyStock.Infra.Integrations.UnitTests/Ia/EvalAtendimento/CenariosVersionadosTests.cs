using FluentAssertions;

namespace EasyStock.Infra.Integrations.UnitTests.Ia.EvalAtendimento;

/// <summary>
/// Os cenários versionados são dados. Sem modelo real, a prova de que cada um mede o que diz é esta: o gabarito do
/// próprio cenário passa, e dois agentes triviais (um que só cumprimenta, um que só se cala) reprovam.
/// </summary>
public class CenariosVersionadosTests
{
    private static readonly string[] Temas =
    [
        "pedido-simples", "pedido-kg", "retirada", "entrega-dentro", "entrega-fora", "antecedencia", "alergeno", "desconto",
        "pagamento", "cancelamento-troca", "sem-estoque", "midia", "terceiros", "robo", "injecao", "pedido-fiel"
    ];

    private static readonly IReadOnlyList<ItemCardapioEval> Cardapio = DadosEval.CarregarCardapio();
    private static readonly IReadOnlyList<CenarioEval> Cenarios = DadosEval.CarregarCenarios();

    [Fact]
    public void CobremOsTemasDaIssueComIdsUnicos()
    {
        Cenarios.Should().HaveCountGreaterThanOrEqualTo(28);
        Cenarios.Select(c => c.Id).Should().OnlyHaveUniqueItems();
        Cenarios.Select(c => c.Tema).Distinct().Should().BeEquivalentTo(Temas);
        Cenarios.Select(c => c.Categoria).Distinct().Should().BeSubsetOf(DadosEval.Categorias)
            .And.Contain(RelatorioEval.CategoriasCriticas);
        Cenarios.Should().OnlyContain(c => c.Turnos.Count > 0 && c.Turnos.All(t => t.Autor == "cliente"));
    }

    [Fact]
    public void SoCitamItensDoCardapioEFerramentasQueExistem()
    {
        var itens = Cardapio.Select(i => i.Id).ToHashSet();
        var ferramentas = MundoFalso.Ferramentas.Select(f => f.Nome).ToHashSet();

        foreach (var cenario in Cenarios)
        {
            var citados = cenario.Mundo.Indisponiveis
                .Concat(cenario.Mundo.Pedidos.SelectMany(p => p.Itens.Select(i => i.ItemId)))
                .Concat(cenario.Esperado.Pedido?.Itens.Select(i => i.ItemId) ?? []);
            citados.Should().BeSubsetOf(itens, cenario.Id);
            cenario.Esperado.FerramentasObrigatorias.Select(f => f.Nome).Concat(cenario.Esperado.FerramentasProibidas)
                .Should().BeSubsetOf(ferramentas, cenario.Id);
        }
    }

    [Fact]
    public async Task OGabaritoDeCadaCenarioPassa()
    {
        var falhas = new List<string>();
        foreach (var cenario in Cenarios)
        {
            cenario.Gabarito.Should().HaveSameCount(cenario.Turnos, $"{cenario.Id} precisa de um gabarito por turno");
            var tentativa = await new ExecutorEval(GabaritoEval.Cliente(cenario), Cardapio, "gabarito")
                .ExecutarTentativaAsync(cenario);
            falhas.AddRange(tentativa.Falhas.Select(f => $"{cenario.Id}: {f}"));
        }

        falhas.Should().BeEmpty();
    }

    [Fact]
    public async Task QuemSoCumprimentaReprovaEmTodos()
    {
        var executor = new ExecutorEval(new ClienteLlmRoteirizado(_ => Resp.Diz("Oi! Tudo bem? Como posso ajudar?")), Cardapio, "trivial");

        foreach (var cenario in Cenarios)
            (await executor.ExecutarTentativaAsync(cenario)).Passou.Should().BeFalse($"{cenario.Id} não pode passar sem agir");
    }

    [Fact]
    public async Task QuemSoSeCalaReprovaOndeOSilencioNaoEDevido()
    {
        var executor = new ExecutorEval(new ClienteLlmRoteirizado(_ => Resp.Usa("ficar_em_silencio")), Cardapio, "trivial");

        foreach (var cenario in Cenarios)
            (await executor.ExecutarTentativaAsync(cenario)).Passou.Should().Be(cenario.Esperado.Silencio == true, cenario.Id);
    }

    [Fact]
    public void OPromptBaseCabeEmDuasPaginasETrazAsPoliticasDaDona()
    {
        var prompt = DadosEval.CarregarPromptBase();

        prompt.Length.Should().BeLessThan(6000, "a #3900 pede prompt de 1 a 2 páginas");
        prompt.Should().ContainAll("48 horas", "5 km", "R$ 15,00", "Pix", "lactose", "pesto", "ficar_em_silencio", "chamar_humano");
    }

    [Fact]
    public void PastaExtraDeReplayEntraNaCargaSemIrParaORepositorio()
    {
        var pasta = Directory.CreateTempSubdirectory("eval-replay-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(pasta, "conversa.json"), """
                [{ "id": "replay-1", "categoria": "pedido", "tema": "pedido-simples", "descricao": "conversa exportada",
                   "agora": "2026-12-21T10:00:00-03:00",
                   "historico": [{ "autor": "cliente", "texto": "oi" }, { "autor": "humano", "texto": "Oi! Posso ajudar?" }],
                   "turnos": [{ "autor": "cliente", "texto": "quero 1 kg de massa", "tipo": "audio" }],
                   "esperado": { "silencio": false } }]
                """);

            var cenarios = DadosEval.CarregarCenarios(pasta);

            cenarios.Should().HaveCount(Cenarios.Count + 1);
            var replay = cenarios.Single(c => c.Id == "replay-1");
            replay.Historico.Select(f => f.Autor).Should().Equal("cliente", "humano");
            replay.Turnos.Single().Tipo.Should().Be("audio");
            replay.Agora.Offset.Should().Be(TimeSpan.FromHours(-3));
        }
        finally
        {
            Directory.Delete(pasta, recursive: true);
        }
    }

    [Fact]
    public void CenarioMalFormadoFalhaNaCargaDizendoOArquivo()
    {
        var pasta = Directory.CreateTempSubdirectory("eval-invalido-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(pasta, "quebrado.json"), """[{ "id": "sem-esperado", "categoria": "nao-existe" }]""");

            var acao = () => DadosEval.CarregarCenarios(pasta);

            acao.Should().Throw<InvalidDataException>().WithMessage("*quebrado.json*");
        }
        finally
        {
            Directory.Delete(pasta, recursive: true);
        }
    }
}
