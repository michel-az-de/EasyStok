using EasyStock.Application.UseCases.Caixa;
using EasyStock.Application.UseCases.ObterCaixaDia;

namespace EasyStock.Application.UseCases.FecharCaixa;

public sealed record FecharCaixaCommand(
    [property: Required] Guid EmpresaId,
    DateOnly? Data = null,
    Guid? LojaId = null,
    string? Observacoes = null,
    Guid? FechadoPorUserId = null,
    [property: MaxLength(120)] string? FechadoPorNome = null,
    // #2084 (B3): o dinheiro que a gerente contou na gaveta. Opcional: quem não conta fecha como antes.
    decimal? ValorContado = null);

/// <summary>
/// Fecha a sessão de caixa ABERTA (server-authoritative): resolve a sessão via
/// <see cref="ICaixaRepository.GetAberturaPendenteAsync"/> — que pode ser de um dia
/// anterior (operador esqueceu de fechar) — e data o snapshot no DIA CIVIL DA ABERTURA,
/// não em "hoje". Isso libera o caixa de hoje para ser aberto (corrige o bug em que fechar
/// uma sessão de ontem gravava um fechamento de hoje e bloqueava a abertura — issue #640).
///
/// Decisão de produto (ADR-0034): a sessão é atribuída só ao dia civil da abertura;
/// transações pós-meia-noite pertencem ao caixa do dia em que ocorreram. Lançamentos em
/// dias civis intermediários de uma sessão multi-dia não são cobertos → são detectados e
/// avisados (persistidos em <see cref="FechamentoCaixa.Observacoes"/> + log), nunca
/// descartados em silêncio.
///
/// Idempotente: se o dia já fechou, retorna o snapshot existente. Sem sessão aberta, NÃO
/// fabrica fechamento (evita, em corrida/forja, gravar um fechamento de hoje que voltaria a
/// bloquear a abertura). Corrida de duplo-fechamento é resolvida pelo índice único coalescido.
/// </summary>
public class FecharCaixaUseCase(
    ICaixaRepository repo,
    IUnitOfWork uow,
    ILogger<FecharCaixaUseCase> logger,
    ObterCaixaDiaUseCase? caixaDia = null,
    INotificacaoRepository? avisos = null)
{
    public async Task<FechamentoCaixaResult> ExecuteAsync(FecharCaixaCommand cmd)
    {
        UseCaseGuards.EnsureEmpresaId(cmd.EmpresaId);
        if (cmd.ValorContado is { } contado && (contado < 0 || contado != decimal.Round(contado, 2)))
            throw new UseCaseValidationException("O valor contado deve ser positivo e ter até duas casas decimais.");
        if (cmd.ValorContado is { } contadoMax) ValidacaoCaixa.ExigirValorMonetario(contadoMax, "O valor contado");

        var hoje = HorarioBrasil.Hoje();   // dia operacional em Brasilia (alinha com o card; BUG-09)

        // #2613: o retrato do dia sai atrás da trava do caixa da loja, a mesma dos lançamentos manuais (#1547). Sem
        // ela, uma entrada que passou pela guarda de dia fechado antes do retrato era gravada depois dele: o dinheiro
        // ficava num dia fechado e fora do fechamento.
        var gravacao = new Gravacao();
        FechamentoCaixaResult resultado;
        try
        {
            resultado = await uow.ExecuteInTransactionSemRetryAsync(async ct =>
            {
                await repo.TravarSaidasAsync(cmd.EmpresaId, cmd.LojaId, ct);
                return await FecharSobTravaAsync(cmd, hoje, gravacao);
            });
        }
        catch (Exception ex) when (gravacao.Dia is { } dia)
        {
            // Race: 2 fechamentos concorrentes do mesmo dia/loja. O índice único coalescido
            // (migration AddUniqueFechamentoCaixaPorDia) rejeita o perdedor; re-query confirma o
            // vencedor. Se não houver vencedor, é erro real -> propaga. (Espelha EmitirNfceUseCase.)
            // Também cai aqui a conexão perdida na confirmação: aí o relido é o deste pedido (#4146).
            var vencedor = await repo.GetFechamentoDoDiaAsync(cmd.EmpresaId, dia, cmd.LojaId);
            if (vencedor == null) throw;
            logger.LogInformation(ex,
                "Fechamento {Dia} relido depois de falha na gravação (empresa {Empresa}).",
                dia, cmd.EmpresaId);
            return Map(vencedor) with { JaEstavaFechado = vencedor.Id != gravacao.Novo?.Id };
        }

        if (gravacao.Novo is { } novo)
        {
            logger.LogInformation("Caixa {Data} fechado (saldo final={Saldo}, vendas={Vendas}).",
                novo.Data, novo.SaldoFinal, novo.TotalVendas);
            await ResolverAvisosDoSinoAsync(cmd.EmpresaId);
        }
        return resultado with { JaEstavaFechado = gravacao.Novo is null };
    }

    /// <summary>Dia do retrato em gravação e o fechamento gravado; o tratamento da corrida e os avisos pós-commit
    /// leem daqui.</summary>
    private sealed class Gravacao
    {
        public DateOnly? Dia { get; set; }
        public FechamentoCaixa? Novo { get; set; }
    }

    private async Task<FechamentoCaixaResult> FecharSobTravaAsync(FecharCaixaCommand cmd, DateOnly hoje, Gravacao gravacao)
    {
        // Fonte de verdade: a sessão aberta (última abertura sem fechamento posterior), que
        // pode ser de um dia anterior. É o mesmo sinal que a tela usa (ObterCaixaDia, #596).
        var pendente = await repo.GetAberturaPendenteAsync(cmd.EmpresaId, cmd.LojaId);

        if (pendente == null)
        {
            // Sem sessão aberta: NUNCA fabricar fechamento. Em corrida de duplo-clique (outro
            // device fechou antes) ou requisição forjada, gravar um fechamento de "hoje" sem
            // abertura voltaria a bloquear a abertura de hoje — o próprio bug que este UC corrige
            // (issue #640). Só honra idempotência de um snapshot já existente.
            return await FechamentoRepetidoAsync(cmd, hoje)
                ?? throw new UseCaseValidationException("Não há caixa aberto para fechar.");
        }

        // Dia-alvo = dia civil (Brasília) da abertura. Fechar uma sessão de ontem grava o
        // snapshot datado em ontem e deixa o caixa de hoje livre para abrir.
        var dia = HorarioBrasil.DataOperacional(pendente.DataMovimento);

        // A tela manda o dia que mostrou. Se não é o da sessão aberta, o pedido é de outro caixa: responde com o
        // fechamento dele, se já existe, e nunca fecha o que está aberto no lugar (#4159).
        if (cmd.Data != null && cmd.Data != dia)
            return await FechamentoRepetidoAsync(cmd, hoje)
                ?? throw new UseCaseValidationException("A data informada não corresponde à sessão de caixa aberta.");

        var existente = await repo.GetFechamentoDoDiaAsync(cmd.EmpresaId, dia, cmd.LojaId);
        if (existente != null) return Map(existente);

        // Totais SÓ da janela civil do dia da abertura (decisão de produto ADR-0034: a sessão é
        // atribuída ao dia civil da abertura; transações pós-meia-noite vão pro caixa do dia delas).
        var movList = (await repo.GetMovimentosDoDiaAsync(cmd.EmpresaId, dia, cmd.LojaId)).ToList();
        decimal saldoInicial = movList.Where(m => m.Tipo == "abertura").Sum(m => m.Valor);
        decimal totalEntradas = movList.Where(m => m.Tipo == "entrada").Sum(m => m.Valor);
        decimal totalSaidas   = movList.Where(m => m.Tipo == "saida").Sum(m => m.Valor);
        var totalVendas = await repo.GetTotalVendasDoDiaAsync(cmd.EmpresaId, dia, cmd.LojaId);
        var totalPagamentosPedidos = await repo.GetTotalPagamentosPedidosDoDiaAsync(cmd.EmpresaId, dia, cmd.LojaId);

        // Sessão multi-dia: os lançamentos dos dias do meio não entram neste fechamento. Não descartar em silêncio:
        // detecta e anexa aviso persistido + log (ADR-0033).
        var observacoes = cmd.Observacoes;
        var lancamentosForaDoFechamento = await HaLancamentoEntreAsync(cmd, dia, hoje);
        if (lancamentosForaDoFechamento)
        {
            // #2256: o aviso aparece na tela do fechamento; português correto e sem caixa alta.
            var aviso = $"Atenção: há lançamentos entre {dia.AddDays(1):dd/MM/yyyy} e " +
                        $"{hoje.AddDays(-1):dd/MM/yyyy} nesta sessão que não entraram neste fechamento. " +
                        "Revise e reconcilie manualmente.";
            observacoes = string.IsNullOrWhiteSpace(observacoes) ? aviso : $"{observacoes}\n{aviso}";
            logger.LogWarning(
                "Fechamento {Dia} (empresa {Empresa}, loja {Loja}): lancamentos em dias intermediarios nao cobertos.",
                dia, cmd.EmpresaId, cmd.LojaId);
        }

        var fechamento = FechamentoCaixa.Criar(
            cmd.EmpresaId, dia, saldoInicial, totalVendas,
            totalPagamentosPedidos, totalEntradas, totalSaidas, cmd.LojaId);
        fechamento.FechadoPorUserId = cmd.FechadoPorUserId;
        fechamento.FechadoPorNome = cmd.FechadoPorNome;
        fechamento.Observacoes = observacoes;
        fechamento.ValorContado = cmd.ValorContado;
        (fechamento.DinheiroEsperado, fechamento.DinheiroEntrouDepois) = await GavetaDoFechamentoAsync(cmd, dia, hoje);

        // Cria movimento "fechamento" como marcador (não move saldo). Usa o instante real
        // do fechamento (DateTime.UtcNow, Kind=Utc): data.ToDateTime(TimeOnly.MaxValue) produz
        // Kind=Unspecified, que o Npgsql rejeita na coluna timestamptz, abortando o CommitAsync
        // inteiro (o caixa nunca fecha). UtcNow também fica sempre após a abertura no
        // OrderByDescending(DataMovimento) de GetAberturaPendenteAsync (issue 615).
        var mov = MovimentoCaixa.Criar(cmd.EmpresaId, "fechamento", 0m,
            DateTime.UtcNow, cmd.LojaId);
        mov.Descricao = $"Fechamento {dia:yyyy-MM-dd}: saldo final {fechamento.SaldoFinal:F2}";
        mov.RegistradoPorUserId = cmd.FechadoPorUserId;
        mov.RegistradoPorNome = cmd.FechadoPorNome;
        mov.Origem = "web";

        gravacao.Dia = dia;
        await repo.AddFechamentoAsync(fechamento);
        await repo.AddMovimentoAsync(mov);
        await uow.CommitAsync();
        gravacao.Novo = fechamento;
        return Map(fechamento) with { LancamentosForaDoFechamento = lancamentosForaDoFechamento };
    }

    /// <summary>
    /// Pedido repetido (toque duplo, outro aparelho): a mesma resposta de quem fechou, sem gravar. Sem data, vale a
    /// última sessão da loja se foi fechada hoje, mesmo aberta em outro dia: é comum fechar de manhã o caixa de ontem (#4159).
    /// </summary>
    private async Task<FechamentoCaixaResult?> FechamentoRepetidoAsync(FecharCaixaCommand cmd, DateOnly hoje)
    {
        var fechamento = cmd.Data is { } data
            ? await repo.GetFechamentoDoDiaAsync(cmd.EmpresaId, data, cmd.LojaId)
            : await repo.GetUltimoFechamentoDaLojaAsync(cmd.EmpresaId, cmd.LojaId);
        if (fechamento is null) return null;

        var fechadoNoDia = HorarioBrasil.DataOperacional(fechamento.FechadoEm);
        if (cmd.Data is null && fechadoNoDia < hoje) return null;

        return Map(fechamento) with
        {
            LancamentosForaDoFechamento = await HaLancamentoEntreAsync(cmd, fechamento.Data, fechadoNoDia)
        };
    }

    /// <summary>
    /// Há lançamento nos dias civis entre o da abertura e o do fechamento? Eles não entram no retrato nem pertencem ao
    /// caixa do dia em que se fecha: ficariam órfãos.
    /// </summary>
    private async Task<bool> HaLancamentoEntreAsync(FecharCaixaCommand cmd, DateOnly abertura, DateOnly fechamento)
    {
        var ini = HorarioBrasil.JanelaDiaUtc(abertura).FimUtc;    // = 00:00 do dia seguinte à abertura
        var fim = HorarioBrasil.JanelaDiaUtc(fechamento).IniUtc;  // = 00:00 do dia do fechamento
        if (ini >= fim) return false;

        return (await repo.GetMovimentosNoIntervaloAsync(cmd.EmpresaId, ini, fim, cmd.LojaId)).Any()
            || await repo.GetTotalVendasNoIntervaloAsync(cmd.EmpresaId, ini, fim, cmd.LojaId) != 0m
            || await repo.GetTotalPagamentosPedidosNoIntervaloAsync(cmd.EmpresaId, ini, fim, cmd.LojaId) != 0m;
    }

    // #2258 (F1): o aviso "caixa aberto desde ..." do sino sai de circulação quando o caixa fecha. O fechamento já está
    // gravado; se resolver o aviso falhar, o job diário varre de novo, então nunca desfaz nem falha o fechamento.
    private async Task ResolverAvisosDoSinoAsync(Guid empresaId)
    {
        if (avisos is null) return;
        try
        {
            await avisos.ResolverAvisosDeCaixaFechadoAsync(empresaId);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Caixa fechado, mas os avisos do sino não foram resolvidos (empresa {Empresa}).", empresaId);
        }
    }

    /// <summary>
    /// #2084 (D1): grava os dois números que a tela mostrou. Num caixa esquecido, a leitura de hoje é a sessão
    /// inteira; o esperado é o dia da abertura e o que entrou hoje fica no caixa de hoje. No caixa do próprio dia
    /// nada entrou depois. Sem a leitura do dia (testes de unidade antigos), fica nulo como nos fechamentos antigos.
    /// </summary>
    private async Task<(decimal? Esperado, decimal? EntrouDepois)> GavetaDoFechamentoAsync(FecharCaixaCommand cmd, DateOnly dia, DateOnly hoje)
    {
        if (caixaDia is null) return (null, null);
        if (dia < hoje)
        {
            var sessao = await caixaDia.ExecuteAsync(new ObterCaixaDiaQuery(cmd.EmpresaId, hoje, cmd.LojaId));
            if (sessao is { AberturaPendenteCrossDay: true, DinheiroEsperadoNoFechamento: { } esperado })
                return (esperado, sessao.DinheiroEntrouDepois ?? 0m);
        }
        var doDia = await caixaDia.ExecuteAsync(new ObterCaixaDiaQuery(cmd.EmpresaId, dia, cmd.LojaId));
        return (GavetaCaixa.DinheiroNaGaveta(doDia), 0m);
    }

    internal static FechamentoCaixaResult Map(FechamentoCaixa f) => new(
        f.Id, f.EmpresaId, f.LojaId, f.Data,
        f.SaldoInicial, f.TotalVendas, f.TotalPagamentosPedidos,
        f.TotalEntradasExtras, f.TotalSaidasExtras, f.SaldoFinal,
        f.FechadoPorUserId, f.FechadoPorNome, f.Observacoes, f.FechadoEm,
        ValorContado: f.ValorContado,
        DinheiroEsperado: f.DinheiroEsperado,
        DinheiroEntrouDepois: f.DinheiroEntrouDepois);
}
