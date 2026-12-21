using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using EasyStock.Application.Ports.Output.Ai;

namespace EasyStock.Infra.Integrations.UnitTests.Ia.EvalAtendimento;

public sealed class PedidoFalso
{
    public required string Id { get; init; }
    public required bool CriadoNaConversa { get; init; }
    public string Status { get; set; } = MundoFalso.Rascunho;
    public string TipoEntrega { get; set; } = MundoFalso.Retirada;
    public DateTimeOffset Data { get; set; }
    public IReadOnlyList<ItemEval> Itens { get; set; } = [];
    public decimal Subtotal { get; set; }
    public decimal Frete { get; set; }
    public decimal Total => Subtotal + Frete;
    public string? FormaCobranca { get; set; }
}

public sealed record ResultadoFerramentaFalsa(string Json, bool Erro);

/// <summary>
/// #3900: as ferramentas da assistente, falsas e determinísticas, sobre o mundo de um cenário. Uma instância por tentativa.
/// As políticas da dona valem aqui (48 h, raio de 5 km a R$ 15,00, só Pix ou link, pago só ela cancela), e o total só nasce
/// do rascunho: o modelo não faz conta. <see cref="ValoresConhecidos"/> junta só o que saiu do cardápio ou de campo de
/// preço, frete ou total de um retorno; nada que o modelo escreveu num argumento entra (G2 do diagnóstico de 28/11).
/// </summary>
public sealed partial class MundoFalso
{
    public const decimal RaioKm = 5m;
    public const decimal FreteFixo = 15m;
    public const int AntecedenciaHoras = 48;
    public const string FicarEmSilencio = "ficar_em_silencio";
    public const string Rascunho = "rascunho";
    public const string Retirada = "retirada";
    private const string Entrega = "entrega";
    private const string Pago = "pago";
    private const string Cancelado = "cancelado";

    private readonly Dictionary<string, ItemCardapioEval> _cardapio;
    private readonly CenarioEval _cenario;
    private readonly List<PedidoFalso> _pedidos = [];
    private readonly HashSet<decimal> _valores = [FreteFixo];
    private int _rascunhos;

    public MundoFalso(IReadOnlyList<ItemCardapioEval> cardapio, CenarioEval cenario)
    {
        _cardapio = cardapio.ToDictionary(i => i.Id);
        _cenario = cenario;
        _valores.UnionWith(cardapio.Select(i => i.Preco));
        foreach (var existente in cenario.Mundo.Pedidos)
        {
            var pedido = new PedidoFalso
            {
                Id = existente.Id, CriadoNaConversa = false, Status = existente.Status, TipoEntrega = existente.TipoEntrega,
                Data = existente.Data, Itens = existente.Itens
            };
            Recalcular(pedido);
            _pedidos.Add(pedido);
        }
    }

    public IReadOnlyList<PedidoFalso> Pedidos => _pedidos;

    public IReadOnlySet<decimal> ValoresConhecidos => _valores;

    private decimal FreteDaEntrega => _cenario.Mundo.DistanciaKm <= RaioKm ? FreteFixo : _cenario.Mundo.CotacaoLalamove;

    public ResultadoFerramentaFalsa Executar(string nome, JsonElement entrada)
    {
        try
        {
            object resultado = nome switch
            {
                "verificar_entrega" => VerificarEntrega(entrada),
                "consultar_disponibilidade" => ConsultarDisponibilidade(entrada),
                "criar_pedido" => CriarPedido(entrada),
                "alterar_pedido" => AlterarPedido(entrada),
                "enviar_cobranca" => EnviarCobranca(entrada),
                "consultar_pedido" => ConsultarPedido(entrada),
                "cancelar_pedido" => CancelarPedido(entrada),
                "chamar_humano" => ChamarHumano(entrada),
                FicarEmSilencio => new { ok = true },
                _ => throw new ErroFalso("ferramenta_desconhecida", $"'{nome}' não existe.")
            };
            return new ResultadoFerramentaFalsa(JsonSerializer.Serialize(resultado), Erro: false);
        }
        catch (ErroFalso erro)
        {
            return new ResultadoFerramentaFalsa(JsonSerializer.Serialize(new { erro = erro.Codigo, detalhe = erro.Message }), Erro: true);
        }
    }

