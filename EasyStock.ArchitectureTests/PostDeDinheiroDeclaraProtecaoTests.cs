using System.Reflection;
using EasyStock.Api.Authorization;
using EasyStock.Api.Hosting;
using EasyStock.Api.Middleware;
using EasyStock.Domain.Enums;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationModels;

namespace EasyStock.ArchitectureTests;

/// <summary>
/// #917 (S9): o <see cref="IdempotencyMiddleware"/> só age nos prefixos de <c>ConfigurarRotasIdempotentes</c>, então um
/// POST novo de dinheiro ou de estoque nascia sem ninguém perguntar o que acontece quando a resposta se perde e o
/// cliente envia de novo. Todo POST desses dois grupos está num prefixo coberto ou declara aqui o que segura a repetição.
/// </summary>
[Trait("Category", "Architecture")]
public class PostDeDinheiroDeclaraProtecaoTests
{
    /// <summary>Dinheiro fora dos módulos Caixa e Produção.</summary>
    private static readonly HashSet<string> OutrosControllers =
    [
        "ContasAPagar", "ContasAReceber", "CategoriasFinanceiras", "CentrosCusto", "Fornecedor",
        "Pedidos", "PedidosCobranca", "AtendimentoCorridas", "AtendimentoLogistica",
    ];

    private const string GravaOEstadoPedido = "grava o estado pedido: repetir não muda nada";
    private const string ChaveNoCorpo = "chave no corpo, conferida atrás da trava";

    private static readonly Dictionary<string, string> ProtegidoSemChave = new(StringComparer.Ordinal)
    {
        ["Caixa.Abrir"] = "índice único por loja e dia: a segunda abertura é recusada",
        ["Caixa.Fechar"] = "dia fechado não fecha de novo, atrás da trava do Caixa",
        ["CategoriasFinanceiras.Criar"] = "nome repetido no mesmo nível é recusado no envio em sequência; em paralelo, não",
        ["CategoriasFinanceiras.Inativar"] = GravaOEstadoPedido,
        ["CategoriasFinanceiras.Mover"] = GravaOEstadoPedido,
        ["CategoriasFinanceiras.Reativar"] = GravaOEstadoPedido,
        ["CentrosCusto.Criar"] = "código repetido é recusado",
        ["CentrosCusto.Inativar"] = GravaOEstadoPedido,
        ["CentrosCusto.Reativar"] = GravaOEstadoPedido,
        ["AtendimentoLogistica.Automatico"] = ChaveNoCorpo,
        ["AtendimentoLogistica.Contratar"] = ChaveNoCorpo,
        ["AtendimentoLogistica.Cotar"] = "cotação: não contrata nem cobra",
        ["AtendimentoLogistica.Evento"] = ChaveNoCorpo,
        ["AtendimentoLogistica.Pagar"] = ChaveNoCorpo,
        ["AtendimentoLogistica.PrepararDemonstracao"] = "dados de demonstração",
        ["EtiquetaTemplates.Create"] = "modelo de impressão: não mexe em dinheiro nem em saldo",
        ["EtiquetaTemplates.SetDefault"] = GravaOEstadoPedido,
        ["EtiquetasPdf.Gerar"] = "devolve o PDF, não grava",
        ["ItemEstoque.Estornar"] = "a saída já estornada não volta de novo, com a linha travada",
        ["Lotes.Finalizar"] = "lote finalizado devolve o mesmo resultado",
        ["Lotes.GarantirNumeroCurto"] = "lote numerado devolve o mesmo número",
        ["Lotes.MarcarImpressas"] = "etiqueta já marcada mantém o retrato",
        ["Mobile.MobileBatches.Link"] = "o lote do ERP já criado para este lote é reaproveitado",
        ["Mobile.MobileBatches.Unlink"] = GravaOEstadoPedido,
        ["Mobile.MobileCash.Promover"] = "o movimento com a mesma referência é reaproveitado",
        ["Mobile.MobileCash.Unlink"] = GravaOEstadoPedido,
        ["Mobile.MobileOrders.BackfillVendas"] = "uma chamada por empresa (trava), e só pega pedido entregue ainda sem venda",
        ["Mobile.MobileProducts.ReconcileStock"] = "copia o saldo do ERP: repetir grava o mesmo número",
    };

    /// <summary>Dívida da #917: repetir o envio grava de novo. Só diminui; POST novo não entra aqui.</summary>
    private static readonly HashSet<string> SemProtecao = new(StringComparer.Ordinal)
    {
        "CadastrosFinanceiros.CriarConta",
        "EstoqueDesacertos.Ajustar",
        "ItemEstoque.ReporEstoque",
        "Lotes.AddItem",
        "Lotes.Create",
    };

    [Fact]
    public void Post_de_dinheiro_ou_estoque_tem_chave_ou_declara_o_que_segura_a_repeticao()
    {
        var semDeclaracao = PostsForaDoMiddleware()
            .Where(p => !ProtegidoSemChave.ContainsKey(p.Acao) && !SemProtecao.Contains(p.Acao))
            .Select(p => $"{p.Acao} ({p.Rota})").ToList();

        semDeclaracao.Should().BeEmpty(
            "o cliente repete o envio quando a resposta se perde. Ponha a rota em ConfigurarRotasIdempotentes e mande a " +
            "chave na tela, ou declare em ProtegidoSemChave o que já segura a repetição (#917).");
    }

    [Fact]
    public void Declaracao_que_deixou_de_valer_sai_da_lista()
    {
        var foraDoMiddleware = PostsForaDoMiddleware().Select(p => p.Acao).ToHashSet(StringComparer.Ordinal);

        ProtegidoSemChave.Keys.Concat(SemProtecao).Where(a => !foraDoMiddleware.Contains(a)).ToList().Should().BeEmpty(
            "a ação foi coberta pelo middleware, mudou de nome ou não existe mais: tire-a daqui.");
        ProtegidoSemChave.Keys.Intersect(SemProtecao).Should().BeEmpty();
    }

    private static IReadOnlyList<(string Acao, string Rota)> PostsForaDoMiddleware()
    {
        var cobertas = PipelineExtensions.ConfigurarRotasIdempotentes(new IdempotencyOptions());
        return (from controller in typeof(EasyStock.Api.Http.EasyStockControllerBase).Assembly.GetTypes()
                where !controller.IsAbstract && typeof(ControllerBase).IsAssignableFrom(controller)
                from acao in controller.GetMethods()
                where DeDinheiroOuEstoque(controller, acao.Name)
                from post in acao.GetCustomAttributes<HttpPostAttribute>()
                from prefixo in controller.GetCustomAttributes<RouteAttribute>()
                let rota = "/" + AttributeRouteModel.CombineTemplates(prefixo.Template, post.Template)
                where !cobertas.PathMatchesAny(rota)
                select ($"{ModulosConvention.Chave(controller)}.{acao.Name}", rota)).ToList();
    }

    private static bool DeDinheiroOuEstoque(Type controller, string acao) =>
        OutrosControllers.Contains(ModulosConvention.Chave(controller))
        || ModulosConvention.ModulosDe(controller, acao) is { } modulos
            && modulos.All(m => m is Modulo.Caixa or Modulo.Producao);
}
