using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Domain.Defaults;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Entities.Storefront;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Domain.Enums.Storefront;

namespace EasyStock.Application.Services.Atendimento;

/// <summary>O que a reivindicação do período fechado achou: a loja fechada, se o aviso nasceu agora e o texto do cliente.</summary>
public sealed record PeriodoFechado(bool LojaFechada, bool Nasceu, string? MensagemAoCliente)
{
    public static readonly PeriodoFechado LojaAberta = new(false, false, null);
}

/// <summary>
/// #3683: com a loja fechada, o cliente recebe o aviso de expediente uma vez por período fechado e a equipe é avisada
/// uma vez, com um lembrete para a abertura. O lembrete <see cref="TipoLembrete.LojaFechadaRetomar"/> é a trava única dos
/// três efeitos: o índice <c>(empresa, tipo, referência)</c> garante que só um chamador o cria por período, e quem
/// perde a corrida (ou chega depois) trata o período como já avisado. Usado pelo webhook (primeira entrada) e pelo turno
/// do Assistente, que conclui os efeitos (aviso à equipe e ao cliente) logo após ganhar, antes de chamar o modelo. Não cala o Assistente nem muda a situação da conversa.
/// </summary>
public sealed class AvisoDeLojaFechada(
    ILembreteRepository lembretes, IExpedienteLojaRepository? expedientes, IEscaladorConversa escalador, IUnitOfWork unitOfWork, ILogger? logger = null)
{
    /// <summary>Categoria estável do aviso à equipe: a janela de 10 minutos dele não separa o mesmo período.</summary>
    public const string Categoria = "loja_fechada";

    public const string MotivoAvisoEquipe = "Cliente escreveu com a loja fechada; o Assistente segue atendendo e a equipe retoma na abertura";

    /// <summary>{conversaId:N}:{yyyyMMddHHmm} com o instante da próxima abertura em UTC: 45 caracteres, teto de 64.</summary>
    public static string Referencia(Guid conversaId, DateTime instanteUtc) =>
        $"{conversaId:N}:{instanteUtc:yyyyMMddHHmm}";

    /// <summary>
    /// Loja fechada agora? Sem cadastro vale o horário padrão, só aqui (o <c>CarregarExpedienteAsync</c> do turno segue nulo).
    /// Sem turno cadastrado só a loja fechada na mão conta como fechada.
    /// </summary>
    private async Task<ExpedienteLoja> CarregarAsync(Guid empresaId, CancellationToken ct) =>
        (expedientes is null ? null : await expedientes.GetByEmpresaIdAsync(empresaId, ct)) ?? ExpedienteLoja.CriarPadrao(empresaId);

    /// <summary>
    /// Reivindica o lembrete do período e, se ele nasceu, avisa a equipe (<see cref="IEscaladorConversa.AvisarAsync"/>).
    /// <paramref name="comitar"/>: o turno grava a reivindicação sozinha e, logo em seguida, o aviso à equipe (dois commits
    /// próprios, só do vencedor), para uma falha posterior do turno não deixar o período avisado sem aviso; o webhook deixa
    /// tudo no commit dele. A violação do índice único (outro chamador chegou antes) descarta o pendente e conta como já avisado.
    /// Não envia ao cliente: quem chama usa o <see cref="PeriodoFechado.MensagemAoCliente"/> pelo caminho do canal.
    /// </summary>
    public async Task<PeriodoFechado> ReivindicarAsync(
        Guid empresaId, Conversa conversa, DateTime agora, bool comitar, CancellationToken ct = default)
    {
        var loja = await CarregarAsync(empresaId, ct);
        var manual = loja.ControleManual == ControleManualLoja.ForcarFechada;
        var fechada = manual || loja.FechadaNoHorarioConfigurado(agora);
        var mensagem = fechada ? loja.MensagemParaCliente(agora) : null;
        if (!fechada || mensagem is null) return PeriodoFechado.LojaAberta;

        var (instante, venceEm) = InstanteDoPeriodo(loja, manual, agora);
        var referencia = Referencia(conversa.Id, instante);
        var existentes = await lembretes.ListarAutomaticosExistentesAsync(
            TipoLembrete.LojaFechadaRetomar, [(empresaId, referencia)], ct);
        if (existentes.Count > 0) return new PeriodoFechado(true, false, mensagem);

        var nome = NomesDeContato.PrimeiroNome(conversa.ContatoNome) ?? "O cliente";
        await lembretes.AddAsync(Lembrete.Automatico(empresaId, TipoLembrete.LojaFechadaRetomar, referencia,
            $"{nome} escreveu com a loja fechada; retome na abertura", agora, conversaId: conversa.Id, venceEm: venceEm), ct);
        if (comitar)
        {
            try
            {
                await unitOfWork.CommitAsync();
            }
            catch (Exception ex) when (unitOfWork.EhViolacaoDeUnicidade(ex))
            {
                unitOfWork.DescartarAlteracoesPendentes();
                return new PeriodoFechado(true, false, mensagem);
            }
        }

        if (!comitar)
        {
            await escalador.AvisarAsync(empresaId, conversa, MotivoAvisoEquipe, agora, ct, Categoria);
            return new PeriodoFechado(true, true, mensagem);
        }

        // O lembrete já está gravado: falha no aviso à equipe vai ao log e não impede o aviso ao cliente.
        try
        {
            await escalador.AvisarAsync(empresaId, conversa, MotivoAvisoEquipe, agora, ct, Categoria);
            await unitOfWork.CommitAsync();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            unitOfWork.DescartarAlteracoesPendentes();
            logger?.LogWarning(ex, "Loja fechada: o aviso à equipe falhou na conversa {ConversaId}; o lembrete do período ficou gravado.", conversa.Id);
        }
        return new PeriodoFechado(true, true, mensagem);
    }

    /// <summary>
    /// A próxima abertura identifica o período (estável enquanto ele dura) e é quando o lembrete vence. Loja fechada na mão
    /// não tem abertura: o período é o da alteração do controle e o lembrete vence agora; sem a data da alteração, o dia
    /// local (avisa de novo na virada do dia).
    /// </summary>
    private static (DateTime Instante, DateTime VenceEm) InstanteDoPeriodo(ExpedienteLoja loja, bool manual, DateTime agora)
    {
        if (loja.ProximaAberturaLocal(agora) is { } local)
        {
            var abertura = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), OperacionalFuso.Zona);
            return (abertura, abertura);
        }

        if (manual && loja.ControleAlteradoEm is { } alterado)
            return (DateTime.SpecifyKind(alterado, DateTimeKind.Utc), agora);

        var diaLocal = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(agora, DateTimeKind.Utc), OperacionalFuso.Zona).Date;
        return (TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(diaLocal, DateTimeKind.Unspecified), OperacionalFuso.Zona), agora);
    }
}
