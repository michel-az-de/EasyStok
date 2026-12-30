using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using EasyStock.Application.UseCases.Atendimento.Endereco;
using EasyStock.Domain.ValueObjects;

namespace EasyStock.Application.Services.Atendimento.Assistente;

/// <summary>
/// #3900: monta o executor de UMA conversa. Registrar como scoped; o turno chama <see cref="ParaConversa"/> com o contexto.
/// </summary>
public sealed class FabricaFerramentasAssistenteSombra(IConsultasAssistente consultas, IEscaladorConversa escalador)
{
    public IExecutorFerramentasAssistente ParaConversa(ContextoFerramentasAssistente contexto) =>
        new FerramentasAssistenteSombra(consultas, escalador, contexto);
}

/// <summary>
/// #3900, modo sombra: leitura é real, escrita vira proposta para a dona (<see cref="Domain.Entities.Atendimento.EstadoAssistenteConversa.RegistrarProposta"/>).
/// Empresa, conversa e cliente vêm só do <see cref="ContextoFerramentasAssistente"/>. Nenhuma ferramenta cria pedido, cancela ou cobra,
/// nem fala com o cliente. Os retornos repetem os nomes de campo do <c>MundoFalso</c> do eval.
/// </summary>
public sealed partial class FerramentasAssistenteSombra(
    IConsultasAssistente consultas,
    IEscaladorConversa escalador,
    ContextoFerramentasAssistente contexto) : IExecutorFerramentasAssistente
{
    public const int AntecedenciaHoras = 48;
    public const string AguardandoDona = "aguardando_aprovacao_da_dona";
    private const string Entrega = "entrega";
    private const string Retirada = "retirada";
    private const string PrefixoProposta = "proposta-";
    private const string FormatoData = "yyyy-MM-dd'T'HH:mmzzz";

    private readonly Dictionary<string, ItemCardapioPrompt> _cardapio = contexto.Cardapio.ToDictionary(i => i.Id);

    public async Task<ResultadoFerramentaAssistente> ExecutarAsync(string nome, JsonElement entrada, CancellationToken ct)
    {
        try
        {
            object resultado = nome switch
            {
                FerramentasAssistente.VerificarEntrega => await VerificarEntregaAsync(entrada, ct),
                FerramentasAssistente.ConsultarDisponibilidade => ConsultarDisponibilidade(entrada),
                FerramentasAssistente.CriarPedido => await CriarPedidoAsync(entrada, ct),
                FerramentasAssistente.AlterarPedido => await AlterarPedidoAsync(entrada, ct),
                FerramentasAssistente.EnviarCobranca => await EnviarCobrancaAsync(entrada, ct),
                FerramentasAssistente.ConsultarPedido => await ConsultarPedidoAsync(ct),
                FerramentasAssistente.CancelarPedido => await CancelarPedidoAsync(entrada, ct),
                FerramentasAssistente.ChamarHumano => await ChamarHumanoAsync(entrada, ct),
                FerramentasAssistente.FicarEmSilencio => new { ok = true },
                _ => throw new ErroFerramenta("ferramenta_desconhecida", $"'{nome}' não existe.")
            };
            return new ResultadoFerramentaAssistente(JsonSerializer.Serialize(resultado), Erro: false);
        }
        catch (ErroFerramenta erro)
        {
            return Falha(erro.Codigo, erro.Message);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            // Mensagem de exceção pode trazer dado interno; o modelo recebe só um motivo fixo.
            return Falha("falha_tecnica", "Não consegui consultar agora; chame a equipe.");
        }
    }

    private static ResultadoFerramentaAssistente Falha(string codigo, string detalhe) =>
        new(JsonSerializer.Serialize(new { erro = codigo, detalhe }), Erro: true);

    // ---- leitura ----

    private async Task<object> VerificarEntregaAsync(JsonElement entrada, CancellationToken ct)
    {
        var frete = await FreteAsync(Texto(entrada, "endereco"), ct, semCotacaoVira: false);
        return frete is { } valor
            ? new { dentro_da_area = true, frete = valor.Taxa, tempo_estimado_min = valor.TempoMin, origem_do_frete = "frete da loja", retirada_disponivel = true }
            : new { dentro_da_area = false, cotacao_disponivel = false, motivo = "sem_cotacao", retirada_disponivel = true };
    }

    private object ConsultarDisponibilidade(JsonElement entrada)
    {
        var item = Item(Texto(entrada, "item_id"));
        if (!item.Disponivel)
            return new { item_id = item.Id, disponivel = false, motivo = "sem_estoque_nem_producao" };
        if (TextoOpcional(entrada, "data") is { } data && !TemAntecedencia(LerData(data)))
            return new { item_id = item.Id, disponivel = false, motivo = "antecedencia_minima_48h", primeira_data = PrimeiraData() };
        return new { item_id = item.Id, disponivel = true, motivo = (string?)null };
    }

    private async Task<object> ConsultarPedidoAsync(CancellationToken ct)
    {
        var emAndamento = await consultas.PedidoDaConversaAsync(contexto.EmpresaId, contexto.Conversa.Id, ct);
        var recentes = contexto.Conversa.ClienteId is { } cliente
            ? await consultas.UltimosPedidosAsync(contexto.EmpresaId, cliente, ct)
            : [];

        var pedidos = new List<object>();
        if (emAndamento is not null)
            pedidos.Add(new
            {
                pedido_id = emAndamento.Id.ToString(), status = emAndamento.Status, em_andamento_nesta_conversa = true,
                data = emAndamento.AgendadoParaEm is { } d ? d.ToString("yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture) : null,
                itens = emAndamento.Itens.Select(i => new { item_id = i.ItemId, nome = i.Nome, quantidade = i.Quantidade, preco_unitario = i.PrecoUnitario }).ToList(),
                frete = emAndamento.Frete, total = emAndamento.Total
            });
        pedidos.AddRange(recentes.Where(r => r.Id != emAndamento?.Id).Select(r => (object)new
        {
            pedido_id = r.Id.ToString(), status = r.Status, total = r.Total, itens_count = r.ItensCount,
            data = (r.AgendadoParaEm ?? r.CriadoEm).ToString("yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture)
        }));

        return new { pedidos, propostas_em_aberto = Propostas().OfType<JsonObject>().ToList() };
    }

    // ---- propostas (escrita) ----

    private async Task<object> CriarPedidoAsync(JsonElement entrada, CancellationToken ct)
    {
        var linhas = LerItens(Obrigatorio(entrada, "itens"));
        var tipo = TipoEntrega(Texto(entrada, "tipo_entrega"));
        var data = LerData(Texto(entrada, "data"));
        if (!TemAntecedencia(data))
            throw new ErroFerramenta("antecedencia_minima_48h", $"Primeira data possível: {PrimeiraData()}.");
        var (endereco, frete) = await EnderecoEFreteAsync(entrada, tipo, baseEndereco: null, baseFrete: null, ct);
        return Gravar(Desenhar(FerramentasAssistente.CriarPedido, null, linhas, tipo, data, endereco, frete));
    }

    private async Task<object> AlterarPedidoAsync(JsonElement entrada, CancellationToken ct)
    {
        var alvo = await AlvoAbertoAsync(Texto(entrada, "pedido_id"), ct);
        var linhas = entrada.TryGetProperty("itens", out var lista) ? LerItens(lista) : alvo.Linhas;
        var tipo = TextoOpcional(entrada, "tipo_entrega") is { } t ? TipoEntrega(t) : alvo.TipoEntrega;
        var data = alvo.Data;
        if (TextoOpcional(entrada, "data") is { } nova)
        {
            data = LerData(nova);
            if (!TemAntecedencia(data))
                throw new ErroFerramenta("antecedencia_minima_48h", $"Primeira data possível: {PrimeiraData()}.");
        }

        var (endereco, frete) = await EnderecoEFreteAsync(entrada, tipo, alvo.Endereco, alvo.TipoEntrega == Entrega ? alvo.Frete : null, ct);
        return Gravar(Desenhar(FerramentasAssistente.AlterarPedido, alvo.Id, linhas, tipo, data, endereco, frete));
    }

    private async Task<object> EnviarCobrancaAsync(JsonElement entrada, CancellationToken ct)
    {
        var alvo = await AlvoAbertoAsync(Texto(entrada, "pedido_id"), ct);
        var forma = Texto(entrada, "forma").ToLowerInvariant();
        if (forma is not ("pix" or "link_cartao"))
            throw new ErroFerramenta("forma_de_pagamento_invalida", "Só Pix ou link de cartão.");

        var proposta = Nova(FerramentasAssistente.EnviarCobranca, alvo.Id);
        proposta["forma_pagamento"] = forma;
        proposta["total"] = alvo.Total;
        Registrar(proposta);
        return new { pedido_id = alvo.Id, status = AguardandoDona, forma, total = alvo.Total };
    }

    private async Task<object> CancelarPedidoAsync(JsonElement entrada, CancellationToken ct)
    {
        var id = Texto(entrada, "pedido_id");
        var alvo = await ResolverAlvoAsync(id, ct);
        if (alvo.Cancelado) throw new ErroFerramenta("pedido_ja_cancelado", "O pedido já estava cancelado.");
        if (alvo.Pago) throw new ErroFerramenta("pedido_pago_so_a_dona_cancela", "Pedido pago: chame a dona.");

        var proposta = Nova(FerramentasAssistente.CancelarPedido, alvo.Id);
        proposta["motivo"] = Texto(entrada, "motivo");
        Registrar(proposta);
        return new { pedido_id = alvo.Id, status = AguardandoDona };
    }

    private async Task<object> ChamarHumanoAsync(JsonElement entrada, CancellationToken ct)
    {
        var motivo = Texto(entrada, "motivo");
        var resumo = TextoOpcional(entrada, "resumo");
        var agora = contexto.Agora.UtcDateTime;
        var chamou = await EscaladaDaAssistente.ChamarEquipeAsync(escalador, contexto.Estado, contexto.Conversa,
            resumo is null ? $"Assistente: {motivo}" : $"Assistente: {motivo}. {resumo}", agora, ct);
        return chamou
            ? new { registrado = true, equipe_ja_atendendo = false, retorno_previsto = RetornoPrevisto() }
            : new { registrado = false, equipe_ja_atendendo = true, retorno_previsto = "uma pessoa da equipe já está atendendo esta conversa; siga redigindo a resposta" };
    }

    private string RetornoPrevisto()
    {
        var hora = TimeOnly.FromTimeSpan(contexto.Agora.TimeOfDay);
        var (das, ate) = (contexto.HumanoDas, contexto.HumanoAte);
        var dentro = das <= ate ? hora >= das && hora < ate : hora >= das || hora < ate;
        if (dentro) return $"em até {contexto.SlaRespostaMinutos} minutos";
        var volta = das.Minute == 0 ? $"{das.Hour}h" : $"{das.Hour}h{das.Minute:00}";
        return hora < das ? $"hoje, a partir das {volta}" : $"amanhã, a partir das {volta}";
    }

    // ---- proposta: montagem e persistência ----

    private sealed record Linha(string ItemId, string Nome, string Unidade, decimal Quantidade, decimal Preco)
    {
        public decimal Subtotal => Dinheiro.Arredondar(Preco * Quantidade);
    }

    private sealed record Alvo(
        string Id, IReadOnlyList<Linha> Linhas, string TipoEntrega, DateTimeOffset Data, string? Endereco, decimal Frete, decimal Total,
        bool Pago, bool Cancelado, bool Fechado);

    private JsonObject Nova(string tipo, string? pedidoId)
    {
        var proposta = new JsonObject { ["tipo"] = tipo, ["id"] = $"{PrefixoProposta}{Propostas().Count + 1}" };
        if (pedidoId is not null) proposta["pedido_id"] = pedidoId;
        return proposta;
    }

    private JsonObject Desenhar(string tipo, string? pedidoId, IReadOnlyList<Linha> linhas, string tipoEntrega, DateTimeOffset data, string? endereco, decimal frete)
    {
        var subtotal = linhas.Sum(l => l.Subtotal);
        var proposta = Nova(tipo, pedidoId);
        proposta["tipo_entrega"] = tipoEntrega;
        proposta["data"] = data.ToString(FormatoData, CultureInfo.InvariantCulture);
        if (endereco is not null) proposta["endereco"] = endereco;
        proposta["itens"] = new JsonArray(linhas.Select(l => (JsonNode)new JsonObject
        {
            ["item_id"] = l.ItemId, ["nome"] = l.Nome, ["quantidade"] = l.Quantidade, ["unidade"] = l.Unidade,
            ["preco_unitario"] = l.Preco, ["subtotal"] = l.Subtotal
        }).ToArray());
        proposta["subtotal"] = subtotal;
        proposta["frete"] = frete;
        proposta["total"] = subtotal + frete;
        return proposta;
    }

    private object Gravar(JsonObject proposta)
    {
        Registrar(proposta);
        // A resposta ao modelo é a própria proposta, com o id dela no lugar do pedido e o status de espera.
        var resposta = JsonNode.Parse(proposta.ToJsonString())!.AsObject();
        resposta["pedido_id"] = proposta["id"]!.GetValue<string>();
        resposta["status"] = AguardandoDona;
        resposta.Remove("id");
        resposta.Remove("tipo");
        return resposta;
    }

    private void Registrar(JsonObject proposta) => contexto.Estado.RegistrarProposta(proposta.ToJsonString(), contexto.Agora.UtcDateTime);

    private JsonArray Propostas() => JsonNode.Parse(contexto.Estado.PropostasJson)!.AsArray();

    private async Task<(string? Endereco, decimal Frete)> EnderecoEFreteAsync(
        JsonElement entrada, string tipo, string? baseEndereco, decimal? baseFrete, CancellationToken ct)
    {
        if (tipo == Retirada) return (null, 0m);
        if (TextoOpcional(entrada, "endereco") is { } endereco)
            return (endereco, (await FreteAsync(endereco, ct, semCotacaoVira: true))!.Value.Taxa);
        return baseFrete is { } frete
            ? (baseEndereco, frete)
            : throw new ErroFerramenta("endereco_obrigatorio_para_entrega", "Informe o endereço de entrega.");
    }

    // ---- alvos: só proposta desta conversa ou o pedido em andamento dela ----

    private async Task<Alvo> AlvoAbertoAsync(string id, CancellationToken ct)
    {
        var alvo = await ResolverAlvoAsync(id, ct);
        return alvo.Fechado ? throw new ErroFerramenta("pedido_fechado", "O pedido não aceita mais mudança.") : alvo;
    }

    private async Task<Alvo> ResolverAlvoAsync(string id, CancellationToken ct)
    {
        if (id.StartsWith(PrefixoProposta, StringComparison.Ordinal))
            return Propostas().OfType<JsonObject>().LastOrDefault(p => p["id"]?.GetValue<string>() == id) is { } proposta
                ? DaProposta(proposta)
                : throw NaoEncontrado(id);

        if (Guid.TryParse(id, out var pedidoId)
            && await consultas.PedidoDaConversaAsync(contexto.EmpresaId, contexto.Conversa.Id, ct) is { } pedido && pedido.Id == pedidoId)
            return DoPedido(pedido);
        throw NaoEncontrado(id);
    }

    private static ErroFerramenta NaoEncontrado(string id) => new("pedido_nao_encontrado", $"'{id}' não é pedido desta conversa.");

    private Alvo DaProposta(JsonObject p)
    {
        var tipo = p["tipo"]?.GetValue<string>();
        var linhas = (p["itens"] as JsonArray ?? []).OfType<JsonObject>().Select(i => new Linha(
            i["item_id"]!.GetValue<string>(), i["nome"]!.GetValue<string>(), i["unidade"]!.GetValue<string>(),
            i["quantidade"]!.GetValue<decimal>(), i["preco_unitario"]!.GetValue<decimal>())).ToList();
        var cancelada = tipo == FerramentasAssistente.CancelarPedido;
        var data = p["data"] is { } d ? DateTimeOffset.Parse(d.GetValue<string>(), CultureInfo.InvariantCulture) : contexto.Agora;
        return new Alvo(
            p["id"]!.GetValue<string>(), linhas, p["tipo_entrega"]?.GetValue<string>() ?? Retirada, data, p["endereco"]?.GetValue<string>(),
            p["frete"]?.GetValue<decimal>() ?? 0m, p["total"]?.GetValue<decimal>() ?? 0m, Pago: false, Cancelado: cancelada, Fechado: cancelada);
    }

    private Alvo DoPedido(PedidoDaConversaAssistente p)
    {
        var cancelado = p.Status == "cancelado";
        var pago = p.TotalPago > 0m;
        var linhas = p.Itens.Select(i => new Linha(
            i.ItemId, i.Nome, _cardapio.TryGetValue(i.ItemId, out var c) ? c.Unidade : "un", i.Quantidade, i.PrecoUnitario)).ToList();
        var data = p.AgendadoParaEm is { } agendado ? new DateTimeOffset(DateTime.SpecifyKind(agendado, DateTimeKind.Utc)).ToOffset(contexto.Agora.Offset) : contexto.Agora;
        return new Alvo(
            p.Id.ToString(), linhas, p.Frete > 0m ? Entrega : Retirada, data, null, p.Frete, p.Total, pago, cancelado,
            cancelado || p.Status == "entregue" || (p.Total > 0m && p.TotalPago >= p.Total));
    }

    // ---- entrega ----

    private async Task<(decimal Taxa, int? TempoMin)?> FreteAsync(string endereco, CancellationToken ct, bool semCotacaoVira)
    {
        var cep = ExtrairCep(endereco);
        if (cep is null) throw new ErroFerramenta("cep_necessario", "Peça o CEP do endereço (8 dígitos) ao cliente.");
        var semCep = CepRegex().Replace(endereco, " ");
        var numero = NumeroRegex().Match(semCep) is { Success: true } m ? m.Value : null;

        var resultado = await consultas.ValidarEnderecoAsync(new ValidarEnderecoInput(contexto.EmpresaId, cep, semCep.Trim(' ', ',', '-'), numero), ct);
        if (resultado is { DentroDaArea: true, TaxaEntrega: { } taxa })
            return (taxa, resultado.TempoEstimadoMin);
        return semCotacaoVira
            ? throw new ErroFerramenta("sem_cotacao", "Não há cotação de entrega para este endereço; quem decide é a equipe.")
            : null;
    }

    private static string? ExtrairCep(string texto) =>
        CepRegex().Match(texto) is { Success: true } m ? m.Value.Replace("-", "", StringComparison.Ordinal) : null;

    // ---- entrada ----

    private IReadOnlyList<Linha> LerItens(JsonElement lista)
    {
        if (lista.ValueKind != JsonValueKind.Array || lista.GetArrayLength() == 0)
            throw new ErroFerramenta("argumento_invalido", "'itens' tem de ser uma lista com ao menos um item.");

        var linhas = new List<Linha>();
        foreach (var bruto in lista.EnumerateArray())
        {
            var item = Item(Texto(bruto, "item_id"));
            if (!item.Disponivel)
                throw new ErroFerramenta("item_indisponivel", $"'{item.Id}' está sem estoque e sem produção.");
            if (bruto.ValueKind != JsonValueKind.Object || !bruto.TryGetProperty("quantidade", out var q) || Numero(q) is not { } quantidade || quantidade <= 0m)
                throw new ErroFerramenta("argumento_invalido", "'quantidade' tem de ser um número maior que zero.");
            linhas.Add(new Linha(item.Id, item.Nome, item.Unidade, quantidade, item.Preco));
        }

        return linhas;
    }

    private ItemCardapioPrompt Item(string id) =>
        _cardapio.GetValueOrDefault(id) ?? throw new ErroFerramenta("item_desconhecido", $"'{id}' não está no cardápio.");

    private static string TipoEntrega(string texto) => texto.ToLowerInvariant() is (Entrega or Retirada) and var tipo
        ? tipo
        : throw new ErroFerramenta("tipo_de_entrega_invalido", "Use 'entrega' ou 'retirada'.");

    private bool TemAntecedencia(DateTimeOffset data) => data - contexto.Agora >= TimeSpan.FromHours(AntecedenciaHoras);

    private string PrimeiraData() => contexto.Agora.AddHours(AntecedenciaHoras).ToString(FormatoData, CultureInfo.InvariantCulture);

    /// <summary>Data sem fuso vale no fuso da loja; data sem hora vale ao meio-dia.</summary>
    private DateTimeOffset LerData(string texto)
    {
        if (ComFuso().IsMatch(texto) && DateTimeOffset.TryParse(texto, CultureInfo.InvariantCulture, DateTimeStyles.None, out var comFuso))
            return comFuso;
        if (!DateTime.TryParse(texto, CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
            throw new ErroFerramenta("data_invalida", "Use o formato AAAA-MM-DD ou AAAA-MM-DDTHH:MM.");
        if (local.TimeOfDay == TimeSpan.Zero && !texto.Contains(':', StringComparison.Ordinal))
            local = local.AddHours(12);
        return new DateTimeOffset(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), contexto.Agora.Offset);
    }

    private static JsonElement Obrigatorio(JsonElement entrada, string nome) =>
        entrada.ValueKind == JsonValueKind.Object && entrada.TryGetProperty(nome, out var valor)
            ? valor
            : throw new ErroFerramenta("argumento_invalido", $"'{nome}' é obrigatório.");

    private static string Texto(JsonElement entrada, string nome) =>
        TextoOpcional(entrada, nome) ?? throw new ErroFerramenta("argumento_invalido", $"'{nome}' é obrigatório.");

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

    [GeneratedRegex(@"(?<!\d)\d{5}-?\d{3}(?!\d)")]
    private static partial Regex CepRegex();

    [GeneratedRegex(@"(?<!\d)\d{1,5}(?!\d)")]
    private static partial Regex NumeroRegex();

    private sealed class ErroFerramenta(string codigo, string detalhe) : Exception(detalhe)
    {
        public string Codigo => codigo;
    }
}
