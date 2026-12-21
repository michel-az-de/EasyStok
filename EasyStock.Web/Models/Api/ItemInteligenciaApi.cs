namespace EasyStock.Web.Models.Api;

/// <summary>Parte comum dos itens dos painéis da Inteligência. Os nomes são os do JSON da API.</summary>
public abstract record ItemInteligenciaApi
{
    public string? NomeProduto { get; init; }
    public string? CodigoInterno { get; init; }
    public decimal QuantidadeAtual { get; init; }

    public string Nome =>
        !string.IsNullOrWhiteSpace(NomeProduto) ? NomeProduto
        : !string.IsNullOrWhiteSpace(CodigoInterno) ? CodigoInterno
        : "Produto sem nome";
}

public record EstoqueBaixoApi : ItemInteligenciaApi
{
    public int LimiteMinimo { get; init; }
}

public record ProximoVencimentoApi : ItemInteligenciaApi
{
    public int DiasAteVencimento { get; init; }
    public decimal CustoUnitario { get; init; }
}

public record ItemParadoApi : ItemInteligenciaApi
{
    public int DiasSemMovimento { get; init; }
    public decimal CustoUnitario { get; init; }
}
