using EasyStock.Application.Services.Storefront;
using EasyStock.Application.Common;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Services.Pedidos;
using EasyStock.Domain.Sales;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Infra.Postgre.Repositories.Atendimento;

namespace EasyStock.Infra.Postgre.Repositories;

/// <summary>
/// Leitura do KDS do console (S19). <c>EmpresaId</c> no WHERE além do RLS (ADR-0010).
/// </summary>
public sealed class KdsPedidoQueries(EasyStockDbContext db) : IKdsPedidoQueries
{
    /// <summary>Teto de cards <b>encerrados</b> por consulta (só vem encerrado se o status for pedido). Pedido aberto nunca é cortado.</summary>
    private const int Limite = 200;

    public async Task<IReadOnlyList<KdsPedidoLeitura>> ListarAsync(
        Guid empresaId,
        IReadOnlyCollection<string> status,
        DateOnly dataInicial,
        DateOnly dataFinal,
        CancellationToken ct = default,
        bool semLimiteInferior = false)
    {
        var statusLista = status.ToList();
        var encerrados = statusLista.Where(EhEncerrado).ToList();
        var abertos = statusLista.Except(encerrados).ToList();

        var baseQuery = db.Pedidos
            .AsNoTracking()
            .Include(p => p.Itens)
            .Include(p => p.Pagamentos)
            .AsSplitQuery();

        // #3765: pedido aberto não tem limite inferior de data na visão padrão (atrasado fica na cozinha até
        // encerrar) e não entra no teto. #1709-1: o teto guarda os encerrados mais novos; a tela segue do
        // mais antigo para o mais novo.
        var pedidos = await NaJanela(baseQuery, empresaId, abertos, semLimiteInferior ? null : dataInicial, dataFinal)
            .ToListAsync(ct);
        if (encerrados.Count > 0)
        {
            pedidos.AddRange(await NaJanela(baseQuery, empresaId, encerrados, dataInicial, dataFinal)
                .OrderByDescending(p => p.CriadoEm).Take(Limite).ToListAsync(ct));
        }

        if (pedidos.Count == 0) return [];
        pedidos = pedidos.OrderBy(p => p.CriadoEm).ToList();

        var ids = pedidos.Select(p => p.Id).ToList();
        var comandas = await NumeroComandaDoPedido.PorPedidosAsync(db, empresaId, ids, ct);
        var janelas = (await (
                from v in db.VagasOcupadas.AsNoTracking()
                join j in db.JanelasEntrega.AsNoTracking() on v.JanelaEntregaId equals j.Id
                where ids.Contains(v.PedidoId) && v.LiberadoEm == null
                select new { v.PedidoId, v.DataEntrega, j.Label, j.HoraInicio, j.HoraFim })
            .ToListAsync(ct))
            .GroupBy(x => x.PedidoId)
            .ToDictionary(g => g.Key, g => g.First());

        // Endereço do cadastro do cliente (S14), com EmpresaId no WHERE como o resto da leitura. O nome do
        // cadastro cobre o pedido que nasceu sem o retrato do cliente (#1474).
        var clienteIds = pedidos.Where(p => p.ClienteId != null).Select(p => p.ClienteId!.Value).Distinct().ToList();
        var clientes = clienteIds.Count == 0
            ? new Dictionary<Guid, ClienteDoPedido>()
            : (await db.Clientes
                .AsNoTracking()
                .Where(c => c.EmpresaId == empresaId && clienteIds.Contains(c.Id))
                .Select(c => new { c.Id, c.Nome, c.Endereco, c.Bairro, c.Cidade })
                .ToListAsync(ct))
                .ToDictionary(c => c.Id, c => new ClienteDoPedido(c.Nome, EnderecoEmTexto(c.Endereco, c.Bairro, c.Cidade)));

        var cardapioIds = pedidos
            .SelectMany(p => p.Itens)
            .Where(i => i.CardapioItemId != null)
            .Select(i => i.CardapioItemId!.Value)
            .Distinct()
            .ToList();
        var molhos = cardapioIds.Count == 0
            ? new Dictionary<Guid, string?>()
            : await db.CardapioItens
                .AsNoTracking()
                .Where(c => cardapioIds.Contains(c.Id) && c.SugestaoMolho != null)
                .ToDictionaryAsync(c => c.Id, c => c.SugestaoMolho, ct);

        var saldos = await SaldosFinanceirosEmLote.ConsultarAsync(db, empresaId, pedidos.Select(p => (p.Id, p.TotalPago)).ToList(), ct);

        return pedidos.Select(p =>
        {
            var janela = janelas.GetValueOrDefault(p.Id);
            var cliente = p.ClienteId is { } cid ? clientes.GetValueOrDefault(cid) : null;
            return new KdsPedidoLeitura(
                Id: p.Id,
                Status: p.Status,
                ClienteNome: string.IsNullOrWhiteSpace(p.ClienteNome) ? cliente?.Nome : p.ClienteNome,
                ClienteApt: p.ClienteApt,
                Observacoes: p.Observacoes,
                AgendadoParaEm: p.AgendadoParaEm,
                CriadoEm: p.CriadoEm,
                PagoEm: p.Pagamentos.Count == 0 ? null : p.Pagamentos.Max(g => g.PagoEm),
                DataProducao: janela?.DataEntrega ?? HorarioBrasil.DataOperacional(p.AgendadoParaEm ?? p.CriadoEm),
                InicioPrevistoEm: p.InicioPrevistoEm,
                Janela: janela is null ? null : new KdsJanelaLeitura(janela.Label, janela.DataEntrega, janela.HoraInicio, janela.HoraFim),
                Itens: p.Itens
                    .Where(i => !i.EhLinhaDeFrete)
                    .OrderBy(i => i.CriadoEm)
                    .Select(i => new KdsItemLeitura(
                        Nome: NomeCardapio.Exibicao(i.Nome) ?? i.Nome,
                        Variacao: i.VariacaoRotuloSnapshot,
                        Quantidade: i.Quantidade,
                        Observacao: i.Observacao,
                        Linha: i.LinhaSnapshot,
                        Molho: i.CardapioItemId is { } c ? molhos.GetValueOrDefault(c) : null))
                    .ToList(),
                Endereco: p.EnderecoEntrega ?? cliente?.Endereco,
                RequerAprovacao: p.RequerAprovacao,
                MotivoRequerAprovacao: p.MotivoRequerAprovacao,
                AReceber: SaldoFinanceiroPedido.AReceber(p, saldos[p.Id]),
                NumeroComanda: comandas.TryGetValue(p.Id, out var comanda) ? comanda : null,
                NumeroDoDia: p.NumeroDoDia,
                ConfirmadoPeloClienteEm: p.ConfirmadoPeloClienteEm);
        }).ToList();
    }

