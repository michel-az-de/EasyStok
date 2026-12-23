using EasyStock.Domain.Entities.Financeiro;
using EasyStock.Domain.Enums.Financeiro;
using EasyStock.Infra.Postgre.Data;

namespace EasyStock.Infra.Postgre.IntegrationTests;

/// <summary>#3802: semeia a conta a receber gerada de um pedido (R$ 100) com uma baixa já confirmada na parcela.</summary>
internal static class ContaDoPedidoComBaixa
{
    public static void Semear(EasyStockDbContext db, Guid empresaId, Guid pedidoId, decimal baixa)
    {
        var categoria = CategoriaFinanceira.Criar(empresaId, "Rec", TipoCategoriaFinanceira.Receita);
        db.CategoriasFinanceiras.Add(categoria);
        var conta = ContaReceber.Criar(empresaId, null, categoria.Id, "Pedido", DateTime.UtcNow.Date,
            origem: OrigemContaFinanceira.Pedido, origemRefId: pedidoId);
        var parcela = conta.AdicionarParcela(1, 100m, DateTime.UtcNow.Date.AddDays(7));
        conta.Emitir();
        parcela.RegistrarPagamento(PagamentoParcela.CriarConfirmado(empresaId, TipoLadoFinanceiro.Receber, baixa, "pix", DateTime.UtcNow), DateTime.UtcNow);
        conta.AtualizarStatusPorParcelas();
        db.ContasReceber.Add(conta);
    }
}
