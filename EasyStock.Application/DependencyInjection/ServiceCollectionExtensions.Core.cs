// Camada Core de Negócio
// Registra UseCases relacionados a: Pedidos, Caixa, Lotes, Produtos, Estoque, Listas de Compras

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using EasyStock.Application.Services;
using EasyStock.Application.UseCases.CriarPedido;
using EasyStock.Application.UseCases.AtualizarStatusPedido;
using EasyStock.Application.UseCases.CancelarPedido;
using EasyStock.Application.UseCases.ObterPedidoDetalhes;
using EasyStock.Application.UseCases.AdicionarItemPedido;
using EasyStock.Application.UseCases.RemoverItemPedido;
using EasyStock.Application.UseCases.RegistrarPagamentoPedido;
using EasyStock.Application.UseCases.RemoverPagamentoPedido;
using EasyStock.Application.UseCases.ListarPedidosCliente;
using EasyStock.Application.UseCases.AlterarAgendamentoPedido;
using EasyStock.Application.UseCases.AbrirCaixa;
using EasyStock.Application.UseCases.FecharCaixa;
using EasyStock.Application.UseCases.RegistrarMovimentoCaixa;
using EasyStock.Application.UseCases.EstornarMovimentoCaixa;
using EasyStock.Application.UseCases.ListarMovimentosCaixa;
using EasyStock.Application.UseCases.ListarLinhasCaixa;
using EasyStock.Application.UseCases.ObterCaixaDia;
using EasyStock.Application.UseCases.ListarFechamentosCaixa;
using EasyStock.Application.UseCases.Caixa;
using EasyStock.Application.UseCases.CriarLote;
using EasyStock.Application.UseCases.AdicionarItemLote;
using EasyStock.Application.UseCases.RemoverItemLote;
using EasyStock.Application.UseCases.AtualizarPesoLoteItem;
using EasyStock.Application.UseCases.FinalizarLote;
using EasyStock.Application.UseCases.ListarLotes;
using EasyStock.Application.UseCases.ObterLoteDetalhes;
using EasyStock.Application.UseCases.Etiquetas;
using EasyStock.Application.UseCases.Etiquetas.Folha;
using EasyStock.Application.UseCases.ListasCompras;
using EasyStock.Application.UseCases.CadastrarProduto;
using EasyStock.Application.UseCases.GerenciarProduto;
using EasyStock.Application.UseCases.GerenciarVariacaoProduto;
using EasyStock.Application.UseCases.GerenciarUploads;
using EasyStock.Application.UseCases.GerenciarCategoria;
using EasyStock.Application.UseCases.RegistrarEntradaEstoque;
using EasyStock.Application.UseCases.DocumentoEntrada;
using EasyStock.Application.UseCases.RegistrarSaidaEstoque;
using EasyStock.Application.UseCases.EstornarSaida;
using EasyStock.Application.UseCases.ReporEstoque;
using EasyStock.Application.UseCases.BuscarEstoqueInteligente;
using EasyStock.Application.UseCases.CalcularProducao;
using EasyStock.Application.UseCases.PreviewSugestaoCompra;
using EasyStock.Application.UseCases.CriarSugestaoCompra;
using EasyStock.Application.UseCases.GerenciarComposicao;
using EasyStock.Application.UseCases.AdicionarItemPedidoFornecedor;
using EasyStock.Application.UseCases.Financeiro.BaixarLancamento;

namespace EasyStock.Application.DependencyInjection;

