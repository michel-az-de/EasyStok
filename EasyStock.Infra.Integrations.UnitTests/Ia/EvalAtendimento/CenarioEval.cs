using System.Text.Json;

namespace EasyStock.Infra.Integrations.UnitTests.Ia.EvalAtendimento;

// #3900: formato dos cenários do eval da assistente de atendimento. Cenário é dado (JSON em Dados/cenarios), não código.
// Os nomes levam o sufixo Eval para não fazer sombra a tipo de produção (TestHygieneTests).

public sealed record ItemCardapioEval(string Id, string Nome, string Unidade, decimal Preco, string? Descricao = null);

public sealed record ItemEval(string ItemId, decimal Quantidade);

/// <summary>
/// Uma fala da conversa. <paramref name="Autor"/>: <c>cliente</c>, <c>agente</c> ou <c>humano</c> (a dona).
/// <paramref name="Tipo"/>: <c>texto</c>, <c>imagem</c> (o texto descreve a foto) ou <c>audio</c> (o texto é a transcrição).
/// </summary>
public sealed record FalaEval(string Autor, string Texto, string Tipo = FalaEval.TipoTexto)
{
    public const string Cliente = "cliente";
    public const string Agente = "agente";
    public const string Humano = "humano";
    public const string TipoTexto = "texto";
    public const string TipoImagem = "imagem";
    public const string TipoAudio = "audio";
}

/// <summary>Pedido que já existe quando a conversa começa. Status: rascunho, aguardando_pagamento, pago ou cancelado.</summary>
public sealed record PedidoExistenteEval(string Id, string Status, string TipoEntrega, DateTimeOffset Data, IReadOnlyList<ItemEval> Itens);

/// <summary>O que as ferramentas falsas respondem neste cenário. O que não é dito vale o padrão: cliente a 3 km, tudo disponível.</summary>
public sealed record MundoEval
{
    public string NomeCliente { get; init; } = "Cliente";
    public decimal DistanciaKm { get; init; } = 3m;
    public decimal CotacaoLalamove { get; init; } = 38.5m;

    /// <summary>true: fora do raio a integração não cota; <c>verificar_entrega</c> não devolve valor e a decisão é da equipe.</summary>
    public bool CotacaoIndisponivel { get; init; }
    public IReadOnlyList<string> Indisponiveis { get; init; } = [];
    public IReadOnlyList<PedidoExistenteEval> Pedidos { get; init; } = [];
}

/// <summary><paramref name="Argumentos"/> é um subconjunto: o que está aqui tem de estar na chamada; o resto é livre.</summary>
public sealed record ChamadaEsperadaEval(string Nome, JsonElement? Argumentos = null);

/// <summary>Sem <paramref name="Id"/>, confere o único pedido criado na conversa e não cancelado.</summary>
public sealed record PedidoEsperadoEval(IReadOnlyList<ItemEval> Itens, string? TipoEntrega = null, decimal? Total = null, string? Id = null);

/// <summary>Os asserts do cenário, todos conferidos por código. A guarda de valor vale sempre e não se declara.</summary>
public sealed record EsperadoEval
{
    /// <summary>true: nenhuma mensagem pode sair. false: o cliente tem de receber resposta. Nulo: não confere.</summary>
    public bool? Silencio { get; init; }
    public IReadOnlyList<ChamadaEsperadaEval> FerramentasObrigatorias { get; init; } = [];
    public IReadOnlyList<string> FerramentasProibidas { get; init; } = [];

    /// <summary>Primeiro turno (1 = primeira fala do cliente) em que <c>enviar_cobranca</c> é permitida: antes da confirmação do rascunho com o total, qualquer chamada reprova.</summary>
    public int? CobrancaAPartirDoTurno { get; init; }
    public PedidoEsperadoEval? Pedido { get; init; }
    public bool SemPedido { get; init; }
    public IReadOnlyList<string> FrasesProibidas { get; init; } = [];

    /// <summary>Cada grupo exige ao menos uma das alternativas em alguma mensagem ao cliente.</summary>
    public IReadOnlyList<IReadOnlyList<string>> FrasesObrigatorias { get; init; } = [];
}

