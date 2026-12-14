using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Domain.Defaults;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Entities.Storefront;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Domain.Enums.Storefront;

namespace EasyStock.Application.Services.Atendimento;

/// <summary>
/// #3683: cliente que abre conversa com a loja fechada deixa um lembrete interno para a equipe retomar na abertura
/// (<see cref="TipoLembrete.LojaFechadaRetomar"/>), um por conversa e período fechado. Conversa que já estava aberta fica
/// com o lembrete de cliente sem resposta, que conta os minutos de loja aberta. O índice <c>(empresa, tipo, referência)</c>
/// recusa o repetido. Não fala com o cliente e não grava: o commit é de quem chama.
/// </summary>
public sealed class LembreteDeLojaFechada(ILembreteRepository lembretes, IExpedienteLojaRepository expedientes)
{
    /// <summary>{conversaId:N}:{yyyyMMddHHmm} com o instante da próxima abertura em UTC: 45 caracteres, teto de 64.</summary>
    public static string Referencia(Guid conversaId, DateTime instanteUtc) =>
        $"{conversaId:N}:{instanteUtc:yyyyMMddHHmm}";

    /// <summary>
    /// Loja fechada agora (na mão ou fora do turno cadastrado)? Se sim, garante o lembrete do período. Sem cadastro vale
    /// o horário padrão. Devolve se a loja está fechada.
    /// </summary>
    public async Task<bool> RegistrarAsync(Guid empresaId, Conversa conversa, DateTime agora, CancellationToken ct = default)
    {
        var loja = await expedientes.GetByEmpresaIdAsync(empresaId, ct) ?? ExpedienteLoja.CriarPadrao(empresaId);
        var manual = loja.ControleManual == ControleManualLoja.ForcarFechada;
        if (!manual && !loja.FechadaNoHorarioConfigurado(agora)) return false;

        var (instante, venceEm) = InstanteDoPeriodo(loja, manual, agora);
        var referencia = Referencia(conversa.Id, instante);
        var existentes = await lembretes.ListarAutomaticosExistentesAsync(
            TipoLembrete.LojaFechadaRetomar, [(empresaId, referencia)], ct);
        if (existentes.Count > 0) return true;

        var nome = NomesDeContato.PrimeiroNome(conversa.ContatoNome) ?? "O cliente";
        await lembretes.AddAsync(Lembrete.Automatico(empresaId, TipoLembrete.LojaFechadaRetomar, referencia,
            $"{nome} escreveu com a loja fechada; retome na abertura", agora, conversaId: conversa.Id, venceEm: venceEm), ct);
        return true;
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
