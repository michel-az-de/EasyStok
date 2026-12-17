using EasyStock.Application.Ports.Output.Atendimento;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Services.Atendimento;
using EasyStock.Application.UseCases.Atendimento.Inbox;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;

namespace EasyStock.Application.UseCases.Atendimento.Reenvio;

/// <summary>
/// S57 (#1355): reenvia um texto que falhou, pelo botão do console ou pelo serviço de fundo. Se falhar de novo, a
/// falha é registrada e, sendo temporária, reagendada pela próxima espera.
///
/// <para>
/// S58 (#1391): a janela que vale é a da conversa da mensagem ou, se o cliente escreveu de novo, a da conversa aberta
/// dele. Fora da janela (pelo relógio ou pela Meta, 131047), com modelo de retomada configurado, o modelo sai uma vez
/// por contato e a mensagem espera o cliente responder; sem modelo, a falha é permanente com o motivo.
/// S60: quando o WhatsApp desiste, a reserva por SMS tenta (se estiver ligada).
/// #3415: na sessão web não há modelo da Meta; o modelo de retomada é a mensagem padrão local e sai como texto, com as
/// regras do envio manual (cliente escreveu até 7 dias atrás e não pediu para parar).
/// </para>
/// </summary>
public sealed class ReenviarMensagemUseCase(
    IConversaRepository conversaRepository,
    IConfiguracaoAtendimentoRepository configuracoes,
    ResolvedorCanal resolvedorCanal,
    ReservaSmsAtendimento reservaSms,
    IUnitOfWork unitOfWork,
    TimeProvider relogio,
    ICatalogoModelosAtendimento catalogo,
    ILogger<ReenviarMensagemUseCase>? logger = null,
    IOperacaoEventPublisher? eventos = null)
{
    public const string MotivoForaDaJanela = "Fora da janela de 24 h: só um modelo aprovado alcança o cliente.";
    public const string MotivoAguardandoCliente = "Fora da janela de 24 h: o modelo de retomada saiu; reenvia quando o cliente responder.";

    /// <summary>Um modelo de retomada por contato a cada janela: outra mensagem que falhar só entra na espera.</summary>
    private static readonly TimeSpan IntervaloEntreModelos = TimeSpan.FromHours(24);

    /// <summary>
    /// #1786: a mensagem é lida sob trava (<c>FOR UPDATE</c>) e a trava dura até o commit. Duas atendentes, ou o botão e o
    /// serviço de fundo, não mandam o mesmo texto duas vezes: a segunda espera a primeira e encontra a mensagem já enviada.
    /// </summary>
    public Task<MensagemAtendimentoResult> ExecuteAsync(
        Guid empresaId, Guid conversaId, Guid mensagemId, CancellationToken ct = default) =>
        unitOfWork.ExecuteInTransactionSemRetryAsync(async token =>
        {
            var mensagem = await conversaRepository.ObterMensagemComLockAsync(empresaId, conversaId, mensagemId, token)
                ?? throw new MensagemNaoEncontradaException(mensagemId);
            if (!mensagem.PodeReenviar)
                throw new UseCaseValidationException("Só texto que falhou pode ser reenviado.");
            var conversa = await conversaRepository.ObterPorIdAsync(empresaId, conversaId, token)
                ?? throw new ConversaNaoEncontradaException(conversaId);

            var agora = relogio.GetUtcNow().UtcDateTime;
            var encerradas = new List<Guid>();
            var destino = await DestinoDentroDaJanelaAsync(empresaId, conversa, agora, token);
            if (destino is null)
                await ForaDaJanelaAsync(empresaId, conversa, mensagem, agora, encerradas, token);
            else
                await EnviarAsync(empresaId, destino, mensagem, agora, encerradas, token);

            await reservaSms.TentarAsync(conversa, mensagem, agora, token);
            await unitOfWork.CommitAsync();
            if (eventos is not null) await eventos.AvisarEncerradasAsync(empresaId, encerradas, token);
            return MensagemAtendimentoResult.De(mensagem);
        }, ct);

    private async Task<Conversa?> DestinoDentroDaJanelaAsync(Guid empresaId, Conversa conversa, DateTime agora, CancellationToken ct)
    {
        if (conversa.DentroDaJanela(agora)) return conversa;
        var aberta = await conversaRepository.ObterAbertaPorContatoAsync(empresaId, conversa.Canal, conversa.ContatoIdExterno, ct);
        return aberta is not null && aberta.DentroDaJanela(agora) ? aberta : null;
    }

    private async Task EnviarAsync(
        Guid empresaId, Conversa destino, Mensagem mensagem, DateTime agora, ICollection<Guid> encerradas, CancellationToken ct)
    {
        mensagem.ReservarReenvio();
        string externoId;
        try
        {
            externoId = await resolvedorCanal.Obter(destino.Canal)
                .EnviarTextoAsync(destino.ContatoIdExterno, mensagem.Texto!, ct);
        }
        catch (WhatsAppCloudException ex) when (ex.Codigo == WhatsAppCloudException.CodigoForaDaJanela)
        {
            await ForaDaJanelaAsync(empresaId, destino, mensagem, agora, encerradas, ct);
            return;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger?.LogWarning(ex, "Reenvio: o canal recusou a mensagem {MensagemId}.", mensagem.Id);
            mensagem.RegistrarFalhaEnvio(ClassificadorFalhaEnvio.Motivo(ex), ClassificadorFalhaEnvio.Classificar(ex), agora);
            return;
        }

        // #3815: o texto saiu. Se o eco chegou antes do id, a linha dele sai e esta fica Enviada; sem isso o índice único
        // recusaria o id, a mensagem seguiria "Falhou" e o serviço de fundo mandaria o mesmo texto de novo.
        mensagem.RegistrarReenviada(externoId);
        await conversaRepository.UnirComEcoAsync(mensagem, destino.ContatoIdExterno, destino.Id, ct, encerradas);
    }

    private async Task ForaDaJanelaAsync(
        Guid empresaId, Conversa conversa, Mensagem mensagem, DateTime agora, ICollection<Guid> encerradas, CancellationToken ct)
    {
        var modelo = (await configuracoes.GetOrDefaultAsync(empresaId)).ModeloRetomada;
        if (modelo is null || !conversa.Capacidades.AceitaModelo)
        {
            mensagem.RegistrarFalhaEnvio(MotivoForaDaJanela, TipoFalhaEnvio.Permanente, agora);
            return;
        }

        var jaEnviado = await conversaRepository.ExisteAguardandoClienteAsync(empresaId, conversa.Canal,
            conversa.ContatoIdExterno, conversa.ClienteId, agora - IntervaloEntreModelos, ct);
        if (!jaEnviado)
        {
            try
            {
                var externoId = await EnviarRetomadaAsync(empresaId, conversa, modelo, agora, ct);
                var aviso = Mensagem.Saida(empresaId, conversa.Id, AutorMensagem.Sistema, agora,
                    TipoConteudoMensagem.Texto, $"[modelo {modelo.Nome}]", externoId);
                // #3815: o modelo já saiu; a conversa só é travada agora (contato primeiro, ordem em SaidaComEcoDoCelular).
                await conversaRepository.TravarContatoAsync(empresaId, conversa.ContatoIdExterno, ct);
                await conversaRepository.ObterPorIdComLockAsync(empresaId, conversa.Id, ct);
                await conversaRepository.AdicionarAsync(aviso, ct, encerradas);
                if (conversa.EstaAberta) conversa.RegistrarSaida(agora);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                logger?.LogWarning(ex, "Reenvio: o modelo de retomada falhou na mensagem {MensagemId}.", mensagem.Id);
                mensagem.RegistrarFalhaEnvio($"Fora da janela de 24 h e o modelo de retomada falhou: {ClassificadorFalhaEnvio.Motivo(ex)}",
                    TipoFalhaEnvio.Permanente, agora);
                return;
            }
        }

        mensagem.AguardarCliente(agora, MotivoAguardandoCliente);
    }

    private async Task<string> EnviarRetomadaAsync(Guid empresaId, Conversa conversa, ModeloRetomada modelo, DateTime agora, CancellationToken ct)
    {
        var canal = resolvedorCanal.Obter(conversa.Canal);
        IReadOnlyList<string> parametros = [NomesDeContato.PrimeiroNome(conversa.ContatoNome, "cliente")];
        if (!await catalogo.UsaModelosLocaisAsync(empresaId, ct))
            return await canal.EnviarModeloAsync(conversa.ContatoIdExterno, modelo.Nome, modelo.Idioma, parametros, ct);

        // #3415: a mensagem padrão local segue as regras do envio manual; vale a entrada mais recente do contato.
        var local = await EnviarModeloConversaUseCase.ModeloDeRetomadaAsync(catalogo, empresaId, modelo, ct);
        var aberta = await conversaRepository.ObterAbertaPorContatoAsync(empresaId, conversa.Canal, conversa.ContatoIdExterno, ct);
        EnviarModeloConversaUseCase.GarantirJanelaDoModeloLocal(
            MaisRecente(conversa.UltimaMensagemEntradaEm, aberta?.UltimaMensagemEntradaEm), agora);
        await EnviarModeloConversaUseCase.GarantirSemPedidoDeOptOutAsync(conversaRepository, conversa, ct);
        if (aberta is not null && aberta.Id != conversa.Id)
            await EnviarModeloConversaUseCase.GarantirSemPedidoDeOptOutAsync(conversaRepository, aberta, ct);
        var texto = EnviarModeloConversaUseCase.TextoDoModelo(local, parametros);
        if (texto.Length > Mensagem.TextoTamanhoMaximo)
            throw new UseCaseValidationException("A mensagem padrão de retomada preenchida excede o tamanho máximo da mensagem.");
        return await canal.EnviarTextoAsync(conversa.ContatoIdExterno, texto, ct);
    }

    private static DateTime? MaisRecente(DateTime? a, DateTime? b) => a is null ? b : b is null ? a : a > b ? a : b;
}

/// <summary>Mensagem inexistente, de outra conversa ou de outra empresa: 404.</summary>
public sealed class MensagemNaoEncontradaException(Guid mensagemId)
    : Exception($"Mensagem {mensagemId} não encontrada.")
{
    public Guid MensagemId { get; } = mensagemId;
}
