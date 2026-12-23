namespace EasyStock.Domain.Financeiro;

/// <summary>
/// Formas de pagamento que o Caixa conhece (#2095, F8): a mesma lista do console (<c>METODOS_CAIXA</c> em
/// <c>EasyStock.Console/src/dominio/caixa.js</c>), do pagamento de pedido e da venda. Pagamento de parcela gera
/// movimento no caixa; método fora desta lista ("bitcoin") some da gaveta e dos totais por forma.
/// </summary>
public static class MetodosPagamentoCaixa
{
    public static readonly IReadOnlyList<string> Todos = ["pix", "dinheiro", "credito", "debito", "transferencia", "outro"];

    /// <summary>
    /// F1.6 (#3862): método do pedido pago online dentro do iFood. O dinheiro vai do iFood para a loja no repasse, nunca
    /// passa pela gaveta. Fica FORA de <see cref="Todos"/> de propósito: não é forma de caixa manual, não tem toggle em
    /// Cadastros e <see cref="Normalizar"/> o devolve null. Só o pagamento confirmado pelo provedor (com Referencia) o usa.
    /// </summary>
    public const string Ifood = "ifood";

    /// <summary>
    /// Regra "é iFood" para valor digitado ou vindo de fora. A coluna é comparada por igualdade simples
    /// (<c>Metodo == Ifood</c>, usa índice), porque toda gravação normaliza antes (RegistrarPagamentoPedidoUseCase);
    /// o SQL do caixa usa <see cref="Ifood"/> sem função sobre a coluna e dá o mesmo resultado que este método
    /// sobre o valor gravado (C2-4).
    /// </summary>
    public static bool EhIfood(string? metodo) =>
        string.Equals(metodo?.Trim(), Ifood, StringComparison.OrdinalIgnoreCase);

    /// <summary>Forma normalizada (minúscula, sem espaço nas pontas) ou null quando não é do caixa.</summary>
    public static string? Normalizar(string? metodo)
    {
        if (string.IsNullOrWhiteSpace(metodo)) return null;
        var m = metodo.Trim().ToLowerInvariant();
        return Todos.Contains(m) ? m : null;
    }
}
