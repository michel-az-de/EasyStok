using System.Text.Json;
using EasyStock.Application.Ports.Output.Atendimento;
using EasyStock.Application.Ports.Output.Notifications;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Services.Notifications;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Entities.Storefront;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Domain.Enums.Notifications;
using Microsoft.Extensions.Options;
using EasyStock.Domain.ValueObjects;

namespace EasyStock.Application.UseCases.Atendimento.Lembretes;

public sealed record ResultadoAvaliacaoLembretes(int Criados, int Resolvidos, int Avisados, int AvisosResolvidos = 0);

/// <summary>
/// Avaliador dos lembretes da dona (S43), uma rodada por minuto (cross-tenant: o host liga o bypass
/// de RLS e segura o advisory lock, então só um processo avalia por vez).
///
/// <list type="number">
///   <item>Cria os automáticos a partir das consultas, uma vez por fato <c>(Tipo, Referencia)</c>
///   (o índice único no banco é a segunda trava).</item>
///   <item>Resolve sozinho o automático aberto cujo fato saiu da consulta: o pagamento baixou, a
///   dona (ou o agente) respondeu ou a conversa foi encerrada. Devolvida ao agente, a conversa só sai quando ele
///   responde: o turno roda em memória e pode se perder (#1622-4). O de loja fechada (#3683) só sai com resposta de
///   dona ou atendente depois dele; encerrar a conversa não o conclui.</item>
///   <item>Avisa os vencidos e ainda não avisados (o automático vence na hora; o manual, no horário
///   escolhido): evento <see cref="TipoEventoNotificacao.LembreteVencido"/> no outbox (Web Push,
///   ADR-0030) no mesmo commit do carimbo, e SSE <see cref="EventoSse"/> depois do commit.</item>
/// </list>
/// Nada sai para o cliente.
/// </summary>
public sealed class AvaliarLembretesUseCase(
    ILembreteRepository repository,
    ICandidatosLembreteQuery candidatos,
    INotificadorService notificador,
    IOperacaoEventPublisher publisher,
    IUnitOfWork unitOfWork,
    TimeProvider relogio,
    IOptions<PrazosOptions> prazos,
    INotificacaoRepository avisos,
    IEventoNotificacaoRepository eventos,
    IAudienciaUsuarios audiencia)
{
    public static readonly TimeSpan PagamentoSemBaixaApos = TimeSpan.FromMinutes(15);
    /// <summary>
    /// Padrão do limite de cliente sem resposta quando a loja não gravou configuração; a fonte é
    /// <see cref="PrazosOptions.ClienteSemRespostaMin"/> (N11). Com configuração, vale o SLA da loja (#1427).
    /// </summary>
    public static readonly TimeSpan SemRespostaApos = TimeSpan.FromMinutes(10);
    /// <summary>
    /// Por quanto tempo o início previsto do preparo ainda é notícia (#1550). Depois disso o marco sai de
    /// vigência: pedido antigo com início no passado não gera aviso quando o avaliador liga.
    /// </summary>
    public static readonly TimeSpan InicioPrevistoValePor = TimeSpan.FromHours(24);
    public const string EventoSse = "lembrete.vencido";
    public const int AvisosPorRodada = 100;
    /// <summary>#3739: intervalo entre avisos do cliente sem resposta, contado em minutos de loja aberta.</summary>
    public const int IntervaloAvisoMinutos = 15;
    /// <summary>#3739: avisos por lembrete. O último também vai a quem administra a empresa.</summary>
    public const int AvisosMaximos = 3;

    public async Task<ResultadoAvaliacaoLembretes> ExecuteAsync(CancellationToken ct = default)
    {
        var agora = relogio.GetUtcNow().UtcDateTime;
        var vigentes = new HashSet<(Guid EmpresaId, TipoLembrete Tipo, string Referencia)>();
        var criados = 0;

        // #1564: cada bloco junta os fatos que já venceram e pergunta ao banco uma vez só quais já têm lembrete.
        var agendados = new List<(PedidoAgendadoLembrete Pedido, string Referencia, string Texto)>();
        foreach (var pedido in await candidatos.ListarPedidosAgendadosAsync(ct))
        {
            var expediente = pedido.Expediente ?? ExpedienteLoja.CriarPadrao(pedido.EmpresaId);
            if (expediente.EmpresaId != pedido.EmpresaId) continue;
            var diaEntrega = HorarioBrasil.DataOperacional(pedido.EntregaEm);
            var vespera = diaEntrega.AddDays(-1);
            var turno = expediente.Horarios.FirstOrDefault(h => h.DiaDaSemana == (int)vespera.DayOfWeek);
            var quem = string.IsNullOrWhiteSpace(pedido.ClienteNome) ? "Pedido agendado" : $"Pedido de {pedido.ClienteNome.Trim()}";
            // #1550: passada a véspera, "entrega amanhã" é falso. O marco sai de vigência e o aviso aberto
            // fecha sozinho; não renasce porque só nasce na própria véspera e a referência já existe.
            var hoje = HorarioBrasil.DataOperacional(agora);
            if (turno is not null && hoje <= vespera)
                MarcarAgendado(pedido, $"vespera:{diaEntrega:yyyyMMdd}",
                    $"{quem}: entrega amanhã, {HorarioBrasil.ConverterParaBrasilia(pedido.EntregaEm):dd/MM 'às' HH:mm}.",
                    agora >= HorarioBrasil.InstanteUtc(vespera, turno.Abre) && hoje == vespera,
                    vigentes, agendados);
            // #1550: o início previsto é aviso para quem ainda não começou. Com o preparo iniciado, ou com o
            // início velho demais para ser notícia, o marco sai de vigência e o aviso aberto fecha sozinho.
            if (pedido.InicioPrevistoEm is { } inicio && !pedido.PreparoIniciado && agora - inicio <= InicioPrevistoValePor)
                MarcarAgendado(pedido, $"inicio:{inicio:yyyyMMddHHmmss}",
                    $"{quem}: início previsto do preparo em {HorarioBrasil.ConverterParaBrasilia(inicio):dd/MM 'às' HH:mm}.",
                    agora >= inicio, vigentes, agendados);
        }
        var agendadosExistentes = await ExistentesAsync(
            TipoLembrete.PedidoAgendado, agendados.Select(a => (a.Pedido.EmpresaId, a.Referencia)), ct);
        foreach (var (pedido, referencia, texto) in agendados)
        {
            if (!agendadosExistentes.Add((pedido.EmpresaId, referencia))) continue;
            await repository.AddAsync(Lembrete.Automatico(pedido.EmpresaId, TipoLembrete.PedidoAgendado, referencia,
                texto.Length > Lembrete.TextoTamanhoMaximo ? texto[..Lembrete.TextoTamanhoMaximo] : texto,
                agora, conversaId: pedido.ConversaId, pedidoId: pedido.PedidoId), ct);
            criados++;
        }

        var semBaixa = await candidatos.ListarPedidosSemBaixaAsync(agora - PagamentoSemBaixaApos, ct);
        var semBaixaExistentes = await ExistentesAsync(
            TipoLembrete.PagamentoSemBaixa, semBaixa.Select(p => (p.EmpresaId, p.PedidoId.ToString())), ct);
        foreach (var pedido in semBaixa)
        {
            var referencia = pedido.PedidoId.ToString();
            vigentes.Add((pedido.EmpresaId, TipoLembrete.PagamentoSemBaixa, referencia));
            if (!semBaixaExistentes.Add((pedido.EmpresaId, referencia))) continue;

            var quem = string.IsNullOrWhiteSpace(pedido.ClienteNome) ? "Um pedido" : $"O pedido de {pedido.ClienteNome.Trim()}";
            await repository.AddAsync(Lembrete.Automatico(pedido.EmpresaId, TipoLembrete.PagamentoSemBaixa, referencia,
                $"{quem} está há {PagamentoSemBaixaApos.TotalMinutes:0} min aguardando pagamento sem baixa.", agora,
                conversaId: pedido.ConversaId, pedidoId: pedido.PedidoId), ct);
            criados++;
        }

        // #1427: o prazo é da loja. A consulta traz desde o menor SLA possível e o corte fino é aqui, por loja.
        var padrao = prazos.Value.ClienteSemResposta;
        var slaPorEmpresa = new Dictionary<Guid, TimeSpan>();
        var aguardandoPrazo = new HashSet<Guid>();
        var menorPrazo = TimeSpan.FromMinutes(Math.Min(ConfiguracaoAtendimento.SlaRespostaMinimoMinutos, padrao.TotalMinutes));
        var semResposta = new List<(ConversaSemResposta Conversa, string Referencia, TimeSpan Sla)>();
        var nomePorConversa = new Dictionary<Guid, string?>();
        var entradaPorConversa = new Dictionary<Guid, DateTime>();
        // #3739: a repetição conta no mesmo expediente do 1º aviso (o cadastrado, ou o padrão sem cadastro).
        var expedientePorConversa = new Dictionary<Guid, ExpedienteLoja>();
        foreach (var conversa in await candidatos.ListarConversasSemRespostaAsync(agora - menorPrazo, ct))
        {
            nomePorConversa[conversa.ConversaId] = conversa.ContatoNome;
            if (conversa.EntradaEm is { } desde) entradaPorConversa[conversa.ConversaId] = desde;
            var semRespostaApos = SlaDa(conversa, padrao);
            var expediente = conversa.Expediente ?? ExpedienteLoja.CriarPadrao(conversa.EmpresaId);
            if (expediente.EmpresaId != conversa.EmpresaId) continue;
            expedientePorConversa[conversa.ConversaId] = expediente;
            var referencia = conversa.MensagemEntradaId.ToString();
            vigentes.Add((conversa.EmpresaId, TipoLembrete.ClienteSemResposta, referencia));
            if (conversa.EntradaEm is { } entrada &&
                expediente.MinutosAbertosEntre(entrada, agora, semRespostaApos.TotalMinutes) <= semRespostaApos.TotalMinutes)
            {
                aguardandoPrazo.Add(conversa.ConversaId);
                continue;
            }
            slaPorEmpresa[conversa.EmpresaId] = semRespostaApos;
            semResposta.Add((conversa, referencia, semRespostaApos));
        }
        var semRespostaExistentes = await ExistentesAsync(
            TipoLembrete.ClienteSemResposta, semResposta.Select(s => (s.Conversa.EmpresaId, s.Referencia)), ct);
        foreach (var (conversa, referencia, semRespostaApos) in semResposta)
        {
            if (!semRespostaExistentes.Add((conversa.EmpresaId, referencia))) continue;

            var quem = string.IsNullOrWhiteSpace(conversa.ContatoNome) ? "Um cliente" : conversa.ContatoNome.Trim();
            await repository.AddAsync(Lembrete.Automatico(conversa.EmpresaId, TipoLembrete.ClienteSemResposta, referencia,
                $"{quem} está há {semRespostaApos.TotalMinutes:0} min sem resposta.", agora,
                paraUsuarioId: conversa.AssumidaPorUsuarioId, conversaId: conversa.ConversaId), ct);
            criados++;
        }

        var resolvidos = 0;
        var abertos = await repository.ListarAutomaticosAbertosAsync(ct);
        var retomados = await RetomadosAsync(abertos, ct);
        foreach (var aberto in abertos)
        {
            // #3683: o lembrete de loja fechada não tem fato vigente numa consulta; sai quando a equipe retoma a conversa.
            if (aberto.Tipo == TipoLembrete.LojaFechadaRetomar)
            {
                if (!retomados.Contains(aberto.Id)) continue;
                aberto.Concluir(agora);
                resolvidos++;
                continue;
            }
            // Só resolve os tipos que ele mesmo cria. O de integração (F16, #1246) é do vigia.
            if (aberto.Tipo is not (TipoLembrete.PagamentoSemBaixa or TipoLembrete.ClienteSemResposta or TipoLembrete.PedidoAgendado)) continue;
            if (aberto.Referencia is { } r && vigentes.Contains((aberto.EmpresaId, aberto.Tipo, r))) continue;
            aberto.Concluir(agora);
            resolvidos++;
        }

        if (criados + resolvidos > 0)
            await unitOfWork.CommitAsync();

        var repeticoes = await PlanejarRepeticoesAsync(abertos, agora, expedientePorConversa, ct);
        var avisados = await AvisarVencidosAsync(agora, slaPorEmpresa, aguardandoPrazo, nomePorConversa, entradaPorConversa,
            repeticoes, ct);
        // #2303: o sino não guarda "cliente sem resposta" de conversa já atendida. Cross-tenant, como a rodada.
        var avisosResolvidos = await avisos.ResolverAvisosDeClienteAtendidoAsync(null, ct);
        return new ResultadoAvaliacaoLembretes(criados, resolvidos, avisados, avisosResolvidos);
    }

    /// <summary>Os lembretes de loja fechada abertos cuja conversa a equipe já retomou, em uma consulta.</summary>
    private async Task<IReadOnlySet<Guid>> RetomadosAsync(IReadOnlyList<Lembrete> abertos, CancellationToken ct)
    {
        var alvos = abertos
            .Where(l => l.Tipo == TipoLembrete.LojaFechadaRetomar && l.ConversaId is not null)
            .Select(l => new LembreteDeConversa(l.EmpresaId, l.Id, l.ConversaId!.Value, l.CriadoEm))
            .ToList();
        return alvos.Count == 0 ? new HashSet<Guid>() : [.. await candidatos.ListarLembretesRetomadosAsync(alvos, ct)];
    }

    private static TimeSpan SlaDa(ConversaSemResposta conversa, TimeSpan padrao) =>
        conversa.SlaRespostaMinutos is { } minutos and > 0 ? TimeSpan.FromMinutes(minutos) : padrao;

    private static void MarcarAgendado(PedidoAgendadoLembrete pedido, string marco, string texto, bool venceu,
        HashSet<(Guid EmpresaId, TipoLembrete Tipo, string Referencia)> vigentes,
        List<(PedidoAgendadoLembrete Pedido, string Referencia, string Texto)> vencidos)
    {
        // O instante faz parte do marco: reagendar encerra o aviso anterior e permite lembrar a nova data.
        var referencia = $"{pedido.PedidoId}:{marco}";
        vigentes.Add((pedido.EmpresaId, TipoLembrete.PedidoAgendado, referencia));
        if (venceu) vencidos.Add((pedido, referencia, texto));
    }

    /// <summary>
    /// Os fatos que já têm lembrete, em uma consulta. Quem chama acrescenta o que cria, e o mesmo fato
    /// repetido na rodada não nasce duas vezes.
    /// </summary>
    private async Task<HashSet<(Guid EmpresaId, string Referencia)>> ExistentesAsync(
        TipoLembrete tipo, IEnumerable<(Guid EmpresaId, string Referencia)> fatos, CancellationToken ct)
    {
        var distintos = fatos.Distinct().ToList();
        return distintos.Count == 0 ? [] : [.. await repository.ListarAutomaticosExistentesAsync(tipo, distintos, ct)];
    }

    // `slaPorEmpresa`: o SLA aplicado nesta rodada, para o PrazoEstourado dizer o mesmo prazo que criou o lembrete.
    private async Task<int> AvisarVencidosAsync(DateTime agora, IReadOnlyDictionary<Guid, TimeSpan> slaPorEmpresa,
        IReadOnlySet<Guid> aguardandoPrazo, IReadOnlyDictionary<Guid, string?> nomePorConversa,
        IReadOnlyDictionary<Guid, DateTime> entradaPorConversa, IReadOnlyList<(Lembrete Lembrete, int Numero)> repeticoes,
        CancellationToken ct)
    {
        var vencidos = (await repository.ListarVencidosSemAvisoAsync(agora, AvisosPorRodada, ct))
            .Where(l => l.Tipo != TipoLembrete.ClienteSemResposta || l.ConversaId is not { } c || !aguardandoPrazo.Contains(c))
            .ToList();
        if (vencidos.Count == 0 && repeticoes.Count == 0) return 0;

        foreach (var lembrete in vencidos)
        {
            await notificador.EnfileirarEventoAsync(TipoEventoNotificacao.LembreteVencido, lembrete.EmpresaId,
                PayloadAviso(lembrete), lembrete.Id, ct);
            // N11: o cliente sem resposta também chega por e-mail e WhatsApp. Pagamento sem baixa e lembrete manual
            // ficam só no Push. Sem atendente, o destino é a audiência da rotina (gestores).
            if (lembrete is { Tipo: TipoLembrete.ClienteSemResposta, CriadoPorUsuarioId: null })
            {
                // #1765-8: o e-mail diz de quem é e sai uma vez por conversa (a chave é a conversa; o CorrelationId
                // continua o lembrete, único por empresa).
                var sla = slaPorEmpresa.GetValueOrDefault(lembrete.EmpresaId, prazos.Value.ClienteSemResposta);
                var cliente = lembrete.ConversaId is { } conversaId ? nomePorConversa.GetValueOrDefault(conversaId) : null;
                // #2302: o atraso é a espera medida agora; sem a entrada da conversa, o SLA é o piso verdadeiro.
                var espera = lembrete.ConversaId is { } conversa && entradaPorConversa.TryGetValue(conversa, out var entrada)
                    && agora - entrada > sla ? agora - entrada : sla;
                await PrazoEstouradoEvento.EnfileirarAsync(notificador, prazos.Value, TipoPrazo.ClienteSemResposta,
                    lembrete.EmpresaId, lembrete.Id, CodigoCurto.De(lembrete.ConversaId ?? lembrete.Id),
                    PrazoEstouradoEvento.Duracao(sla), PrazoEstouradoEvento.Duracao(espera), lembrete.ParaUsuarioId, ct,
                    cliente, fatoId: lembrete.ConversaId);
            }
            lembrete.MarcarAvisado(agora);
        }

        foreach (var (lembrete, numero) in repeticoes)
            await EnfileirarRepeticaoAsync(lembrete, numero, ct);

        await unitOfWork.CommitAsync();

        foreach (var lembrete in vencidos.Concat(repeticoes.Select(r => r.Lembrete)))
            await publisher.PublicarAsync(EventoSse, lembrete.EmpresaId, new
            {
                id = lembrete.Id,
                tipo = lembrete.Tipo,
                texto = lembrete.Texto,
                paraUsuarioId = lembrete.ParaUsuarioId,
                conversaId = lembrete.ConversaId,
                pedidoId = lembrete.PedidoId,
            }, ct);

        return vencidos.Count + repeticoes.Count;
    }

    /// <summary>
    /// #3739: quem repete o aviso do cliente sem resposta. Só o lembrete aberto cuja conversa segue sem resposta
    /// (<paramref name="expedientePorConversa"/>). O próximo aviso vem 15 min de loja aberta depois do último (o
    /// carimbo do 1º, ou o marcador <c>:2</c> no outbox), no máximo <see cref="AvisosPorRodada"/> por rodada. Os
    /// marcadores dos candidatos saem em uma consulta só; o marcador de cada número é a trava contra reentrega.
    /// </summary>
    private async Task<List<(Lembrete Lembrete, int Numero)>> PlanejarRepeticoesAsync(
        IReadOnlyList<Lembrete> abertos, DateTime agora, IReadOnlyDictionary<Guid, ExpedienteLoja> expedientePorConversa,
        CancellationToken ct)
    {
        // O último aviso nunca é anterior ao carimbo: se o carimbo não completou 15 min, nenhuma repetição cabe.
        var candidatos = new List<(Lembrete Lembrete, ExpedienteLoja Expediente, DateTime Primeiro)>();
        foreach (var lembrete in abertos)
        {
            if (!lembrete.EstaAberto || lembrete.Tipo != TipoLembrete.ClienteSemResposta) continue;
            if (lembrete.AvisadoEm is not { } primeiro || lembrete.ConversaId is not { } conversaId) continue;
            if (!expedientePorConversa.TryGetValue(conversaId, out var expediente)) continue;
            if (expediente.MinutosAbertosEntre(primeiro, agora) < IntervaloAvisoMinutos) continue;
            candidatos.Add((lembrete, expediente, primeiro));
        }
        if (candidatos.Count == 0) return [];

        var chaves = candidatos
            .SelectMany(c => new[] { (c.Lembrete.EmpresaId, Marcador(c.Lembrete.Id, 2)), (c.Lembrete.EmpresaId, Marcador(c.Lembrete.Id, 3)) })
            .ToList();
        var ocorridos = (await eventos.ListarOcorridosPorCorrelacaoAsync(chaves, ct))
            .ToDictionary(o => (o.EmpresaId, o.CorrelationId), o => o.OcorridoEm);

        var repeticoes = new List<(Lembrete Lembrete, int Numero)>();
        foreach (var (lembrete, expediente, primeiro) in candidatos)
        {
            if (repeticoes.Count >= AvisosPorRodada) break;
            var marcadorDois = (lembrete.EmpresaId, Marcador(lembrete.Id, 2));
            if (ocorridos.ContainsKey((lembrete.EmpresaId, Marcador(lembrete.Id, 3)))) continue;

            var terceiro = ocorridos.ContainsKey(marcadorDois);
            var ultimo = ocorridos.TryGetValue(marcadorDois, out var segundo) ? segundo : primeiro;
            if (expediente.MinutosAbertosEntre(ultimo, agora) >= IntervaloAvisoMinutos)
                repeticoes.Add((lembrete, terceiro ? 3 : 2));
        }
        return repeticoes;
    }

    /// <summary>
    /// Enfileira o aviso de número <paramref name="numero"/>. O marcador da equipe garante uma vez por número; no 3º,
    /// cada administrador da empresa recebe o seu (Push só para ele, sem marcador: o do número já é a trava).
    /// </summary>
    private async Task EnfileirarRepeticaoAsync(Lembrete lembrete, int numero, CancellationToken ct)
    {
        await notificador.EnfileirarEventoAsync(TipoEventoNotificacao.LembreteVencido, lembrete.EmpresaId,
            PayloadAviso(lembrete), lembrete.Id, ct, Marcador(lembrete.Id, numero));
        if (numero < AvisosMaximos) return;

        foreach (var admin in await audiencia.ListarDaEmpresaAsync(lembrete.EmpresaId, [NivelAcesso.Admin], ct))
            await notificador.EnfileirarEventoAsync(TipoEventoNotificacao.LembreteVencido, lembrete.EmpresaId,
                JsonSerializer.Serialize(new { usuarioId = admin.Id, lembreteId = lembrete.Id, tipo = lembrete.Tipo.ToString(), texto = lembrete.Texto }),
                lembrete.Id, ct);
    }

    // Com destinatário, o Push vai só para ele; sem, para todas as inscrições da empresa.
    private static string PayloadAviso(Lembrete lembrete) => lembrete.ParaUsuarioId is { } usuarioId
        ? JsonSerializer.Serialize(new { usuarioId, lembreteId = lembrete.Id, tipo = lembrete.Tipo.ToString(), texto = lembrete.Texto })
        : JsonSerializer.Serialize(new { lembreteId = lembrete.Id, tipo = lembrete.Tipo.ToString(), texto = lembrete.Texto });

    private static string Marcador(Guid lembreteId, int numero) => $"lembrete:{lembreteId:N}:{numero}";
}
