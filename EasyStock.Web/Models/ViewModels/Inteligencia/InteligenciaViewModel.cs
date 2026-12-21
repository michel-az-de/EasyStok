using EasyStock.Web.Models.Api;

namespace EasyStock.Web.Models.ViewModels.Inteligencia;

public class InteligenciaViewModel
{
    // Board KPIs
    public decimal QuantidadeEmEstoque { get; set; }
    public decimal ValorTotalEstoque { get; set; }
    public decimal MediaVendasDiaria { get; set; }
    public decimal ProjecaoReceitaPeriodo { get; set; }

    // Lista nula = a chamada falhou: o painel mostra o erro em vez de "nenhum item" (#3916).
    // Critical alert lists (top 10 each)
    public List<EstoqueBaixoApi>? EstoqueBaixo { get; set; }
    public List<ProximoVencimentoApi>? ProximoVencimento { get; set; }
    public List<ItemParadoApi>? ItensParados { get; set; }
    public List<SugestaoReposicaoApi>? SugestoesReposicao { get; set; }

    // Stockout projections (top 5)
    public List<ProjecaoRupturaInteligenciaApi>? ProjecaoRuptura { get; set; }

    public bool BoardLoadFailed { get; set; }

    /// <summary>Motivo do 403: a permissão vale para a tela inteira, então sai um aviso só.</summary>
    public string? SemPermissao { get; set; }
}