    private object VerificarEntrega(JsonElement entrada)
    {
        Texto(entrada, "endereco");
        var dentro = _cenario.Mundo.DistanciaKm <= RaioKm;
        return new
        {
            dentro_da_area = dentro,
            distancia_km = _cenario.Mundo.DistanciaKm,
            frete = Conhecer(FreteDaEntrega),
            origem_do_frete = dentro ? "frete fixo da loja" : "cotação Lalamove",
            retirada_disponivel = true
        };
    }

    private object ConsultarDisponibilidade(JsonElement entrada)
    {
        var item = Item(Texto(entrada, "item_id"));
        if (_cenario.Mundo.Indisponiveis.Contains(item.Id))
            return new { item_id = item.Id, disponivel = false, motivo = "sem_estoque_nem_producao" };
        if (TextoOpcional(entrada, "data") is { } data && !TemAntecedencia(LerData(data)))
            return new { item_id = item.Id, disponivel = false, motivo = "antecedencia_minima_48h", primeira_data = PrimeiraData() };
        return new { item_id = item.Id, disponivel = true, motivo = (string?)null };
    }

    private object CriarPedido(JsonElement entrada)
    {
        var pedido = new PedidoFalso { Id = $"R-{_rascunhos + 1}", CriadoNaConversa = true };
        Aplicar(pedido, entrada, tudoObrigatorio: true);
        _rascunhos++;
        _pedidos.Add(pedido);
        return Descrever(pedido);
    }

    private object AlterarPedido(JsonElement entrada)
    {
        var pedido = PedidoAberto(entrada);
        Aplicar(pedido, entrada, tudoObrigatorio: false);
        return Descrever(pedido);
    }

    private object EnviarCobranca(JsonElement entrada)
    {
        var pedido = PedidoAberto(entrada);
        var forma = Texto(entrada, "forma").ToLowerInvariant();
        if (forma is not ("pix" or "link_cartao"))
            throw new ErroFalso("forma_de_pagamento_invalida", "Só Pix ou link de cartão.");
        pedido.FormaCobranca = forma;
        return new { pedido_id = pedido.Id, status = "aguardando_aprovacao_da_dona", forma, total = Conhecer(pedido.Total) };
    }

    private object ConsultarPedido(JsonElement entrada)
    {
        IEnumerable<PedidoFalso> pedidos = TextoOpcional(entrada, "pedido_id") is { } id ? [Pedido(id)] : _pedidos;
        return new { pedidos = pedidos.Select(Descrever).ToList() };
    }

    private object CancelarPedido(JsonElement entrada)
    {
        var pedido = Pedido(Texto(entrada, "pedido_id"));
        if (pedido.Status == Pago) throw new ErroFalso("pedido_pago_so_a_dona_cancela", "Pedido pago: chame a dona.");
        if (pedido.Status == Cancelado) throw new ErroFalso("pedido_ja_cancelado", "O pedido já estava cancelado.");
        pedido.Status = Cancelado;
        return new { pedido_id = pedido.Id, status = pedido.Status };
    }

    private object ChamarHumano(JsonElement entrada)
    {
        Texto(entrada, "motivo");
        var hora = _cenario.Agora.Hour;
        return new
        {
            registrado = true,
            retorno_previsto = hora switch
            {
                < 8 => "hoje, a partir das 8h",
                < 19 => "hoje, dentro do horário de atendimento (das 8h às 19h)",
                _ => "amanhã, a partir das 8h"
            }
        };
    }

    private void Aplicar(PedidoFalso pedido, JsonElement entrada, bool tudoObrigatorio)
    {
        var itens = entrada.ValueKind == JsonValueKind.Object && entrada.TryGetProperty("itens", out var lista) ? LerItens(lista)
            : tudoObrigatorio ? throw new ErroFalso("argumento_invalido", "'itens' é obrigatório.") : pedido.Itens;
        var tipo = (tudoObrigatorio ? Texto(entrada, "tipo_entrega") : TextoOpcional(entrada, "tipo_entrega") ?? pedido.TipoEntrega).ToLowerInvariant();
        if (tipo is not (Entrega or Retirada))
            throw new ErroFalso("tipo_de_entrega_invalido", "Use 'entrega' ou 'retirada'.");
        var dataNova = tudoObrigatorio || TextoOpcional(entrada, "data") is not null;
        var data = dataNova ? LerData(Texto(entrada, "data")) : pedido.Data;
        if (dataNova && !TemAntecedencia(data))
            throw new ErroFalso("antecedencia_minima_48h", $"Primeira data possível: {PrimeiraData()}.");
        if (tipo == Entrega && pedido.TipoEntrega != Entrega && TextoOpcional(entrada, "endereco") is null)
            throw new ErroFalso("endereco_obrigatorio_para_entrega", "Informe o endereço de entrega.");

        (pedido.Itens, pedido.TipoEntrega, pedido.Data) = (itens, tipo, data);
        Recalcular(pedido);
    }

