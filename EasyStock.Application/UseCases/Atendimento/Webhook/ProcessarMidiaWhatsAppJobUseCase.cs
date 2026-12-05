using EasyStock.Application.Seguranca;
using EasyStock.Application.Ports.Output.Atendimento;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Services.Atendimento;

namespace EasyStock.Application.UseCases.Atendimento.Webhook;

/// <summary>
/// Drena um <see cref="ArmazenarMidiaWhatsAppJob"/> da fila (S03): baixa a mídia pelo
/// <see cref="ArmazenadorMidiaWhatsApp"/> (S02) e anexa a chave na <c>Mensagem</c> correspondente.
/// #1406: com transcritor disponível, o webhook não enfileira o turno do agente para áudio; ele sai
/// daqui, depois da transcrição (ou na primeira falha da mídia, para o agente pedir que o cliente escreva).
/// </summary>
public sealed class ProcessarMidiaWhatsAppJobUseCase(
    IConversaRepository conversaRepository,
    ArmazenadorMidiaWhatsApp armazenador,
    ITenantContextAccessor tenantContext,
    IUnitOfWork unitOfWork,
    TimeProvider relogio,
    ILogger<ProcessarMidiaWhatsAppJobUseCase> logger,
    TranscricaoAudioWhatsApp? transcricao = null,
    IQueueService? fila = null)
{
    public async Task ExecuteAsync(ArmazenarMidiaWhatsAppJob job, CancellationToken ct = default)
    {
        // Escopo do job não tem JWT: sem isto o filtro global e a RLS (ADR-0010) zeram a consulta.
        tenantContext.SetCurrentTenant(job.EmpresaId);

        var mensagem = await conversaRepository.ObterMensagemPorExternoIdAsync(job.EmpresaId, job.Wamid, ct);
        if (mensagem is null)
        {
            logger.LogWarning("Fila de mídia WhatsApp: mensagem não encontrada para o rastro {Rastro}.", RastroWamid.De(job.Wamid));
            return;
        }
        if (mensagem.MidiaChave is not null || mensagem.MidiaFalhou)
            return; // fila em memória e varredura podem entregar o mesmo anexo (#1397); desistida não volta (#1622-5)

        try
        {
            var (chave, mime) = await armazenador.ArmazenarAsync(job.EmpresaId, job.ConversaId, job.Wamid, job.MediaId, ct);
            mensagem.AnexarMidia(chave, mime);
            await unitOfWork.CommitAsync();
        }
        catch (MidiaGrandeDemaisException ex) when (mensagem.MidiaChave is null)
        {
            // #1622-5: acima do teto não adianta tentar de novo. A mensagem do cliente fica registrada sem o anexo.
            logger.LogWarning("Fila de mídia WhatsApp: anexo do rastro {Rastro} acima do teto ({Bytes} bytes), não guardado.",
                RastroWamid.De(job.Wamid), ex.Tamanho);
            var primeiraFalha = mensagem.TentativasMidia == 0;
            mensagem.RegistrarFalhaMidia(ex.Message, relogio.GetUtcNow().UtcDateTime, definitiva: true);
            await unitOfWork.CommitAsync();
            // Como na falha comum: o turno do áudio sai uma vez, na primeira falha.
            if (primeiraFalha) await DispararTurnoDoAudioAsync(job, mensagem);
            return;
        }
        catch (Exception ex) when (mensagem.MidiaChave is null)
        {
            logger.LogError(ex, "Fila de mídia WhatsApp: falha ao armazenar mídia do rastro {Rastro}.", RastroWamid.De(job.Wamid));
            // #1397: o erro fica na mensagem (o console mostra) e a varredura tenta de novo até o limite.
            mensagem.RegistrarFalhaMidia(MotivoFalhaMidia(ex), relogio.GetUtcNow().UtcDateTime);
            await unitOfWork.CommitAsync();
            if (mensagem.TentativasMidia == 1) await DispararTurnoDoAudioAsync(job, mensagem);
            return;
        }

        // #1411: fora do try do armazenamento; falha aqui não é erro de mídia de um anexo já salvo.
        if (transcricao is not null) await transcricao.TranscreverAsync(mensagem, ct); // #1398
        await DispararTurnoDoAudioAsync(job, mensagem); // #1406: depois da transcrição
    }

    private Task DispararTurnoDoAudioAsync(ArmazenarMidiaWhatsAppJob job, Domain.Entities.Atendimento.Mensagem mensagem) =>
        AguardaTranscricao(mensagem.TipoConteudo, transcricao?.Disponivel == true) && fila is not null
            ? fila.EnqueueAsync(FilaAtendimentoNomes.TurnoAgente, new ProcessarTurnoAgenteJob(job.EmpresaId, job.ConversaId))
            : Task.CompletedTask;

    /// <summary>Regra única (#1406): áudio com transcritor disponível tem o turno disparado pelo job de mídia.</summary>
    public static bool AguardaTranscricao(Domain.Enums.Atendimento.TipoConteudoMensagem tipo, bool transcritorDisponivel) =>
        tipo == Domain.Enums.Atendimento.TipoConteudoMensagem.Audio && transcritorDisponivel;

    /// <summary>
    /// #2285: o console mostra <c>ErroMidia</c>. Falha do canal sai na frase estável do <see cref="ClassificadorFalhaEnvio"/>;
    /// a do storage não leva caminho nem bucket. O texto da exceção fica só no log.
    /// </summary>
    private static string MotivoFalhaMidia(Exception ex) =>
        ex is WhatsAppCloudException or HttpRequestException or TimeoutException or TaskCanceledException
            ? ClassificadorFalhaEnvio.Motivo(ex)
            : "Não foi possível guardar o anexo (MIDIA_ERRO).";
}
