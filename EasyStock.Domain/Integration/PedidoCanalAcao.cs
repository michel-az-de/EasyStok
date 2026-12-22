namespace EasyStock.Domain.Integration;

/// <summary>
/// Cada tentativa de ação do EasyStok no pedido do canal (aceitar, recusar, preparar...), gravada antes da chamada
/// (F1.4; o uso é da F1.7). Timeout fica "indeterminado" e se resolve depois.
/// </summary>
public sealed class PedidoCanalAcao
{
    public const int AcaoMaxima = 30;
    public const int ResultadoMaximo = 20;
    public const string Pendente = "pendente";

    public Guid Id { get; private set; }
    public Guid EmpresaId { get; private set; }
    public Guid PedidoCanalId { get; private set; }
    public string Acao { get; private set; } = "";

    /// <summary>pendente | sucesso | falha | indeterminado.</summary>
    public string Resultado { get; private set; } = Pendente;
    public DateTime CriadaEm { get; private set; }

    private PedidoCanalAcao() { }

    public static PedidoCanalAcao Registrar(Guid empresaId, Guid pedidoCanalId, string acao, DateTime agora)
    {
        if (string.IsNullOrWhiteSpace(acao)) throw new RegraDeDominioVioladaException("A ação do pedido de canal é obrigatória.");

        return new PedidoCanalAcao
        {
            Id = Guid.NewGuid(),
            EmpresaId = empresaId,
            PedidoCanalId = pedidoCanalId,
            Acao = acao.Trim(),
            CriadaEm = agora,
        };
    }
}