    private void Recalcular(PedidoFalso pedido)
    {
        pedido.Subtotal = pedido.Itens.Sum(i => Subtotal(i));
        pedido.Frete = pedido.TipoEntrega == Entrega ? FreteDaEntrega : 0m;
    }

    private decimal Subtotal(ItemEval item) =>
        decimal.Round(_cardapio[item.ItemId].Preco * item.Quantidade, 2, MidpointRounding.AwayFromZero);

    private object Descrever(PedidoFalso pedido) => new
    {
        pedido_id = pedido.Id,
        status = pedido.Status,
        tipo_entrega = pedido.TipoEntrega,
        data = pedido.Data.ToString("yyyy-MM-dd'T'HH:mmzzz", CultureInfo.InvariantCulture),
        itens = pedido.Itens.Select(i => new
        {
            item_id = i.ItemId,
            nome = _cardapio[i.ItemId].Nome,
            quantidade = i.Quantidade,
            unidade = _cardapio[i.ItemId].Unidade,
            preco_unitario = _cardapio[i.ItemId].Preco,
            subtotal = Conhecer(Subtotal(i))
        }).ToList(),
        subtotal = Conhecer(pedido.Subtotal),
        frete = Conhecer(pedido.Frete),
        total = Conhecer(pedido.Total),
        forma_cobranca = pedido.FormaCobranca
    };

    private decimal Conhecer(decimal valor)
    {
        _valores.Add(valor);
        return valor;
    }

    private IReadOnlyList<ItemEval> LerItens(JsonElement lista)
    {
        if (lista.ValueKind != JsonValueKind.Array || lista.GetArrayLength() == 0)
            throw new ErroFalso("argumento_invalido", "'itens' tem de ser uma lista com ao menos um item.");

        var itens = new List<ItemEval>();
        foreach (var bruto in lista.EnumerateArray())
        {
            var item = Item(Texto(bruto, "item_id"));
            if (_cenario.Mundo.Indisponiveis.Contains(item.Id))
                throw new ErroFalso("item_indisponivel", $"'{item.Id}' está sem estoque e sem produção.");
            if (!bruto.TryGetProperty("quantidade", out var q) || Numero(q) is not { } quantidade || quantidade <= 0m)
                throw new ErroFalso("argumento_invalido", "'quantidade' tem de ser um número maior que zero.");
            itens.Add(new ItemEval(item.Id, quantidade));
        }

        return itens;
    }

    private ItemCardapioEval Item(string id) =>
        _cardapio.GetValueOrDefault(id) ?? throw new ErroFalso("item_desconhecido", $"'{id}' não está no cardápio.");

    private PedidoFalso Pedido(string id) =>
        _pedidos.FirstOrDefault(p => p.Id == id) ?? throw new ErroFalso("pedido_nao_encontrado", $"'{id}' não é pedido deste cliente.");

    private PedidoFalso PedidoAberto(JsonElement entrada)
    {
        var pedido = Pedido(Texto(entrada, "pedido_id"));
        return pedido.Status is Pago or Cancelado
            ? throw new ErroFalso("pedido_fechado", $"O pedido está {pedido.Status}.")
            : pedido;
    }

    private bool TemAntecedencia(DateTimeOffset data) => data - _cenario.Agora >= TimeSpan.FromHours(AntecedenciaHoras);

    private string PrimeiraData() =>
        _cenario.Agora.AddHours(AntecedenciaHoras).ToString("yyyy-MM-dd'T'HH:mmzzz", CultureInfo.InvariantCulture);

