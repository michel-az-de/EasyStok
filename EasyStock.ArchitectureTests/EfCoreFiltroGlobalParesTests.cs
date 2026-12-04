using System.Text.RegularExpressions;
using EasyStock.Infra.Postgre.Data;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace EasyStock.ArchitectureTests;

/// <summary>
/// #3623: o runtime ignora PossibleIncorrectRequiredNavigationWithQueryFilterInteractionWarning no
/// modelo inteiro. Este teste constroi o modelo SEM o Ignore e compara os pares "Pai filtrado -> Filho
/// de FK obrigatoria" com a lista aceita abaixo. Relacao nova falha aqui e obriga a decidir: ou o filho
/// e sempre lido pelo pai do mesmo tenant (entra na lista com o motivo), ou ganha EmpresaId e filtro proprio.
/// </summary>
[Trait("Category", "Architecture")]
public class EfCoreFiltroGlobalParesTests
{
    private const string FilhoDoPai = "filho sem EmpresaId, FK obrigatoria do pai do mesmo tenant, lido pelo pai";

    private static readonly Dictionary<string, string> ParesAceitos = new()
    {
        ["Cliente -> ClienteDocumento"] = FilhoDoPai,
        ["Cliente -> ClienteEndereco"] = FilhoDoPai,
        ["Cliente -> ClienteTelefone"] = FilhoDoPai,
        ["Fatura -> FaturaEvento"] = FilhoDoPai,
        ["Fatura -> FaturaItem"] = FilhoDoPai,
        ["Fornecedor -> FornecedorAlteracao"] = FilhoDoPai + " (historico de alteracoes)",
        ["ItemEstoque -> ItemVenda"] = "ItemVenda e filho da Venda (mesmo tenant) e referencia o ItemEstoque do mesmo tenant; so e lido pela Venda; o isolamento do banco e a RLS",
        ["ListaCompras -> ItemListaCompras"] = FilhoDoPai,
        ["Loja -> ConfiguracaoLoja"] = "configuracao 1:1 da Loja do tenant, lida a partir da Loja",
        ["Lote -> LoteEtiqueta"] = FilhoDoPai,
        ["Lote -> LoteItem"] = FilhoDoPai,
        ["NfeDocumento -> NfeEvento"] = FilhoDoPai,
        ["NfeDocumento -> NfeItem"] = FilhoDoPai,
        ["OutboxMensagemNotificacao -> LogEnvioNotificacao"] = FilhoDoPai + " (log de tentativas de envio)",
        ["Pedido -> PedidoEvento"] = FilhoDoPai,
        ["Pedido -> PedidoItem"] = FilhoDoPai,
        ["Pedido -> PedidoPagamento"] = FilhoDoPai,
        ["PedidoFornecedor -> PedidoFornecedorItem"] = FilhoDoPai,
        ["Perfil -> PerfilPermissao"] = FilhoDoPai,
        ["Venda -> VendaAlteracao"] = FilhoDoPai + " (historico de alteracoes)",
    };

    [Fact]
    public void Pares_Com_Filtro_Global_Na_Ponta_Obrigatoria_Sao_Os_Aceitos()
    {
        var avisos = new List<string>();
        var options = new DbContextOptionsBuilder<EasyStockDbContext>()
            .UseNpgsql("Host=fake;Database=fake;Username=fake;Password=fake")
            .EnableServiceProviderCaching(false) // modelo novo: o cache global calaria os avisos
            .LogTo(avisos.Add, LogLevel.Warning)
            .Options;
        using var context = new EasyStockDbContext(options);
        _ = context.Model;

        var pares = avisos
            .Where(a => a.Contains("PossibleIncorrectRequiredNavigationWithQueryFilterInteractionWarning"))
            .Select(a => Regex.Match(a, @"Entity '(\w+)'.*?entity '(\w+)'", RegexOptions.Singleline))
            .Where(m => m.Success)
            .Select(m => $"{m.Groups[1].Value} -> {m.Groups[2].Value}")
            .Distinct()
            .OrderBy(p => p)
            .ToList();

        pares.Should().NotBeEmpty("o modelo sem o Ignore tem que reportar os pares");
        pares.Should().BeEquivalentTo(ParesAceitos.Keys,
            "par novo precisa de decisao: aceitar com motivo aqui ou dar EmpresaId e filtro ao filho (#3623). Atuais: {0}",
            string.Join("; ", pares));
    }
}
