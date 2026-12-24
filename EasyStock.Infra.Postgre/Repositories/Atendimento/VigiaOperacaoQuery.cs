using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Domain.Sales;
using EasyStock.Infra.Postgre.Data;

namespace EasyStock.Infra.Postgre.Repositories.Atendimento;

/// <summary>Leituras da vigia da operação (#2096). Só lê: viagem, despacho e cotação seguem com os próprios fluxos.</summary>
public sealed class VigiaOperacaoQuery(EasyStockDbContext db) : IVigiaOperacaoQuery
{
    private static readonly string[] Finalizados =
    [
        StatusPedidoMapper.Entregue, StatusPedidoMapper.Cancelado, StatusPedidoMapper.Rascunho,
        // Pix não pago, carrinho abandonado e exceção que a dona ainda não aprovou não são compromisso da cozinha.
        StatusPedidoMapper.AguardandoPagamento, StatusPedidoMapper.AguardandoAprovacaoBaba,
        StatusPedidoMapper.AguardandoAceiteCanal,
    ];

    // O que a cozinha e a entrega ainda têm de levar até o fim (#4048, #4049).
    private static readonly string[] EmAndamento =
    [
        StatusPedidoMapper.Aguardando, StatusPedidoMapper.AprovadoBaba, StatusPedidoMapper.Preparando,
        StatusPedidoMapper.Pronto, StatusPedidoMapper.SaiuParaEntrega,
    ];

    // Corrida que não leva mais o pedido: cancelada, falhou, voltando ou já entregue.
    private static readonly string[] DespachoEncerrado = ["cancelado", "falha", "devolvendo", "entregue"];

    public async Task<IReadOnlyList<PedidoProntoSemEntregador>> ListarProntosSemEntregadorAsync(
        Guid empresaId, DateTime prontoDesdeUtc, DateTime prontoAteUtc, int limite, CancellationToken ct = default)
    {
        var viagensAtivas = db.Viagens.Where(v => v.EmpresaId == empresaId
            && (v.Situacao == SituacaoViagem.Montando || v.Situacao == SituacaoViagem.EmRota));

        var linhas = await db.Pedidos.AsNoTracking()
            .Where(p => p.EmpresaId == empresaId
                && p.Status == StatusPedidoMapper.Pronto
                && p.EnderecoEntrega != null && p.EnderecoEntrega != "")
            // Atendido: viagem ativa com entregador, ou viagem com corrida chamada (Lalamove) ainda de pé.
            .Where(p => !viagensAtivas.Any(v => v.Paradas.Any(pa => pa.PedidoId == p.Id)
                && (v.EntregadorId != null
                    || db.Set<DespachoLogistica>().Any(d => d.EmpresaId == empresaId && d.ViagemId == v.Id
                        && !DespachoEncerrado.Contains(d.Status)))))
            .Select(p => new
            {
                p.Id,
                p.ClienteNome,
                ProntoDesde = db.Set<PedidoEvento>()
                    .Where(e => e.PedidoId == p.Id && e.StatusNovo == StatusPedidoMapper.Pronto)
                    .Max(e => (DateTime?)e.OcorridoEm) ?? p.AlteradoEm,
            })
            .Where(x => x.ProntoDesde <= prontoAteUtc && x.ProntoDesde >= prontoDesdeUtc)
            .OrderByDescending(x => x.ProntoDesde)
            .Take(limite)
            .ToListAsync(ct);

        return linhas.Select(x => new PedidoProntoSemEntregador(x.Id, x.ClienteNome, x.ProntoDesde)).ToList();
    }

    public async Task<IReadOnlyList<EncomendaEmAberto>> ListarEncomendasAsync(
        Guid empresaId, DateTime deUtc, DateTime ateUtc, int limite, CancellationToken ct = default)
    {
        var linhas = await db.Pedidos.AsNoTracking()
            .Where(p => p.EmpresaId == empresaId
                && p.AgendadoParaEm != null && p.AgendadoParaEm > deUtc && p.AgendadoParaEm <= ateUtc
                && !Finalizados.Contains(p.Status))
            .OrderBy(p => p.AgendadoParaEm)
            .Take(limite)
            .Select(p => new { p.Id, p.ClienteNome, p.AgendadoParaEm, p.ConfirmadoPeloClienteEm, p.CriadoEm })
            .ToListAsync(ct);

        return linhas.Select(x => new EncomendaEmAberto(x.Id, x.ClienteNome, x.AgendadoParaEm!.Value, x.ConfirmadoPeloClienteEm, x.CriadoEm))
            .ToList();
    }

