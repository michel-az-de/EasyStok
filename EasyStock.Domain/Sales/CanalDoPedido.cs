namespace EasyStock.Domain.Sales;

/// <summary>
/// Canal do pedido (por onde a cliente pediu): código curto em minúsculas, gravado em <c>Pedido.Canal</c> (#409). A lista
/// de opções mora na tela; o servidor só aceita o formato, para ela poder crescer sem nova versão da API.
/// <para>
/// <see cref="Ifood"/> é reservado à integração (#3970, C1-4 e D-1): quem lança pedido à mão e escolhe iFood grava
/// <see cref="IfoodManual"/>, para não se confundir com o pedido que veio do iFood nem aparecer junto dele nas vendas por canal.
/// </para>
/// </summary>
public static class CanalDoPedido
{
    public const int TamanhoMaximo = 20;

    /// <summary>Só a integração do iFood grava este valor.</summary>
    public const string Ifood = EasyStock.Domain.Integration.ProvedoresIntegracao.Ifood;

    /// <summary>Pedido lançado à mão que a operadora marcou como do iFood.</summary>
    public const string IfoodManual = "ifood-manual";

    /// <summary>Vazio ou fora do formato vira null (não informado). Caixa e espaços são normalizados.</summary>
    public static string? Normalizar(string? canal)
    {
        if (string.IsNullOrWhiteSpace(canal)) return null;
        var c = canal.Trim().ToLowerInvariant();
        if (c.Length > TamanhoMaximo || !c.All(ch => ch is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-' or '_'))
            return null;
        return c == Ifood ? IfoodManual : c;
    }
}
