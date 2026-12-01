using EasyStock.Application.Events.Atendimento;
using EasyStock.Application.Ports.Output.Integration;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;

namespace EasyStock.Application.UseCases.Atendimento.Inbox;

public sealed record EncerramentoNoturnoResultado(int Encerradas, IReadOnlyDictionary<Guid, int> PorEmpresa);

/// <summary>
/// Rotina de um dia para o outro: encerra a conversa aberta que ficou 24 h sem mensagem nenhuma (nem do cliente, nem da
/// loja), isto é, com a janela do canal vencida e ninguém atendendo, para a tela mostrar só o que ainda importa. Pedido em
/// andamento segura a conversa (filtro do repositório). Nova mensagem do contato abre outra conversa (S05), e a dona pode
/// reabrir. Encerra sem despedida: fora da janela o texto livre nem sairia. Cross-tenant: o host liga o bypass de RLS.
/// </summary>
public sealed class EncerrarConversasVencidasUseCase(
    IConversaRepository conversas, IUnitOfWork unitOfWork, TimeProvider relogio, IPublicadorEventoIntegracao? publicador = null)
{
    public const int LotePadrao = 200;
    public const int HorasSemMensagem = 24;
    public const string TextoNota = "Encerrada à noite: sem mensagem há mais de 24 h. Uma nova mensagem do cliente abre outra conversa.";

    public async Task<EncerramentoNoturnoResultado> ExecuteAsync(CancellationToken ct = default)
    {
        var porEmpresa = new Dictionary<Guid, int>();
        var tentadas = new HashSet<Guid>();
        while (!ct.IsCancellationRequested)
        {
            var corte = relogio.GetUtcNow().UtcDateTime.AddHours(-HorasSemMensagem);
            var lote = (await conversas.ListarVencidasParaEncerrarAsync(corte, LotePadrao, ct))
                .Where(c => tentadas.Add(c.ConversaId)).ToList(); // a que a regra recusou sob trava não entra em laço
            if (lote.Count == 0) break;

            foreach (var item in lote)
                if (await EncerrarAsync(item, ct))
                    porEmpresa[item.EmpresaId] = porEmpresa.GetValueOrDefault(item.EmpresaId) + 1;
        }
        return new EncerramentoNoturnoResultado(porEmpresa.Values.Sum(), porEmpresa);
    }

    /// <summary>A lista pode estar velha: sob a trava da conversa a regra é lida de novo, com o relógio de agora.</summary>
    private Task<bool> EncerrarAsync(ConversaVencida item, CancellationToken ct) =>
        unitOfWork.ExecuteInTransactionSemRetryAsync(async token =>
        {
            var agora = relogio.GetUtcNow().UtcDateTime;
            var conversa = await conversas.ObterPorIdComLockAsync(item.EmpresaId, item.ConversaId, token);
            if (conversa is null || !Vencida(conversa, agora)) return false;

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