    public async Task<IReadOnlyList<ItemFreezerParaConferir>> ListarFreezerParaConferirAsync(
        Guid empresaId, DateTime? venceAteUtc, DateTime? produzidoAteUtc, int limite, CancellationToken ct = default)
    {
        if (venceAteUtc is null && produzidoAteUtc is null) return [];

        // Etiqueta sem baixa = unidade que o sistema acha que ainda está no freezer.
        var linhas = await db.Set<LoteEtiqueta>().AsNoTracking()
            .Where(e => e.Status != LoteEtiquetaStatus.Consumida && e.Status != LoteEtiquetaStatus.Divergente)
            .Join(db.Set<LoteItem>(), e => e.LoteItemId, i => i.Id, (e, i) => new { e, i })
            .Join(db.Lotes, x => x.i.LoteId, l => l.Id, (x, l) => new { x.e, x.i, l })
            .Where(x => x.l.EmpresaId == empresaId && x.l.Status != "em_producao")
            .Where(x => (venceAteUtc != null && x.i.ExpiraEm != null && x.i.ExpiraEm <= venceAteUtc)
                || (produzidoAteUtc != null && x.l.DataProducao <= produzidoAteUtc))
            .GroupBy(x => new { x.i.Id, x.i.Nome, x.l.Codigo, x.l.DataProducao, x.i.ExpiraEm })
            .Select(g => new { g.Key.Nome, g.Key.Codigo, g.Key.DataProducao, g.Key.ExpiraEm, Unidades = g.Count() })
            .OrderBy(x => x.ExpiraEm ?? x.DataProducao)
            .Take(limite)
            .ToListAsync(ct);

        return linhas.Select(x => new ItemFreezerParaConferir(x.Nome, x.Codigo, x.DataProducao, x.ExpiraEm, x.Unidades)).ToList();
    }

    public async Task<IReadOnlyList<PedidoAbertoComCliente>> ListarPedidosAbertosComClienteAsync(
        Guid empresaId, DateTime criadoDesdeUtc, int limite, CancellationToken ct = default)
    {
        var linhas = await db.Pedidos.AsNoTracking()
            .Where(p => p.EmpresaId == empresaId && p.CriadoEm >= criadoDesdeUtc && !Finalizados.Contains(p.Status))
            .OrderByDescending(p => p.CriadoEm)
            .Take(limite)
            .Select(p => new
            {
                p.Id, p.ClienteNome, p.ClienteId, p.EnderecoEntrega, p.EnderecoConfirmadoEm, p.Origem,
                Cliente = db.Clientes.Where(c => c.EmpresaId == empresaId && c.Id == p.ClienteId)
                    .Select(c => new
                    {
                        c.Nome,
                        // O telefone mora no cadastro ou na lista de telefones do cliente.
                        Telefone = c.Telefone != null && c.Telefone != "" ? c.Telefone
                            : db.Set<ClienteTelefone>().Where(t => t.ClienteId == c.Id).Select(t => t.Numero).FirstOrDefault(),
                        c.FotoChave,
                    }).FirstOrDefault(),
            })
            .ToListAsync(ct);

        // Cliente apagado: o pedido aponta para um cadastro que não existe mais, e isso é "sem cadastro ligado".
        return linhas.Select(x => new PedidoAbertoComCliente(x.Id, x.ClienteNome, x.Cliente is null ? null : x.ClienteId,
            x.Cliente?.Nome, x.Cliente?.Telefone, x.Cliente?.FotoChave, x.EnderecoEntrega, x.EnderecoConfirmadoEm, x.Origem)).ToList();
    }

    public async Task<PedidosParados> ContarPedidosParadosAsync(Guid empresaId, DateTime paradoAntesDeUtc, CancellationToken ct = default)
    {
        var resumo = await db.Pedidos.AsNoTracking()
            .Where(p => p.EmpresaId == empresaId && p.AgendadoParaEm == null && EmAndamento.Contains(p.Status))
            // Parado desde a última mudança de etapa; se ela não bate com o status atual (pedido retomado), vale AlteradoEm.
            .Select(p => db.Set<PedidoEvento>()
                // Evento com a mesma etapa nos dois lados (pagamento removido ou desfeito) não conta; o de criação conta.
                .Where(e => e.PedidoId == p.Id && e.StatusNovo != null && e.StatusNovo != "" && e.StatusNovo != e.StatusAntigo)
                .OrderByDescending(e => e.OcorridoEm)
                .Select(e => (DateTime?)(e.StatusNovo == p.Status ? e.OcorridoEm : p.AlteradoEm))
                .FirstOrDefault() ?? p.AlteradoEm)
            .Where(desde => desde < paradoAntesDeUtc)
            .GroupBy(_ => 1)
            .Select(g => new { Total = g.Count(), MaisAntigo = g.Min() })
            .FirstOrDefaultAsync(ct);

        return new PedidosParados(resumo?.Total ?? 0, resumo?.MaisAntigo);
    }

    public async Task<SituacaoDoCaixa> ObterSituacaoDoCaixaAsync(Guid empresaId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        // Sessão aberta é a mesma regra da tela do caixa.
        var pendente = await new CaixaRepository(db).GetAberturaPendenteAsync(empresaId);
        var ultimaAbertura = await db.MovimentosCaixa.AsNoTracking()
            .Where(m => m.EmpresaId == empresaId && m.EstornadoEm == null && m.Tipo == "abertura")
            .MaxAsync(m => (DateTime?)m.DataMovimento, ct);

        return new SituacaoDoCaixa(pendente is not null, ultimaAbertura);
    }

    public Task<int> ContarPedidosEmAndamentoAsync(Guid empresaId, CancellationToken ct = default) =>
        db.Pedidos.AsNoTracking().CountAsync(p => p.EmpresaId == empresaId && EmAndamento.Contains(p.Status), ct);
}