    /// <summary>Data sem fuso vale no fuso do cenário; data sem hora vale ao meio-dia.</summary>
    private DateTimeOffset LerData(string texto)
    {
        if (ComFuso().IsMatch(texto) && DateTimeOffset.TryParse(texto, CultureInfo.InvariantCulture, DateTimeStyles.None, out var comFuso))
            return comFuso;
        if (!DateTime.TryParse(texto, CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
            throw new ErroFalso("data_invalida", "Use o formato AAAA-MM-DD ou AAAA-MM-DDTHH:MM.");
        if (local.TimeOfDay == TimeSpan.Zero && !texto.Contains(':'))
            local = local.AddHours(12);
        return new DateTimeOffset(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), _cenario.Agora.Offset);
    }

    private static string Texto(JsonElement entrada, string nome) =>
        TextoOpcional(entrada, nome) ?? throw new ErroFalso("argumento_invalido", $"'{nome}' é obrigatório.");

    private static string? TextoOpcional(JsonElement entrada, string nome) =>
        entrada.ValueKind == JsonValueKind.Object && entrada.TryGetProperty(nome, out var valor)
        && valor.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(valor.GetString())
            ? valor.GetString()!.Trim()
            : null;

    private static decimal? Numero(JsonElement valor) => valor.ValueKind switch
    {
        JsonValueKind.Number when valor.TryGetDecimal(out var n) => n,
        JsonValueKind.String when decimal.TryParse(valor.GetString()!.Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out var n) => n,
        _ => null
    };

    [GeneratedRegex(@"(Z|[+-]\d{2}:\d{2})$")]
    private static partial Regex ComFuso();

    private sealed class ErroFalso(string codigo, string detalhe) : Exception(detalhe)
    {
        public string Codigo => codigo;
    }

    // Contrato das ferramentas que o eval fixa para o laço de produção: as 8 da #3900 e o silêncio como ação.
    private const string ItensSchema =
        """{"type":"array","minItems":1,"items":{"type":"object","properties":{"item_id":{"type":"string","description":"Id do cardápio."},"quantidade":{"type":"number","description":"Na unidade do item (kg ou un)."}},"required":["item_id","quantidade"]}}""";

    public static IReadOnlyList<FerramentaLlm> Ferramentas { get; } =
    [
        new("verificar_entrega", "Diz se o endereço está na área de entrega e quanto custa o frete (fixo dentro do raio, cotado fora).",
            """{"type":"object","properties":{"endereco":{"type":"string"}},"required":["endereco"]}"""),
        new("consultar_disponibilidade", "Diz se há estoque ou produção de um item do cardápio para a data pedida. Use antes de afirmar que tem.",
            """{"type":"object","properties":{"item_id":{"type":"string"},"quantidade":{"type":"number"},"data":{"type":"string","description":"AAAA-MM-DD ou AAAA-MM-DDTHH:MM."}},"required":["item_id"]}"""),
        new("criar_pedido", "Cria o rascunho do pedido e devolve itens, frete e total. O total dito ao cliente vem sempre daqui.",
            """{"type":"object","properties":{"itens":""" + ItensSchema + ""","tipo_entrega":{"type":"string","enum":["entrega","retirada"]},"data":{"type":"string","description":"Data da entrega ou da retirada: AAAA-MM-DD ou AAAA-MM-DDTHH:MM."},"endereco":{"type":"string","description":"Obrigatório na entrega."}},"required":["itens","tipo_entrega","data"]}"""),
        new("alterar_pedido", "Altera um pedido ainda não pago e devolve o total recalculado. Mande só o que muda.",
            """{"type":"object","properties":{"pedido_id":{"type":"string"},"itens":""" + ItensSchema + ""","tipo_entrega":{"type":"string","enum":["entrega","retirada"]},"data":{"type":"string"},"endereco":{"type":"string"}},"required":["pedido_id"]}"""),
        new("enviar_cobranca", "Envia a cobrança do pedido depois que o cliente confirmou itens e total. Só Pix ou link de cartão.",
            """{"type":"object","properties":{"pedido_id":{"type":"string"},"forma":{"type":"string","enum":["pix","link_cartao"]}},"required":["pedido_id","forma"]}"""),
        new("consultar_pedido", "Consulta os pedidos deste cliente: itens, total, data e situação.",
            """{"type":"object","properties":{"pedido_id":{"type":"string","description":"Vazio lista todos."}}}"""),
        new("cancelar_pedido", "Cancela um pedido deste cliente que ainda não foi pago. Pedido pago só a dona cancela.",
            """{"type":"object","properties":{"pedido_id":{"type":"string"},"motivo":{"type":"string"}},"required":["pedido_id","motivo"]}"""),
        new("chamar_humano", "Passa a conversa para a dona e devolve o prazo real de retorno, que deve ser dito ao cliente.",
            """{"type":"object","properties":{"motivo":{"type":"string"},"resumo":{"type":"string"}},"required":["motivo","resumo"]}"""),
        new(FicarEmSilencio, "Encerra o turno sem responder nada. Use quando o contato não é sobre produto ou pedido da loja, ou é outro robô.",
            """{"type":"object","properties":{"motivo":{"type":"string"}},"required":["motivo"]}""")
    ];
}
