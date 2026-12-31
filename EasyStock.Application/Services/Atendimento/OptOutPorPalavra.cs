using EasyStock.Application.Ports.Output.Atendimento;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;

namespace EasyStock.Application.Services.Atendimento;

/// <summary>
/// "SAIR", "PARAR" ou "STOP" sozinhos na mensagem (S38): revoga o marketing do canal de onde veio,
/// confirma ao cliente. Avisos do pedido (transacional) continuam.
/// </summary>
public sealed class OptOutPorPalavra(
    IConsentimentoContatoRepository consentimentos,
    IConversaRepository conversas,
    ResolvedorCanal canais,
    IUnitOfWork unitOfWork,
    ILogger<OptOutPorPalavra> logger,
    IOperacaoEventPublisher? eventos = null)
{
    public const string OrigemPalavra = "palavra_sair";
    public const string Confirmacao =
        "Pronto! Você não vai mais receber novidades por aqui. Avisos do seu pedido continuam chegando normalmente.";

    /// <summary>
    /// Deixa a revogação pronta para o commit de quem chama, junto com a mensagem do cliente (#4146). A confirmação sai depois
    /// dele, por <see cref="ConfirmarAsync"/>.
    /// </summary>
    /// <returns><c>true</c> quando era opt-out de cliente identificado, mesmo já revogado: cabe confirmar.</returns>
    public async Task<bool> RevogarAsync(Guid empresaId, Conversa conversa, string? texto, DateTime agoraUtc, CancellationToken ct = default)
    {
        if (!PoliticaConsentimento.EhPedidoDeOptOut(texto) || conversa.ClienteId is not { } clienteId)
            return false;

        var existentes = await consentimentos.ListarDoClienteAsync(empresaId, clienteId, ct);
        var marketing = existentes.FirstOrDefault(c => c.Canal == conversa.Canal && c.Finalidade == FinalidadeContato.Marketing);
        if (marketing is null)
            await consentimentos.AddAsync(ConsentimentoContato.Registrar(empresaId, clienteId, conversa.Canal,
                FinalidadeContato.Marketing, SituacaoConsentimento.Revogado, OrigemPalavra, agoraUtc), ct);
        else
            marketing.Alterar(SituacaoConsentimento.Revogado, OrigemPalavra, agoraUtc);

        return true;
    }

    public async Task ConfirmarAsync(Guid empresaId, Conversa conversa, DateTime agoraUtc, CancellationToken ct = default)
    {
        Mensagem saida;
        try
        {
            var id = await canais.Obter(conversa.Canal).EnviarTextoAsync(conversa.ContatoIdExterno, Confirmacao, ct);
            saida = Mensagem.Saida(empresaId, conversa.Id, AutorMensagem.Sistema, agoraUtc, TipoConteudoMensagem.Texto, Confirmacao, id);
        }
        catch (Exception ex)
        {
            // O consentimento já foi revogado: a confirmação é cortesia e não desfaz a revogação.
            logger.LogWarning(ex, "Opt-out gravado, mas a confirmação não saiu na conversa {ConversaId}.", conversa.Id);
            saida = Mensagem.Saida(empresaId, conversa.Id, AutorMensagem.Sistema, agoraUtc, TipoConteudoMensagem.Texto, Confirmacao);
            saida.RegistrarFalhaEnvio(ClassificadorFalhaEnvio.Motivo(ex), ClassificadorFalhaEnvio.Classificar(ex), saida.EnviadaEm);
        }

        // #3815: depois do envio, com a conversa travada; o eco que chegou antes completa a linha.
        // Já saiu: cancelar a requisição não pode descartar o registro.
        await unitOfWork.GravarSaidasAposEnvioAsync(conversas, conversa, [saida], saida.EnviadaEm, CancellationToken.None, eventos: eventos);
    }
}
