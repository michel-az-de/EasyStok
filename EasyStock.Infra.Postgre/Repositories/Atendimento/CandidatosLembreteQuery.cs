using EasyStock.Application.Common;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Domain.Sales;
using EasyStock.Infra.Postgre.Data;

namespace EasyStock.Infra.Postgre.Repositories.Atendimento;

/// <summary>
/// Consultas do avaliador de lembretes (S43). Cross-tenant: o host liga o bypass de RLS e
/// <c>IgnoreQueryFilters</c> tira o filtro global de tenant.
/// </summary>
public sealed class CandidatosLembreteQuery(EasyStockDbContext db) : ICandidatosLembreteQuery
{
    private static readonly string[] StatusAgendados =
    [
        StatusPedidoMapper.AguardandoPagamento, StatusPedidoMapper.AguardandoAprovacaoBaba,
        StatusPedidoMapper.AprovadoBaba, StatusPedidoMapper.Aguardando, StatusPedidoMapper.Preparando,
        StatusPedidoMapper.Pronto, StatusPedidoMapper.SaiuParaEntrega,
    ];

    private static readonly string[] StatusComPreparoIniciado =
        [StatusPedidoMapper.Preparando, StatusPedidoMapper.Pronto, StatusPedidoMapper.SaiuParaEntrega];

    public async Task<IReadOnlyList<PedidoAgendadoLembrete>> ListarPedidosAgendadosAsync(CancellationToken ct = default)
    {
        var linhas = await (
            from p in db.Pedidos.IgnoreQueryFilters().AsNoTracking()
            where StatusAgendados.Contains(p.Status)
            let vaga = (
                from v in db.VagasOcupadas.IgnoreQueryFilters()
                join j in db.JanelasEntrega.IgnoreQueryFilters() on v.JanelaEntregaId equals j.Id
                join s in db.Storefronts.IgnoreQueryFilters() on j.StorefrontId equals s.Id
                where v.PedidoId == p.Id && v.LiberadoEm == null && s.EmpresaId == p.EmpresaId
                select new { v.DataEntrega, j.HoraInicio }).FirstOrDefault()
            where vaga != null || p.AgendadoParaEm != null
            let conversaId = db.AtendimentoConversas.IgnoreQueryFilters()
                .Where(c => c.EmpresaId == p.EmpresaId && c.PedidoEmAndamentoId == p.Id && c.Situacao != SituacaoConversa.Encerrada)
                .OrderBy(c => c.Id).Select(c => (Guid?)c.Id).FirstOrDefault()
            select new
            {
                p.EmpresaId, p.Id, p.ClienteNome, p.AgendadoParaEm, p.InicioPrevistoEm, Vaga = vaga, ConversaId = conversaId,
                PreparoIniciado = StatusComPreparoIniciado.Contains(p.Status),
            })
            .ToListAsync(ct);

        var empresas = linhas.Select(l => l.EmpresaId).Distinct().ToArray();
        var expedientes = await db.ExpedientesLoja.IgnoreQueryFilters().AsNoTracking()
            .Where(e => empresas.Contains(e.EmpresaId)).ToDictionaryAsync(e => e.EmpresaId, ct);
        return linhas.Select(l => new PedidoAgendadoLembrete(l.EmpresaId, l.Id, l.ClienteNome,
            l.Vaga is { } v ? HorarioBrasil.InstanteUtc(v.DataEntrega, v.HoraInicio) : l.AgendadoParaEm!.Value,
            l.InicioPrevistoEm, l.ConversaId, expedientes.GetValueOrDefault(l.EmpresaId), l.PreparoIniciado)).ToList();
    }

    // "Parado desde" = AlteradoEm: o pedido é carimbado ao entrar em AguardandoPagamento (checkout ou
    // desfazer pagamento), e não há coluna com o instante exato da transição.
    public async Task<IReadOnlyList<PedidoSemBaixa>> ListarPedidosSemBaixaAsync(DateTime paradoDesdeAntesDe, CancellationToken ct = default) =>
        await db.Pedidos.IgnoreQueryFilters()
            .Where(p => p.Status == StatusPedidoMapper.AguardandoPagamento && p.AlteradoEm < paradoDesdeAntesDe)
            .OrderBy(p => p.AlteradoEm)
            .Select(p => new PedidoSemBaixa(
                p.EmpresaId,
                p.Id,
                p.ClienteNome,
                db.AtendimentoConversas.IgnoreQueryFilters()
                    .Where(c => c.EmpresaId == p.EmpresaId && c.PedidoEmAndamentoId == p.Id && c.Situacao != SituacaoConversa.Encerrada)
                    .Select(c => (Guid?)c.Id)
                    .FirstOrDefault()))
            .ToListAsync(ct);

    /// <summary>
    /// #1622-4: até onde a conversa <see cref="SituacaoConversa.Automatica"/> com o cliente esperando ainda vira aviso. O turno
    /// do agente (ou a escalada com ele desligado) roda em memória e se perde num deploy; uma semana cobre fim de semana e
    /// feriado com a loja fechada sem acordar conversa esquecida há meses no dia em que esta regra entra.
    /// </summary>
    public static readonly TimeSpan AutomaticaEsperandoAte = TimeSpan.FromDays(7);