    /// <summary>
    /// Dia de produção: vaga ativa manda (pedido do storefront); sem vaga, agendamento; sem ele, criação.
    /// Aguardando aprovação não tem corte (#1238): a dona aprova hoje o pedido de daqui a 3 dias.
    /// <paramref name="dataInicial"/> nulo = sem limite inferior; o superior vale sempre.
    /// </summary>
    private IQueryable<Pedido> NaJanela(IQueryable<Pedido> consulta, Guid empresaId, List<string> status, DateOnly? dataInicial, DateOnly dataFinal)
    {
        var ini = dataInicial ?? DateOnly.MinValue;
        var iniUtc = dataInicial is { } d
            ? HorarioBrasil.JanelaDiaUtc(d).Item1
            : DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc);
        var fimUtc = HorarioBrasil.JanelaDiaUtc(dataFinal).Item2;
        return consulta
            .Where(p => p.EmpresaId == empresaId && status.Contains(p.Status))
            .Where(p =>
                p.Status == StatusPedidoMapper.AguardandoAprovacaoBaba
                || db.VagasOcupadas.Any(v => v.PedidoId == p.Id && v.LiberadoEm == null
                                          && v.DataEntrega >= ini && v.DataEntrega <= dataFinal)
                || (!db.VagasOcupadas.Any(v => v.PedidoId == p.Id && v.LiberadoEm == null)
                    && (p.AgendadoParaEm ?? p.CriadoEm) >= iniUtc
                    && (p.AgendadoParaEm ?? p.CriadoEm) < fimUtc));
    }

    private static bool EhEncerrado(string status) =>
        StatusPedidoMapper.TryParse(status, out var st) && StatusPedidoVocabulario.EhTerminal(st);

    private sealed record ClienteDoPedido(string? Nome, string? Endereco);

    /// <summary>Mesmo formato do despacho da viagem (S44): sem logradouro, sem endereço.</summary>
    private static string? EnderecoEmTexto(string? endereco, string? bairro, string? cidade)
    {
        if (string.IsNullOrWhiteSpace(endereco)) return null;
        return string.Join(", ", new[] { endereco, bairro, cidade }
            .Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!.Trim()));
    }
}
