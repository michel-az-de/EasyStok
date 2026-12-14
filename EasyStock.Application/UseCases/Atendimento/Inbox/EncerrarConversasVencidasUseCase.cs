using EasyStock.Application.Events.Atendimento;
using EasyStock.Application.Ports.Output.Integration;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;

namespace EasyStock.Application.UseCases.Atendimento.Inbox;

/// <summary>
/// Rotina de um dia para o outro: encerra a conversa aberta que ficou 24 h sem mensagem nenhuma (nem do cliente, nem da
/// loja), isto é, com a janela do canal vencida e ninguém atendendo, para a tela mostrar só o que ainda importa. Pedido em
/// andamento segura a conversa (filtro do repositório). Nova mensagem do contato abre outra conversa (S05), e a dona pode
/// reabrir. Encerra sem despedida: fora da janela o texto livre nem sairia. Cross-tenant: o host lista com bypass de RLS e encerra uma a uma, cada uma num escopo com o tenant dela.
/// </summary>
public sealed class EncerrarConversasVencidasUseCase(
    IConversaRepository conversas, IUnitOfWork unitOfWork, TimeProvider relogio, IPublicadorEventoIntegracao? publicador = null)
{
    public const int LotePadrao = 200;
    public const int HorasSemMensagem = 24;
    public const string TextoNota = "Encerrada à noite: sem mensagem há mais de 24 h. Uma nova mensagem do cliente abre outra conversa.";

    /// <summary>Um lote das paradas há 24 h, de todas as empresas (exige bypass de RLS no escopo do chamador).</summary>
    public Task<IReadOnlyList<ConversaVencida>> ListarAsync(CancellationToken ct = default) =>
        conversas.ListarVencidasParaEncerrarAsync(relogio.GetUtcNow().UtcDateTime.AddHours(-HorasSemMensagem), LotePadrao, ct);

    /// <summary>A lista pode estar velha: sob a trava da conversa a regra é lida de novo, com o relógio de agora.</summary>
    /// <remarks>O chamador fixa o tenant da empresa do item no escopo: o filtro global do EF também vale na leitura travada.</remarks>
    public Task<bool> EncerrarAsync(ConversaVencida item, CancellationToken ct) =>
        unitOfWork.ExecuteInTransactionSemRetryAsync(async token =>
        {
            var agora = relogio.GetUtcNow().UtcDateTime;
            var conversa = await conversas.ObterPorIdComLockAsync(item.EmpresaId, item.ConversaId, token);
            if (conversa is null || !Vencida(conversa, agora)) return false;
            // #3765: a equipe pode ter vinculado um pedido entre a listagem e a trava.
            if (await conversas.TemPedidoEmAndamentoAsync(item.EmpresaId, conversa.Id, token)) return false;

            // A nota vai antes do carimbo: registrar saída em conversa encerrada é recusado.
            await conversas.AddMensagemAsync(
                Mensagem.Saida(item.EmpresaId, conversa.Id, AutorMensagem.Sistema, agora, TipoConteudoMensagem.Texto, TextoNota), token);
            conversa.Encerrar(agora);
            if (publicador is not null)
                await publicador.PublicarAsync(item.EmpresaId, ConversaEncerradaEvent.TipoEvento, "Conversa", conversa.Id,
                    new ConversaEncerradaEvent(conversa.Id, conversa.ClienteId, DespedidaNoConsole: true), ct: token);
            await unitOfWork.CommitAsync();
            return true;
        }, ct);

    private static bool Vencida(Conversa conversa, DateTime agora)
    {
        var corte = agora.AddHours(-HorasSemMensagem);
        return conversa.EstaAberta
            && conversa.UltimaMensagemEm < corte
            && (conversa.UltimaMensagemEntradaEm is null || conversa.UltimaMensagemEntradaEm < corte)
            && (!conversa.Capacidades.TemJanela || !conversa.DentroDaJanela(agora));
    }
}
