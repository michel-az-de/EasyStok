namespace EasyStock.Domain.Integration;

/// <summary>
/// Complemento (opção) de um item de pedido de canal: nome, grupo, quantidade, preço e código externo (D07, F1.4).
/// Tem <c>EmpresaId</c> próprio: sem a coluna o RLS (<c>CoberturaRlsTests</c>) não enxerga a tabela.
/// </summary>
public sealed class PedidoItemComplemento
{
    public const int NomeMaximo = 150;
    public const int CodigoExternoMaximo = 150;

    public Guid Id { get; private set; }
    public Guid EmpresaId { get; private set; }
    public Guid PedidoItemId { get; private set; }
    public string Nome { get; private set; } = "";
    public string? Grupo { get; private set; }
    public decimal Quantidade { get; private set; }
    public decimal PrecoUnitario { get; private set; }
    public string? CodigoExterno { get; private set; }

    private PedidoItemComplemento() { }

    public static PedidoItemComplemento Criar(
        Guid empresaId, Guid pedidoItemId, string nome, string? grupo, decimal quantidade, decimal precoUnitario, string? codigoExterno)
    {
        if (string.IsNullOrWhiteSpace(nome)) throw new RegraDeDominioVioladaException("O nome do complemento é obrigatório.");
        if (quantidade <= 0m) throw new RegraDeDominioVioladaException("A quantidade do complemento deve ser maior que zero.");
        if (precoUnitario < 0m) throw new RegraDeDominioVioladaException("O preço do complemento não pode ser negativo.");

        return new PedidoItemComplemento
        {
            Id = Guid.NewGuid(),
            EmpresaId = empresaId,
            PedidoItemId = pedidoItemId,
            Nome = nome.Trim(),
            Grupo = grupo,
            Quantidade = quantidade,
            PrecoUnitario = precoUnitario,
            CodigoExterno = codigoExterno,
        };
    }
}
