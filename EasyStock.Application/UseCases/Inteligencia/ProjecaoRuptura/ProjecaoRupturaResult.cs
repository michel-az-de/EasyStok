namespace EasyStock.Application.UseCases.Inteligencia.ProjecaoRuptura;

/// <summary>Projeção por produto (#3931). <c>ItemEstoqueId</c> fica no contrato por compatibilidade e vai vazio: o produto soma vários lotes.</summary>
public sealed record ProjecaoRupturaResult(
    Guid ItemEstoqueId,
    Guid ProdutoId,
    string? NomeProduto,
    string? CodigoInterno,
    decimal QuantidadeAtual,
    decimal TaxaSaidaDiaria,
    int? DiasAteRuptura,
    DateTime? DataEstimadaRuptura);
