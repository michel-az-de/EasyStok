namespace EasyStock.Application.UseCases.Inteligencia.Board;

public sealed record GetBoardResult(
    Guid EmpresaId,
    int Periodo,
    decimal QuantidadeEmEstoque,
    decimal ValorTotalEstoque,
    decimal MediaVendasDiaria,
    decimal ProjecaoVendasPeriodo,
    decimal ProjecaoReceitaPeriodo);