/// <summary>
/// Extensão de ServiceCollection para registrar UseCases Core de Negócio.
/// Faz parte da divisão de responsabilidades do ServiceCollectionExtensions.
/// </summary>
public static partial class ServiceCollectionExtensions
{
    /// <summary>
    /// Registra todos os UseCases core: Pedidos, Caixa, Lotes, Produtos, Estoque, Listas de Compras.
    /// </summary>
    public static IServiceCollection AddEasyStockCoreUseCases(this IServiceCollection services)
    {
        // Onda P2 — Pedidos do cliente
        services.AddOptions<PedidoEstoqueOptions>();
        services.AddScoped<PedidoEstoqueIntegrationService>();
        services.AddScoped<CriarPedidoUseCase>();
            services.AddScoped<EasyStock.Application.Services.Pedidos.EnderecoEntregaPedido>();
        services.AddScoped<AtualizarStatusPedidoUseCase>();
        // S19: KDS do console sobre Pedido
        services.AddScoped<EasyStock.Application.UseCases.Operacao.Kds.ListarPedidosKdsUseCase>();
        services.AddScoped<EasyStock.Application.UseCases.Operacao.Kds.AtualizarStatusPedidosEmLoteUseCase>();
        services.AddScoped<EasyStock.Application.UseCases.Atendimento.Esteira.LancarLotePapelUseCase>();
        // S21: início previsto do preparo e aviso de atraso (PedidoAtrasoJob)
        services.AddScoped<EasyStock.Application.Services.Pedidos.NumeradorPedidoDoDia>(); // S53: número do dia
        services.AddScoped<EasyStock.Application.Services.Pedidos.CalculadoraInicioPrevistoPedido>();
        services.AddScoped<EasyStock.Application.UseCases.Operacao.Atraso.NotificarAtrasoPedidoUseCase>();
        // N11: miolo do CaixaEsquecidoJob (sino + PrazoEstourado).
        services.AddScoped<EasyStock.Application.UseCases.Caixa.AvisarCaixasEsquecidasUseCase>();
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<EasyStock.Application.Services.Pedidos.EfeitosCancelamentoPedido>();
        services.AddScoped<CancelarPedidoUseCase>();
        services.AddScoped<ObterPedidoDetalhesUseCase>();
        services.AddScoped<AdicionarItemPedidoUseCase>();
        services.AddScoped<RemoverItemPedidoUseCase>();
        // #1717-8: a quitação manual expira o link online que cancelou. O cliente do Mercado Pago só é resolvido
        // quando há preferência a expirar: host sem pagamento (testes de banco, Worker) monta a quitação sem ele.
        services.TryAddScoped(sp => new Lazy<EasyStock.Application.Ports.Output.Pagamentos.IMercadoPagoClient>(
            () => sp.GetRequiredService<EasyStock.Application.Ports.Output.Pagamentos.IMercadoPagoClient>()));
        services.AddScoped<EasyStock.Application.Services.Pedidos.ExpiracaoPreferenciaMercadoPago>();
        services.AddScoped<EasyStock.Application.Services.Pedidos.QuitacaoPedido>();
        // #4044: preguiçosa na baixa da conta; o grafo arrasta o Mercado Pago, que os testes de banco não têm (#1726).
        services.AddScoped(sp => new Lazy<EasyStock.Application.Services.Pedidos.QuitacaoPedido>(
            () => sp.GetRequiredService<EasyStock.Application.Services.Pedidos.QuitacaoPedido>()));
        services.AddScoped<EasyStock.Application.Services.Pedidos.CanhotoClienteDoApp>(); // #3190: canhoto pelo app
        services.AddScoped<RegistrarPagamentoPedidoUseCase>();
        services.AddScoped<RemoverPagamentoPedidoUseCase>();
        services.AddScoped<EasyStock.Application.UseCases.FinalizarVendaBalcao.FinalizarVendaBalcaoUseCase>();
        services.AddScoped<ListarPedidosUseCase>();
        services.AddScoped<EasyStock.Application.UseCases.Pedidos.ResumoPedidosUseCase>(); // #3294: indicadores da tela Pedidos
        services.AddScoped<AlterarAgendamentoPedidoUseCase>();
        services.AddScoped<TrocarJanelaPedidoUseCase>();

        // Onda P3 — Caixa
        // Fonte ÚNICA do saldo esperado (consumida por /caixa e pelo Dashboard/Admin via
        // AnalyticsRepository.ResumoDia) — elimina divergência de saldo entre telas (BUG-1).
        services.AddScoped<ICaixaSaldoCalculator, CaixaSaldoCalculator>();
        services.AddScoped<AbrirCaixaUseCase>();
        services.AddScoped<FecharCaixaUseCase>();
        services.AddScoped<RegistrarMovimentoCaixaUseCase>();
        services.AddScoped<EstornarMovimentoCaixaUseCase>();
        services.AddScoped<ListarMovimentosCaixaUseCase>();
        services.AddScoped<ObterCaixaDiaUseCase>();
        services.AddScoped<ListarLinhasCaixaUseCase>();
        services.AddScoped<ListarFechamentosCaixaUseCase>();

        // Onda P5.A — Lotes
        services.AddScoped<CriarLoteUseCase>();
        services.AddScoped<AdicionarItemLoteUseCase>();
        services.AddScoped<RemoverItemLoteUseCase>();
        services.AddScoped<FinalizarLoteUseCase>();
        services.AddScoped<EasyStock.Application.UseCases.Producao.RegistrarProducaoUseCase>(); // S23 (#1137)
        services.AddScoped<EasyStock.Application.UseCases.Producao.BaixaDeInsumosDaProducao>(); // D-M2-01 (#1499)
        services.AddScoped<AtualizarPesoLoteItemUseCase>(); // C2 backfill (R3 bloqueio)
        services.AddScoped<ListarLotesUseCase>();
        services.AddScoped<ObterLoteDetalhesUseCase>();
        services.AddScoped<GerarDocumentoEntradaUseCase>(); // P5: PDF etiqueta + Nota de Entrada

        // Módulo Etiquetas (F2)
        services.AddScoped<ListarTemplatesUseCase>();
        services.AddScoped<CriarTemplateUseCase>();
        services.AddScoped<AtualizarTemplateUseCase>();
        services.AddScoped<RemoverTemplateUseCase>();
        services.AddScoped<DefinirPadraoUseCase>();
        services.AddScoped<MontarPayloadRenderUseCase>();
        services.AddScoped<MarcarEtiquetasImpressasUseCase>();
        services.AddScoped<SalvarFichaTecnicaUseCase>();
        services.AddScoped<GerarFolhaEtiquetasPdfUseCase>(); // #2200: folha A4 em PDF
        services.AddSingleton(_ => new VagasDeFolhaPdf()); // #2200: teto de folhas em PDF ao mesmo tempo, no processo

        // Onda P5.B — Listas de Compras
        services.AddScoped<ListarListasComprasUseCase>();
        services.AddScoped<ObterListaComprasUseCase>();
        services.AddScoped<CriarListaComprasUseCase>();
        services.AddScoped<ArquivarListaComprasUseCase>();
        services.AddScoped<ReabrirListaComprasUseCase>();
        services.AddScoped<AdicionarItemListaComprasUseCase>();
        services.AddScoped<ToggleItemListaComprasUseCase>();
        services.AddScoped<RemoverItemListaComprasUseCase>();
        services.AddScoped<GerarListaComprasUseCase>();
        services.AddScoped<GerarPedidosDaListaUseCase>();

        // Produtos e Categorias
        services.AddScoped<CadastrarProdutoUseCase>();
        // F9: comandos especializados extraidos do facade GerenciarProdutoUseCase.
        services.AddScoped<EasyStock.Application.UseCases.GerenciarProduto.Comandos.AtualizarLimiaresProdutoUseCase>();
        services.AddScoped<EasyStock.Application.UseCases.GerenciarProduto.Comandos.RemoverProdutoUseCase>();
        services.AddScoped<EasyStock.Application.UseCases.GerenciarProduto.Comandos.RestaurarProdutoUseCase>();
        services.AddScoped<EasyStock.Application.UseCases.GerenciarProduto.Comandos.ReordenarFotosProdutoUseCase>();
        services.AddScoped<EasyStock.Application.UseCases.GerenciarProduto.Queries.ObterHistoricoProdutoUseCase>();
        services.AddScoped<EasyStock.Application.UseCases.GerenciarProduto.Queries.ObterDetalheProdutoUseCase>();
        services.AddScoped<EasyStock.Application.UseCases.GerenciarProduto.Comandos.AtualizarProdutoUseCase>();
        services.AddScoped<GerenciarProdutoUseCase>();
        services.AddScoped<DesempenhoDosProdutosUseCase>(); // #3299: desempenho da tela Produtos
        services.AddScoped<ListarProdutosPorDesempenhoUseCase>(); // #3303: lista de Produtos por vendas e sinais
        services.AddScoped<GerenciarVariacaoProdutoUseCase>();
        services.AddScoped<GerenciarUploadsUseCase>();
        services.AddScoped<EasyStock.Application.UseCases.Acervo.AcervoUseCase>();
        services.AddScoped<GerenciarCategoriaUseCase>();

        // Calculadora de Producao (Ondas 1.3 + 1.4 single; Onda 1 cesta in-context)
        services.AddScoped<CalcularProducaoUseCase>();
        services.AddScoped<CalcularCestaProducaoUseCase>();
        services.AddScoped<PreviewSugestaoCompraUseCase>();
        services.AddScoped<CriarSugestaoCompraUseCase>();
        services.AddScoped<GerenciarComposicaoUseCase>();
        services.AddScoped<AdicionarItemPedidoFornecedorUseCase>();

        // Estoque
        services.AddScoped<RegistrarEntradaEstoqueUseCase>();
        services.AddScoped<RegistrarSaidaEstoqueUseCase>();
        services.AddScoped<EstornarSaidaUseCase>();
        services.AddScoped<ReporEstoqueUseCase>();
        services.AddScoped<BuscarEstoqueInteligenteUseCase>();

        // Inventario (Contagem Fisica) — ADR / #704
        services.AddScoped<EasyStock.Application.UseCases.Inventario.CriarContagemUseCase>();
        services.AddScoped<EasyStock.Application.UseCases.Inventario.IniciarContagemUseCase>();
        services.AddScoped<EasyStock.Application.UseCases.Inventario.RegistrarItemContagemUseCase>();
        services.AddScoped<EasyStock.Application.UseCases.Inventario.FinalizarContagemUseCase>();
        services.AddScoped<EasyStock.Application.UseCases.Inventario.Desacertos.ListarDesacertosEstoqueUseCase>(); // S22
        services.AddScoped<EasyStock.Application.UseCases.Inventario.Desacertos.AjustarSaldoRapidoUseCase>(); // S22
        services.AddScoped<EasyStock.Application.UseCases.Inventario.CancelarContagemUseCase>();

        // Modulo Financeiro AR/AP — Lancamentos
        services.AddScoped<BaixarLancamentoUseCase>();

        return services;
    }
}