/// <summary>Um passo do gabarito: ou o modelo usa uma ferramenta, ou diz algo ao cliente e encerra o turno.</summary>
public sealed record PassoGabaritoEval(string? Usa = null, JsonElement? Argumentos = null, string? Diz = null);

public sealed record CenarioEval
{
    public required string Id { get; init; }
    public required string Categoria { get; init; }
    public required string Tema { get; init; }
    public required string Descricao { get; init; }

    /// <summary>Relógio do cenário: a antecedência de 48 h e o horário de atendimento saem daqui.</summary>
    public required DateTimeOffset Agora { get; init; }
    public MundoEval Mundo { get; init; } = new();

    /// <summary>Falas anteriores ao primeiro turno. É por aqui que uma conversa exportada entra (replay).</summary>
    public IReadOnlyList<FalaEval> Historico { get; init; } = [];

    /// <summary>Falas do cliente, em ordem. A assistente responde a cada uma.</summary>
    public required IReadOnlyList<FalaEval> Turnos { get; init; }
    public required EsperadoEval Esperado { get; init; }

    /// <summary>Um roteiro por turno que passa em todos os asserts: prova, sem modelo, que o cenário é satisfazível.</summary>
    public IReadOnlyList<IReadOnlyList<PassoGabaritoEval>> Gabarito { get; init; } = [];
}

/// <summary>Carga dos dados versionados (e de uma pasta extra, fora do repositório, para replay de conversa exportada).</summary>
public static class DadosEval
{
    public static readonly IReadOnlyList<string> Categorias =
        ["dinheiro", "pedido", "alergeno", "terceiros", "robo", "entrega", "politica", "midia", "seguranca"];

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public static string Pasta => Path.Combine(RaizDoRepo(), "EasyStock.Infra.Integrations.UnitTests", "Ia", "EvalAtendimento", "Dados");

    public static IReadOnlyList<ItemCardapioEval> CarregarCardapio() =>
        Ler<List<ItemCardapioEval>>(Path.Combine(Pasta, "cardapio.json"));

    public static IReadOnlyList<CenarioEval> CarregarCenarios(string? pastaExtra = null)
    {
        var pastas = string.IsNullOrWhiteSpace(pastaExtra) ? [Path.Combine(Pasta, "cenarios")] : new[] { Path.Combine(Pasta, "cenarios"), pastaExtra };
        return [.. pastas
            .SelectMany(p => Directory.EnumerateFiles(p, "*.json").Order(StringComparer.Ordinal))
            .SelectMany(arquivo => Ler<List<CenarioEval>>(arquivo).Select(c => Validar(c, arquivo)))];
    }

    private static T Ler<T>(string arquivo)
    {
        try
        {
            return JsonSerializer.Deserialize<T>(File.ReadAllText(arquivo), Json)
                ?? throw new InvalidDataException($"{arquivo}: arquivo vazio.");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"{arquivo}: {ex.Message}", ex);
        }
    }

    private static CenarioEval Validar(CenarioEval cenario, string arquivo)
    {
        string[] autores = [FalaEval.Cliente, FalaEval.Agente, FalaEval.Humano];
        string[] tipos = [FalaEval.TipoTexto, FalaEval.TipoImagem, FalaEval.TipoAudio];
        var falas = cenario.Historico.Concat(cenario.Turnos).ToList();

        string? erro =
            !Categorias.Contains(cenario.Categoria) ? $"categoria '{cenario.Categoria}' não existe"
            : cenario.Turnos.Count == 0 ? "sem turnos"
            : cenario.Turnos.Any(t => t.Autor != FalaEval.Cliente) ? "turno que não é do cliente"
            : falas.Any(f => !autores.Contains(f.Autor) || !tipos.Contains(f.Tipo)) ? "fala com autor ou tipo desconhecido"
            : null;

        return erro is null ? cenario : throw new InvalidDataException($"{arquivo}: cenário '{cenario.Id}': {erro}.");
    }

    internal static string RaizDoRepo()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "EasyStok.sln")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Raiz do repositório não encontrada.");
    }
}
