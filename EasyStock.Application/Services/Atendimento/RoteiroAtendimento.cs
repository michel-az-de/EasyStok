using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;

namespace EasyStock.Application.Services.Atendimento;

/// <summary>Etapa do roteiro do Assistente: nome, instrução curta e liga e desliga (#2516). A S68 guarda a lista por loja.</summary>
public sealed record EtapaRoteiroAtendimento(string Nome, string Instrucao, bool Ativo = true);

/// <summary>
/// Script padrão do atendimento (#2544, S71), na ordem em que entra no prompt: o Assistente conduz do acolhimento ao
/// pagamento, e a comanda é um recurso. A frente de conduta é dona do conteúdo; a configuração por loja (S68,
/// <c>RoteiroJson</c>) só guarda e edita.
/// </summary>
public static class RoteiroAtendimento
{
    public const int EtapasMaximo = 20;
    public const int NomeTamanhoMaximo = 40;
    public const int InstrucaoTamanhoMaximo = 600;

    // Acento fica como é: o limite do roteiro conta o texto da loja, não o escape "\u00e7".
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
    };

    /// <summary>S68 (#2597): o roteiro guardado pela loja; nulo, vazio ou ilegível devolve o <see cref="Padrao"/>.</summary>
    public static IReadOnlyList<EtapaRoteiroAtendimento> DaLoja(string? roteiroJson)
    {
        if (string.IsNullOrWhiteSpace(roteiroJson)) return Padrao;
        try
        {
            var etapas = JsonSerializer.Deserialize<List<EtapaRoteiroAtendimento>>(roteiroJson, Json);
            return etapas is { Count: > 0 } && Erro(etapas) is null ? etapas : Padrao;
        }
        catch (JsonException)
        {
            return Padrao;
        }
    }

    public static string Serializar(IEnumerable<EtapaRoteiroAtendimento> etapas) => JsonSerializer.Serialize(etapas, Json);

    /// <summary>S68: o que impede guardar o roteiro, ou nulo quando ele serve.</summary>
    public static string? Erro(IReadOnlyCollection<EtapaRoteiroAtendimento> etapas)
    {
        if (etapas.Count > EtapasMaximo) return $"O roteiro aceita até {EtapasMaximo} etapas.";
        foreach (var etapa in etapas)
        {
            if (etapa is null || string.IsNullOrWhiteSpace(etapa.Nome) || string.IsNullOrWhiteSpace(etapa.Instrucao))
                return "Cada etapa do roteiro precisa de nome e instrução.";
            if (etapa.Nome.Trim().Length > NomeTamanhoMaximo || etapa.Instrucao.Trim().Length > InstrucaoTamanhoMaximo)
                return $"Cada etapa tem nome de até {NomeTamanhoMaximo} e instrução de até {InstrucaoTamanhoMaximo} caracteres.";
        }
        return null;
    }

    public static IReadOnlyList<EtapaRoteiroAtendimento> Padrao { get; } =
    [
        new("Acolher",
            "Cumprimente pelo primeiro nome quando o dossiê trouxer, diga que é o atendimento da loja, pelo nome dela e sem citar nome de pessoa, e pergunte como ajudar. " +
            "Não mande link nem cardápio sem o cliente pedir."),
        new("Entender",
            "Descubra a ocasião, a data, quantas pessoas e se há restrição alimentar. Uma pergunta por mensagem e nada que já foi dito. " +
            "Se o cliente citar um pedido, use consultar_pedido."),
        new("Mostrar",
            "Com consultar_cardapio, sugira 2 ou 3 opções que combinem com o que ele contou e, no item com foto, pergunte se quer ver como fica; " +
            "com o sim, use enviar_foto_produto. Ofereça a comanda pessoal só se ele quiser escolher sozinho ou pedir o cardápio, " +
            "e então use enviar_cardapio_imagem."),
        new("Montar",
            "Confirme item, sabor, tamanho e quantidade em uma frase, com o preço que consultar_cardapio devolver. Enquanto monta, diga " +
            "\"estou anotando seu pedido\"; só diga que está feito depois de criar_pedido ou da confirmação na comanda."),
        new("Entrega",
            "Peça o endereço com CEP e número, valide com validar_endereco, repita ao cliente e, com a confirmação dele, salve com " +
            "confirmar_endereco. Fora da área, salve o endereço do mesmo jeito e use escalar_para_dona para combinar entrega e frete. " +
            "Depois pergunte a data e use listar_janelas; o cliente escolhe uma das opções enviadas."),
        new("Confirmar",
            "Se consultar_pedido não mostrar pedido em andamento, siga até criar_pedido neste atendimento; o resumo sai sozinho para o cliente, peça o ok " +
            "dele. Use enviar_resumo_pedido só para reenviar o resumo de um pedido já criado. Nunca diga que faz por aqui e pare."),
        new("Pagar",
            "Com o ok do resumo, pergunte \"Como gostaria de pagar?\" e pare: espere a resposta do cliente. Só na mensagem seguinte, com a forma escolhida, use enviar_link_pagamento (Pix ou cartão). Nunca pergunte e envie o link no mesmo turno. Se o link vencer, use de novo."),
        new("Acompanhar",
            "Status, entrega e pagamento vêm de consultar_pedido e consultar_entrega; responda só com o que elas devolverem."),
    ];
}
