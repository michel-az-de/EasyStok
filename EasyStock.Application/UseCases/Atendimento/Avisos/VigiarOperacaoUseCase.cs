using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using EasyStock.Application.Ports.Output.Notifications;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Services.Atendimento;
using EasyStock.Application.Services.Notifications;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.ValueObjects;
using Microsoft.Extensions.Options;

namespace EasyStock.Application.UseCases.Atendimento.Avisos;

/// <summary>O que uma rodada da vigia enfileirou numa empresa.</summary>
public sealed record ResultadoVigiaOperacao(
    int ProntosSemEntregador, int EncomendasProximas, int EncomendasSemConfirmacao, int ResumosEstoque, int CadastrosComProblema = 0,
    int PedidosParados = 0, int CaixaSemAbertura = 0)
{
    public int Total => ProntosSemEntregador + EncomendasProximas + EncomendasSemConfirmacao + ResumosEstoque + CadastrosComProblema +
                        PedidosParados + CaixaSemAbertura;
}

/// <summary>
/// Vigia da operação (#2096), uma rodada por empresa com o tenant ligado (o <c>VigiaOperacaoJob</c> chama a cada minuto).
/// Olha o que nenhum fato do sistema avisa sozinho: pedido pronto parado sem entregador, encomenda chegando, encomenda sem
/// confirmação do cliente e, uma vez por dia, o freezer (perto de vencer e lote parado sem baixa), o pedido parado desde
/// ontem ou antes (#4048) e o caixa sem abertura (#4049). Cada aviso sai uma vez:
/// a chave de correlação do evento é a trava, consultada antes de enfileirar. Tempo zero na tela Avisos desliga a leitura.
/// </summary>
public sealed class VigiarOperacaoUseCase(
    IConfiguracaoAtendimentoRepository configuracoes,
    IVigiaOperacaoQuery consultas,
    IEventoNotificacaoRepository eventos,
    INotificadorService notificador,
    INotificacaoRepository notificacoes,
    IUnitOfWork unitOfWork,
    IOptions<PrazosOptions> prazos,
    ILogger<VigiarOperacaoUseCase> logger)
{
    /// <summary>Hora de Brasília a partir da qual sai o resumo do freezer do dia.</summary>
    public const int HoraResumoEstoque = 8;

    /// <summary>#4048 e #4049: os avisos do dia só saem de Brasília [8h, 20h); a rotina do alerta não tem janela.</summary>
    public const int HoraInicioDosAvisosDoDia = 8;
    public const int HoraFimDosAvisosDoDia = 20;

    public const int MaximoPorLeitura = 50;

    /// <summary>Pedido pronto há mais que isto não vira aviso: é resto parado, não entrega esperando agora.</summary>
    public static readonly TimeSpan JanelaDoPronto = TimeSpan.FromHours(24);
    public const int ItensNoResumo = 8;

    private const string SemNome = "Cliente";

    // Otimização de uma instância: depois de olhar o freezer no dia, não consulta de novo. A trava de verdade é a correlação.
    private static readonly ConcurrentDictionary<Guid, DateOnly> FreezerOlhadoEm = new();

    public async Task<ResultadoVigiaOperacao> ExecuteAsync(Guid empresaId, DateTime agoraUtc, CancellationToken ct = default)
    {
        UseCaseGuards.EnsureEmpresaId(empresaId);
        var opcoes = prazos.Value;
        if (!opcoes.Habilitado) return new ResultadoVigiaOperacao(0, 0, 0, 0);

        var avisos = (await configuracoes.GetOrDefaultAsync(empresaId)).Avisos;
        var prontos = await ProntosSemEntregadorAsync(empresaId, agoraUtc, avisos, opcoes, ct);
        var (proximas, semConfirmacao) = await EncomendasAsync(empresaId, agoraUtc, avisos, opcoes, ct);
        var estoque = await FreezerAsync(empresaId, agoraUtc, avisos, opcoes, ct);
        var cadastros = await CadastrosComProblemaAsync(empresaId, agoraUtc, avisos, opcoes, ct);

        var resultado = new ResultadoVigiaOperacao(prontos, proximas, semConfirmacao, estoque, cadastros);
        if (resultado.Total > 0)
        {
            await unitOfWork.CommitAsync();
            // Só depois do commit: uma falha ao gravar não perde o resumo do freezer do dia.
            if (estoque > 0) FreezerOlhadoEm[empresaId] = DateOnly.FromDateTime(HorarioBrasil.ConverterParaBrasilia(agoraUtc));
            Registrar(empresaId, resultado);
        }

        // Depois do commit de propósito: uma falha nos avisos do dia sobe para o job sem descartar os de cima.
        var parados = await PedidosParadosAsync(empresaId, agoraUtc, avisos, opcoes, ct);
        var caixa = await CaixaSemAberturaAsync(empresaId, agoraUtc, avisos, opcoes, ct);
        if (parados + caixa > 0)
        {
            await unitOfWork.CommitAsync();
            resultado = resultado with { PedidosParados = parados, CaixaSemAbertura = caixa };
            Registrar(empresaId, resultado);
        }

        return resultado;
    }

    private void Registrar(Guid empresaId, ResultadoVigiaOperacao r) =>
        logger.LogInformation(
            "Vigia da operação empresa={EmpresaId}: prontos={Prontos} encomendas={Proximas} semConfirmacao={SemConfirmacao} estoque={Estoque} cadastros={Cadastros} parados={Parados} caixa={Caixa}",
            empresaId, r.ProntosSemEntregador, r.EncomendasProximas, r.EncomendasSemConfirmacao, r.ResumosEstoque,
            r.CadastrosComProblema, r.PedidosParados, r.CaixaSemAbertura);

    private async Task<int> ProntosSemEntregadorAsync(
        Guid empresaId, DateTime agora, AvisosOperacao avisos, PrazosOptions opcoes, CancellationToken ct)
    {
        if (avisos.ProntoSemEntregadorMinutos <= 0) return 0;

        var limite = TimeSpan.FromMinutes(avisos.ProntoSemEntregadorMinutos);
        var pedidos = await consultas.ListarProntosSemEntregadorAsync(
            empresaId, agora - JanelaDoPronto, agora - limite, MaximoPorLeitura, ct);
        var enfileirados = 0;
        foreach (var pedido in pedidos)
        {
            var correlacao = PrazoEstouradoEvento.CorrelationId(TipoPrazo.ProntoSemEntregador, pedido.PedidoId);
            if (await eventos.ExisteCorrelacaoAsync(empresaId, correlacao, ct)) continue;

            if (await PrazoEstouradoEvento.EnfileirarAsync(notificador, opcoes, TipoPrazo.ProntoSemEntregador,
                    empresaId, pedido.PedidoId, CodigoCurto.De(pedido.PedidoId),
                    PrazoEstouradoEvento.InstanteTexto(pedido.ProntoDesde + limite),
                    PrazoEstouradoEvento.Duracao(agora - pedido.ProntoDesde), usuarioId: null, ct,
                    cliente: NomesDeContato.PrimeiroNome(pedido.ClienteNome)))
                enfileirados++;
        }

        return enfileirados;
    }

    private async Task<(int Proximas, int SemConfirmacao)> EncomendasAsync(
        Guid empresaId, DateTime agora, AvisosOperacao avisos, PrazosOptions opcoes, CancellationToken ct)
    {
        var horas = Math.Max(avisos.EncomendaProximaHoras, avisos.EncomendaSemConfirmacaoHoras);
        if (horas <= 0) return (0, 0);

        var encomendas = await consultas.ListarEncomendasAsync(empresaId, agora, agora.AddHours(horas), MaximoPorLeitura, ct);
        int proximas = 0, semConfirmacao = 0;
        foreach (var e in encomendas.Where(EhEncomenda))
        {
            var nome = NomesDeContato.PrimeiroNome(e.ClienteNome, SemNome);
            var quando = Quando(e.AgendadoParaEm);
            var sufixo = e.AgendadoParaEm.ToString("yyMMddHHmm", CultureInfo.InvariantCulture);

            if (avisos.EncomendaProximaHoras > 0 && e.AgendadoParaEm <= agora.AddHours(avisos.EncomendaProximaHoras)
                && await AlertaOperacaoEvento.EnfileirarAsync(notificador, eventos, opcoes,
                    CodigosAviso.EncomendaProxima, empresaId, e.PedidoId,
                    titulo: "Encomenda chegando",
                    resumoCurto: $"{nome}: encomenda {quando}",
                    texto: $"A encomenda de {nome} ({CodigoCurto.De(e.PedidoId)}) está marcada para {quando}. " +
                           (e.ConfirmadoPeloClienteEm is null ? "O cliente ainda não confirmou." : "O cliente já confirmou."),
                    ct, sufixo))
                proximas++;

            if (avisos.EncomendaSemConfirmacaoHoras > 0 && e.ConfirmadoPeloClienteEm is null
                && e.AgendadoParaEm <= agora.AddHours(avisos.EncomendaSemConfirmacaoHoras)
                && await AlertaOperacaoEvento.EnfileirarAsync(notificador, eventos, opcoes,
                    CodigosAviso.EncomendaSemConfirmacao, empresaId, e.PedidoId,
                    titulo: "Encomenda sem confirmação",
                    resumoCurto: $"{nome}: confirmar a encomenda {quando}",
                    texto: $"A encomenda de {nome} ({CodigoCurto.De(e.PedidoId)}) para {quando} ainda não foi confirmada " +
                           "pelo cliente. Fale com o cliente e marque 'Cliente confirmou' no pedido.",
                    ct, sufixo))
                semConfirmacao++;
        }

        return (proximas, semConfirmacao);
    }

    private async Task<int> FreezerAsync(
        Guid empresaId, DateTime agora, AvisosOperacao avisos, PrazosOptions opcoes, CancellationToken ct)
    {
        if (!avisos.Ligado(CodigosAviso.EstoqueParaConferir)) return 0;
        var local = HorarioBrasil.ConverterParaBrasilia(agora);
        if (local.Hour < HoraResumoEstoque) return 0;
        var dia = DateOnly.FromDateTime(local);
        if (FreezerOlhadoEm.TryGetValue(empresaId, out var olhado) && olhado == dia) return 0;

        var sufixo = dia.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        var correlacao = AlertaOperacaoEvento.CorrelationId(CodigosAviso.EstoqueParaConferir, empresaId, sufixo);
        if (await eventos.ExisteCorrelacaoAsync(empresaId, correlacao, ct))
        {
            FreezerOlhadoEm[empresaId] = dia;
            return 0;
        }

        DateTime? venceAte = avisos.EstoqueVencendoDias > 0 ? agora.AddDays(avisos.EstoqueVencendoDias) : null;
        DateTime? produzidoAte = avisos.EstoqueParadoDias > 0 ? agora.AddDays(-avisos.EstoqueParadoDias) : null;
        var itens = await consultas.ListarFreezerParaConferirAsync(empresaId, venceAte, produzidoAte, MaximoPorLeitura, ct);
        if (itens.Count == 0)
        {
            FreezerOlhadoEm[empresaId] = dia;
            return 0;
        }

        var vencendo = itens.Count(i => venceAte is { } v && i.ExpiraEm is { } e && e <= v);
        var parados = itens.Count - vencendo;
        var resumo = (vencendo, parados) switch
        {
            ( > 0, > 0) => $"{Itens(vencendo)} perto de vencer e {Itens(parados)} para conferir no freezer",
            ( > 0, _) => $"{Itens(vencendo)} perto de vencer",
            _ => $"{Itens(parados)} para conferir no freezer",
        };

        return await AlertaOperacaoEvento.EnfileirarAsync(notificador, eventos, opcoes,
            CodigosAviso.EstoqueParaConferir, empresaId, empresaId,
            titulo: "Estoque para conferir", resumoCurto: resumo, texto: TextoFreezer(itens, venceAte, agora),
            ct, sufixo)
            ? 1
            : 0;
    }

    private async Task<int> PedidosParadosAsync(
        Guid empresaId, DateTime agora, AvisosOperacao avisos, PrazosOptions opcoes, CancellationToken ct)
    {
        var sufixo = await SufixoDoAvisoDoDiaAsync(CodigosAviso.PedidoParado, empresaId, agora, avisos, ct);
        if (sufixo is null) return 0;

        var inicioDeHoje = HorarioBrasil.InicioRealDoDiaUtc(HorarioBrasil.DataOperacional(agora));
        var parados = await consultas.ContarPedidosParadosAsync(empresaId, inicioDeHoje, ct);
        if (parados is not { Total: > 0, MaisAntigoDesdeUtc: { } maisAntigo }) return 0;

        var desde = Dia(maisAntigo);
        var texto = parados.Total == 1
            ? $"1 pedido confirmado e sem horário está na mesma etapa desde {desde}. Confira em Pedidos."
            : $"{parados.Total} pedidos confirmados e sem horário estão na mesma etapa desde ontem ou antes. " +
              $"O mais antigo está parado desde {desde}. Confira em Pedidos.";

        return await AlertaOperacaoEvento.EnfileirarAsync(notificador, eventos, opcoes,
            CodigosAviso.PedidoParado, empresaId, empresaId,
            titulo: "Pedido confirmado parado",
            resumoCurto: $"{(parados.Total == 1 ? "1 pedido parado" : $"{parados.Total} pedidos parados")} desde {desde}",
            texto: texto, ct, sufixo)
            ? 1
            : 0;
    }

    private async Task<int> CaixaSemAberturaAsync(
        Guid empresaId, DateTime agora, AvisosOperacao avisos, PrazosOptions opcoes, CancellationToken ct)
    {
        var caixa = await consultas.ObterSituacaoDoCaixaAsync(empresaId, ct);
        if (caixa.SessaoAberta)
        {
            // Feito aqui, e não no botão de abrir: o caixa também abre sozinho no pagamento, e o aviso pode nascer depois.
            // Sem janela nem interruptor: o sino não deve cobrar um caixa que já abriu.
            await notificacoes.MarcarAvisosDaOperacaoComoLidosAsync(empresaId, CodigosAviso.CaixaSemAbertura, ct);
            return 0;
        }

        var sufixo = await SufixoDoAvisoDoDiaAsync(CodigosAviso.CaixaSemAbertura, empresaId, agora, avisos, ct);
        if (sufixo is null) return 0;

        // Ontem ainda não conta: o caixa do dia pode não ter sido aberto por não ter havido movimento.
        if (caixa.UltimaAberturaUtc is { } ultima
            && HorarioBrasil.DataOperacional(agora).DayNumber - HorarioBrasil.DataOperacional(ultima).DayNumber < 2)
            return 0;

        var pedidos = await consultas.ContarPedidosEmAndamentoAsync(empresaId, ct);
        if (pedidos <= 0) return 0;

        var emAndamento = pedidos == 1 ? "1 pedido em andamento" : $"{pedidos} pedidos em andamento";
        var semAbertura = caixa.UltimaAberturaUtc is { } desde
            ? $"Sem abertura de caixa desde {Dia(desde)}"
            : "Nenhuma abertura de caixa registrada";

        return await AlertaOperacaoEvento.EnfileirarAsync(notificador, eventos, opcoes,
            CodigosAviso.CaixaSemAbertura, empresaId, empresaId,
            titulo: "Caixa sem abertura",
            resumoCurto: semAbertura,
            texto: $"{semAbertura}, com {emAndamento}. Abra o caixa para registrar os recebimentos.",
            ct, sufixo)
            ? 1
            : 0;
    }

    /// <summary>
    /// O dia de Brasília do aviso que ainda pode sair, ou nulo (desligado, fora da janela ou já enviado hoje). Vem antes
    /// da consulta para ela não rodar a cada minuto depois que o aviso saiu.
    /// </summary>
    private async Task<string?> SufixoDoAvisoDoDiaAsync(
        string codigo, Guid empresaId, DateTime agora, AvisosOperacao avisos, CancellationToken ct)
    {
        if (!avisos.Ligado(codigo)) return null;
        var local = HorarioBrasil.ConverterParaBrasilia(agora);
        if (local.Hour is < HoraInicioDosAvisosDoDia or >= HoraFimDosAvisosDoDia) return null;

        var sufixo = local.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        var correlacao = AlertaOperacaoEvento.CorrelationId(codigo, empresaId, sufixo);
        return await eventos.ExisteCorrelacaoAsync(empresaId, correlacao, ct) ? null : sufixo;
    }

    /// <summary>#2836: pedidos feitos de lá para cá entram na conferência do cadastro.</summary>
    public static readonly TimeSpan JanelaDoCadastro = TimeSpan.FromDays(3);

    /// <summary>A conferência do cadastro roda a cada tanto, não a cada minuto da vigia.</summary>
    public static readonly TimeSpan IntervaloDoCadastro = TimeSpan.FromMinutes(15);

    // Otimização de uma instância, como a do freezer: a trava de verdade é a correlação (um aviso por cliente por dia).
    private static readonly ConcurrentDictionary<Guid, DateTime> CadastroOlhadoEm = new();

    private async Task<int> CadastrosComProblemaAsync(
        Guid empresaId, DateTime agora, AvisosOperacao avisos, PrazosOptions opcoes, CancellationToken ct)
    {
        if (!avisos.CadastroComProblema) return 0;
        if (CadastroOlhadoEm.TryGetValue(empresaId, out var olhado) && agora - olhado < IntervaloDoCadastro) return 0;

        var pedidos = await consultas.ListarPedidosAbertosComClienteAsync(empresaId, agora - JanelaDoCadastro, MaximoPorLeitura, ct);
        var dia = DateOnly.FromDateTime(HorarioBrasil.ConverterParaBrasilia(agora)).ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        var enfileirados = 0;
        foreach (var grupo in pedidos.GroupBy(p => p.ClienteId ?? p.PedidoId))
        {
            var problemas = grupo.SelectMany(ProblemasDoCadastro).Distinct().ToList();
            if (problemas.Count == 0) continue;

            var pedido = grupo.First();
            var nome = NomesDeContato.PrimeiroNome(pedido.NomeCadastro ?? pedido.ClienteNomePedido, SemNome);
            // O texto do aviso é cortado em 600: até 5 códigos, o resto vira "e mais N".
            var todos = grupo.Select(p => CodigoCurto.De(p.PedidoId)).ToList();
            var codigos = string.Join(", ", todos.Take(MaximoDeCodigos)) +
                          (todos.Count > MaximoDeCodigos ? $" e mais {todos.Count - MaximoDeCodigos}" : "");
            if (await AlertaOperacaoEvento.EnfileirarAsync(notificador, eventos, opcoes,
                    CodigosAviso.CadastroComProblema, empresaId, grupo.Key,
                    titulo: "Cadastro com problema",
                    resumoCurto: $"{nome}: {problemas[0]}{(problemas.Count > 1 ? $" e mais {problemas.Count - 1}" : "")}",
                    texto: $"{nome} tem pedido em aberto ({codigos}) com o cadastro {string.Join(", ", problemas)}. " +
                           "Confira na ficha do cliente antes da entrega.",
                    ct, dia))
                enfileirados++;
        }

        // Só marca depois de conferir: a falha na leitura não trava a conferência por 15 min.
        CadastroOlhadoEm[empresaId] = agora;
        return enfileirados;
    }

    private const int MaximoDeCodigos = 5;

    /// <summary>
    /// As conferências da #2836, na frase que vai no aviso. Venda de balcão sem cliente é normal. A falta de foto é quase
    /// regra nos cadastros, então sozinha não avisa: só entra no texto quando já há outro problema.
    /// </summary>
    public static IEnumerable<string> ProblemasDoCadastro(PedidoAbertoComCliente p)
    {
        var problemas = new List<string>();
        if (p.ClienteId is null)
        {
            if (p.Origem != "balcao") problemas.Add("sem cadastro ligado");
        }
        else
        {
            if (string.IsNullOrWhiteSpace(p.NomeCadastro) || p.NomeCadastro.Trim() == IdentificarClientePorTelefoneUseCase.NomePadraoLead)
                problemas.Add("cadastro provisório");
            if (string.IsNullOrWhiteSpace(p.TelefoneCadastro)) problemas.Add("sem telefone");
        }

        if (!string.IsNullOrWhiteSpace(p.EnderecoEntrega) && p.EnderecoConfirmadoEm is null)
            problemas.Add("endereço de entrega não confirmado");

        if (problemas.Count > 0 && p.ClienteId is not null && p.FotoChave is null) problemas.Add("sem foto");
        return problemas;
    }

    /// <summary>
    /// Encomenda é pedido para outro dia (data de Brasília da entrega depois da data em que foi feito). O site grava a
    /// data em todo pedido; o pedido para hoje já está na cozinha e tem os próprios avisos.
    /// </summary>
    public static bool EhEncomenda(EncomendaEmAberto e) =>
        HorarioBrasil.DataOperacional(e.AgendadoParaEm) > HorarioBrasil.DataOperacional(e.CriadoEm);

    public static string TextoFreezer(IReadOnlyList<ItemFreezerParaConferir> itens, DateTime? venceAte, DateTime agora)
    {
        var texto = new StringBuilder("Confira no freezer e dê baixa no que já saiu. ");
        foreach (var i in itens.Take(ItensNoResumo))
        {
            var unidades = i.Unidades == 1 ? "1 unidade" : $"{i.Unidades} unidades";
            var motivo = venceAte is { } v && i.ExpiraEm is { } e && e <= v
                ? (e <= agora ? $"venceu em {Dia(e)}" : $"vence em {Dia(e)}")
                : $"produzido em {Dia(i.ProduzidoEm)} e sem baixa";
            texto.Append(CultureInfo.InvariantCulture, $"{i.Nome} (lote {i.CodigoLote}): {motivo}, {unidades}. ");
        }

        if (itens.Count > ItensNoResumo)
            texto.Append(CultureInfo.InvariantCulture, $"E mais {itens.Count - ItensNoResumo} na tela de produção.");
        return texto.ToString().Trim();
    }

    private static string Itens(int n) => n == 1 ? "1 item" : $"{n} itens";

    private static string Dia(DateTime utc) =>
        HorarioBrasil.ConverterParaBrasilia(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToString("dd/MM", CultureInfo.InvariantCulture);

    private static string Quando(DateTime utc) =>
        HorarioBrasil.ConverterParaBrasilia(DateTime.SpecifyKind(utc, DateTimeKind.Utc))
            .ToString("dd/MM 'às' HH:mm", CultureInfo.InvariantCulture);
}
