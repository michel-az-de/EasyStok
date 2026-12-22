namespace EasyStock.Web.Models.ViewModels.Dashboard;

public class DashboardViewModel
{
    public int TotalProdutos { get; set; }
    public decimal QuantidadeTotalEmEstoque { get; set; }
    public decimal ValorEstoque { get; set; }
    public decimal ReceitaMes { get; set; }
    /// <summary>#2821: falso quando a API omite a receita a quem não tem a permissão de relatórios.</summary>
    public bool ReceitaDisponivel { get; set; } = true;
    public decimal MediaVendasDiaria { get; set; }

    public int EstoqueCritico { get; set; }
    public int ProximosVencimento { get; set; }
    public int ProdutosParados { get; set; }
    public int LotesVencidos { get; set; }
    public int SugestoesReposicao { get; set; }

    // Resumo do dia (Pulso de hoje) — vem de /analytics/dia
    public int PedidosEntreguesHoje { get; set; }
    public decimal FaturamentoHoje { get; set; }
    public decimal TicketMedioHoje { get; set; }
    public int PedidosPendentes { get; set; }
    public decimal ValorPedidosPendentes { get; set; }
    public bool CaixaAbertaHoje { get; set; }
    public bool CaixaFechadaHoje { get; set; }
    public decimal SaldoCaixaAtual { get; set; }
    // issue 988: composicao do saldo, para o card poder mostrar de onde o numero veio.
    public decimal CaixaVendas { get; set; }
    public decimal CaixaPagamentosPedidos { get; set; }
    public int PixRecebidosHoje { get; set; }
    public decimal ValorPixHoje { get; set; }
    public bool OnboardingCompleto { get; set; } = true;
    public int CategoriasCount { get; set; }
    public int EntradasCount { get; set; }

    // Checklist de ativacao "Comece por aqui" (issue #415). Conta so dado real;
    // a exclusao dos Ids de demonstracao entra junto com a loja-demo.
    public List<PassoOnboarding> OnboardingPassos { get; set; } = [];
    public bool MostrarChecklist { get; set; }

    /// <summary>#2744: o resumo do dia veio (403 para quem não lê relatórios). Sem ele, caixa e pedidos são desconhecidos, não zero.</summary>
    public bool ResumoDiaDisponivel { get; set; }
    public int OnboardingConcluidos => OnboardingPassos.FindAll(p => p.Concluido).Count;
    public int OnboardingTotal => OnboardingPassos.Count;

    public List<MovimentacaoRecente> MovimentacoesRecentes { get; set; } = [];
    public List<string> GraficoLabels { get; set; } = [];
    public List<decimal> GraficoDados { get; set; } = [];

    public bool IaConfigurada { get; set; }
    public bool IaIlimitada { get; set; }
    public int GeracoesIaUsadas { get; set; }
    public int GeracoesIaLimite { get; set; }
    public int GeracoesIaPercent => IaIlimitada || GeracoesIaLimite == 0
        ? 0
        : (int)Math.Min(100, Math.Round((double)GeracoesIaUsadas / GeracoesIaLimite * 100));

    public decimal ReceitaMesAtual { get; set; }
    public decimal ReceitaMesAnterior { get; set; }
    public int VariacaoReceitaPercent =>
        ReceitaMesAnterior == 0
            ? 0
            : (int)Math.Round((double)((ReceitaMesAtual - ReceitaMesAnterior) / ReceitaMesAnterior) * 100);
    public bool TemComparativoReceita => ReceitaMesAnterior > 0 && ReceitaMesAtual > 0;

    public bool TemAlertasCriticos => EstoqueCritico > 0 || ProximosVencimento > 0;
    public bool TemQualquerAlerta =>
        EstoqueCritico > 0 || ProximosVencimento > 0 || ProdutosParados > 0 || SugestoesReposicao > 0 || LotesVencidos > 0;

    public bool ResumoApiFalhou { get; set; }
    public bool TodasApisFalharam { get; set; }
}

public class MovimentacaoRecente
{
    public string Tipo { get; set; } = string.Empty;
    public int TotalMovimentacoes { get; set; }
    public decimal Qty { get; set; }
    public decimal? Valor { get; set; }
    public DateOnly Data { get; set; }
}

// Um passo do checklist de ativacao do dashboard (issue #415).
public record PassoOnboarding(string Titulo, bool Concluido, string Href, string Acao);
