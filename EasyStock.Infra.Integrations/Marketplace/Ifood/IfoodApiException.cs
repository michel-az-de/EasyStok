using System.Net;

namespace EasyStock.Infra.Integrations.Marketplace.Ifood;

/// <summary>
/// Resposta de erro do iFood. Leva só o status e o <c>code</c> do corpo: a mensagem do corpo pode ecoar o que foi
/// enviado (credencial), e exceção vai para log e telemetria.
/// </summary>
public sealed class IfoodApiException(
    HttpStatusCode status, string operacao, string? codigo, IReadOnlyList<string>? lojasRecusadas = null)
    : Exception($"iFood respondeu {(int)status} em {operacao}" + (codigo is null ? "." : $" ({codigo})."))
{
    public HttpStatusCode Status { get; } = status;
    public string? Codigo { get; } = codigo;

    /// <summary>Lojas que o iFood recusou num 403 do polling (<c>unauthorizedMerchants</c>); vazia quando o corpo não traz.</summary>
    public IReadOnlyList<string> LojasRecusadas { get; } = lojasRecusadas ?? [];
}