    // Quem falou por último segue UltimaPalavraConversa (#1550), o mesmo critério da inbox.
    public async Task<IReadOnlyList<ConversaSemResposta>> ListarConversasSemRespostaAsync(DateTime entradaAntesDe, CancellationToken ct = default)
    {
        var automaticaDesde = entradaAntesDe - AutomaticaEsperandoAte;
        var linhas = await (
            from c in db.AtendimentoConversas.IgnoreQueryFilters()
            // A automática entra pela coluna da última entrada (barata) antes da subconsulta da última palavra. Passada
            // a semana, só volta a que já tem aviso aberto: ele segue vigente até alguém responder, não se dá por resolvido.
            where c.Situacao == SituacaoConversa.Assumida
                || (c.Situacao == SituacaoConversa.Automatica
                    && (c.UltimaMensagemEntradaEm >= automaticaDesde
                        || db.Lembretes.IgnoreQueryFilters().Any(l => l.EmpresaId == c.EmpresaId && l.ConversaId == c.Id
                            && l.Tipo == TipoLembrete.ClienteSemResposta && l.Situacao == SituacaoLembrete.Aberto)))
            let ultima = db.AtendimentoMensagens.IgnoreQueryFilters()
                .Where(m => m.EmpresaId == c.EmpresaId && m.ConversaId == c.Id)
                .Where(UltimaPalavraConversa.Conta)
                .OrderByDescending(m => m.EnviadaEm)
                .ThenByDescending(m => m.Id)
                .Select(m => new { m.Id, m.Direcao, m.EnviadaEm })
                .FirstOrDefault()
            where ultima != null && ultima.Direcao == DirecaoMensagem.Entrada && ultima.EnviadaEm < entradaAntesDe
            // #1427: o SLA da loja vai junto; nulo quando a loja não gravou configuração (o avaliador usa o padrão).
            let sla = db.ConfiguracoesAtendimento.IgnoreQueryFilters()
                .Where(cfg => cfg.EmpresaId == c.EmpresaId)
                .Select(cfg => (int?)cfg.SlaRespostaMinutos)
                .FirstOrDefault()
            orderby ultima.EnviadaEm
            select new { c.EmpresaId, c.Id, MensagemId = ultima.Id, c.ContatoNome, c.AssumidaPorUsuarioId, ultima.EnviadaEm, Sla = sla })
            .ToListAsync(ct);

        var empresas = linhas.Select(l => l.EmpresaId).Distinct().ToArray();
        var expedientes = await db.ExpedientesLoja.IgnoreQueryFilters().AsNoTracking()
            .Where(e => empresas.Contains(e.EmpresaId)).ToDictionaryAsync(e => e.EmpresaId, ct);
        return linhas.Select(l => new ConversaSemResposta(
            l.EmpresaId, l.Id, l.MensagemId, l.ContatoNome, l.AssumidaPorUsuarioId, l.EnviadaEm, l.Sla,
            expedientes.GetValueOrDefault(l.EmpresaId))).ToList();
    }

    // #3683: uma consulta para todos os lembretes. Sempre casa a conversa pela empresa do lembrete; conversa de outra empresa
    // com o mesmo id não conta. Só dona e atendente retomam, com envio que saiu: Assistente,
    // mensagem automática (Sistema), envio que falhou ou pendente, programada e apagada não.
    // Encerrar só conclui depois de o lembrete vencer e a equipe ser avisada:
    // o Assistente e a rotina de vencidas também encerram, e de madrugada isso esconderia o lembrete da equipe.
    public async Task<IReadOnlyCollection<Guid>> ListarLembretesRetomadosAsync(
        IReadOnlyCollection<LembreteDeConversa> lembretes, CancellationToken ct = default)
    {
        if (lembretes.Count == 0) return [];
        var conversaIds = lembretes.Select(l => l.ConversaId).Distinct().ToArray();
        var empresaIds = lembretes.Select(l => l.EmpresaId).Distinct().ToArray();
        var conversas = await db.AtendimentoConversas.IgnoreQueryFilters().AsNoTracking()
            .Where(c => conversaIds.Contains(c.Id) && empresaIds.Contains(c.EmpresaId))
            .Select(c => new
            {
                c.EmpresaId, c.Id, Encerrada = c.Situacao == SituacaoConversa.Encerrada, c.EncerradaEm,
                UltimaHumana = db.AtendimentoMensagens.IgnoreQueryFilters()
                    .Where(m => m.EmpresaId == c.EmpresaId && m.ConversaId == c.Id && m.Direcao == DirecaoMensagem.Saida
                        && m.Status != StatusMensagem.Falhou && m.Status != StatusMensagem.Pendente
                        && !m.Programada && m.ApagadaEm == null
                        && (m.Autor == AutorMensagem.Dona || m.Autor == AutorMensagem.Atendente))
                    .Max(m => (DateTime?)m.EnviadaEm),
            })
            .ToDictionaryAsync(c => (c.EmpresaId, c.Id), ct);

        return lembretes
            .Where(l => !conversas.TryGetValue((l.EmpresaId, l.ConversaId), out var c)
                || (c.Encerrada && l.AvisadoEm is { } avisado && c.EncerradaEm > (avisado > l.VenceEm ? avisado : l.VenceEm)) || c.UltimaHumana > l.CriadoEm)
            .Select(l => l.LembreteId)
            .ToList();
    }
}
