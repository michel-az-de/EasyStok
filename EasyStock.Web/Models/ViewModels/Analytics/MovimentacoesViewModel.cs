using EasyStock.Web.Models.ViewModels.Shared;

namespace EasyStock.Web.Models.ViewModels.Analytics;

public class MovimentacoesViewModel
{
    public List<MovimentacaoItem> Itens { get; set; } = [];
    public PaginationViewModel Paginacao { get; set; } = new();
    public string? FiltroTipo { get; set; }
    public string? PeriodoInicio { get; set; }
    public string? PeriodoFim { get; set; }

    /// <summary>Motivo de a lista não ter vindo (ex.: sem permissão de relatórios, #2744). Nulo quando carregou.</summary>
    public string? ErroCarga { get; set; }
}

public class MovimentacaoItem
{
    public string Tipo { get; set; } = string.Empty;
    public string Resumo { get; set; } = string.Empty;
    public decimal Qty { get; set; }
    public decimal? Valor { get; set; }
    public DateOnly Data { get; set; }
}
