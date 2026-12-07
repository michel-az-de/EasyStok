using System.Text.Json;
using System.Text.Json.Nodes;
using EasyStock.Domain.Entities.Atendimento;

namespace EasyStock.Application.Services.Atendimento;

/// <summary>
/// Lê e grava chaves do <see cref="Conversa.ContextoJson"/> sem perder as outras (carrinho, etc.).
/// Chaves da S14: <see cref="EnderecoPendente"/>, <see cref="ForaDeAreaLiberado"/>, <see cref="ForaDeAreaMotivo"/>.
/// </summary>
public static class ContextoConversaJson
{
    public const string EnderecoPendente = "enderecoPendente";
    public const string ForaDeAreaLiberado = "foraDeAreaLiberado";
    public const string ForaDeAreaMotivo = "foraDeAreaMotivo";

    /// <summary>#3651: endereço que o visitante do site em conferência confirmou na conversa; vale só para o pedido dele, nunca vira cadastro.</summary>
    public const string EnderecoConfirmadoSite = "enderecoConfirmadoSite";

    private static readonly JsonSerializerOptions Opcoes = new(JsonSerializerDefaults.Web);

    public static T? Ler<T>(Conversa conversa, string chave)
    {
        var raiz = JsonNode.Parse(conversa.ContextoJson) as JsonObject;
        var no = raiz?[chave];
        return no is null ? default : no.Deserialize<T>(Opcoes);
    }

    /// <summary>
    /// Contexto que o agente vê no dossiê (#2516): sem as chaves <c>comanda*</c>, que valem para um link e uma revisão
    /// que só a comanda sabe julgar. Vazio quando não sobra nada.
    /// </summary>
    public static string ParaDossie(Conversa conversa)
    {
        if (JsonNode.Parse(conversa.ContextoJson) is not JsonObject raiz) return string.Empty;
        foreach (var chave in raiz.Select(p => p.Key).Where(k => k.StartsWith("comanda", StringComparison.Ordinal)).ToList())
            raiz.Remove(chave);
        return raiz.Count == 0 ? string.Empty : raiz.ToJsonString();
    }

    /// <summary>Grava a chave; valor nulo remove.</summary>
    public static void Gravar<T>(Conversa conversa, string chave, T? valor)
    {
        var raiz = JsonNode.Parse(conversa.ContextoJson) as JsonObject ?? new JsonObject();
        if (valor is null)
            raiz.Remove(chave);
        else
            raiz[chave] = JsonSerializer.SerializeToNode(valor, Opcoes);
        conversa.DefinirContexto(raiz.ToJsonString());
    }
}
