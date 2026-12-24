namespace EasyStock.Application.Ports.Output.Persistence
{
    public interface INotificacaoRepository
    {
        Task<Notificacao?> GetByIdAsync(Guid id);
        Task<(IEnumerable<Notificacao> Items, int TotalCount)> GetByEmpresaAsync(
            Guid empresaId,
            bool? lida = null,
            TipoAlertaEstoque? tipo = null,
            SeveridadeNotificacao? severidade = null,
            int page = 1,
            int pageSize = 20,
            Guid? usuarioId = null);
        Task<IEnumerable<Notificacao>> GetRecentesNaoLidasAsync(Guid empresaId, int limit = 5, Guid? usuarioId = null);
        Task<NotificacaoResumo> GetResumoAsync(Guid empresaId, Guid? usuarioId = null);
        /// <summary>
        /// Os alertas AUTOMÁTICOS de estoque da empresa (sem destinatário e sem mensagem do outbox: os avisos de caixa,
        /// de convite etc. que reusam o enum ficam de fora) que ainda valem para a deduplicação: não lidos, de qualquer
        /// idade, ou criados a partir de <paramref name="desdeUtc"/>. Uma consulta por rodada, não uma por item (#2016).
        /// </summary>
        Task<IReadOnlyList<AlertaAutomatico>> GetAlertasAutomaticosAsync(
            Guid empresaId, IReadOnlyCollection<TipoAlertaEstoque> tipos, DateTime desdeUtc, CancellationToken ct = default);

        /// <summary>Apaga alertas automáticos da empresa por id (condição resolvida). Devolve quantos saíram.</summary>
        Task<int> RemoverAlertasAsync(Guid empresaId, IReadOnlyCollection<Guid> ids, CancellationToken ct = default);

        /// <summary>
        /// Retenção (#2016): apaga os alertas automáticos de estoque da empresa que já cumpriram o papel, só dos
        /// <paramref name="tipos"/> dados: lidos e criados antes de <paramref name="lidosAntesDeUtc"/>, ou de qualquer
        /// estado criados antes de <paramref name="qualquerAntesDeUtc"/>. Devolve quantos saíram.
        /// </summary>
        Task<int> ExpurgarAlertasAutomaticosAsync(
            Guid empresaId, IReadOnlyCollection<TipoAlertaEstoque> tipos, DateTime lidosAntesDeUtc, DateTime qualquerAntesDeUtc,
            CancellationToken ct = default);
        Task<int> CountNaoLidasAsync(Guid empresaId, Guid? usuarioId = null);
        Task AddAsync(Notificacao notificacao);
        Task UpdateAsync(Notificacao notificacao);
        /// <summary>#3400: devolve os ids que esta chamada marcou, para o Desfazer do sino voltar só esses.</summary>
        Task<IReadOnlyList<Guid>> MarcarTodasComoLidasAsync(Guid empresaId, Guid? usuarioId = null);

        /// <summary>
        /// #3400: Desfazer do sino. Volta a não lidos só os avisos lidos entre <paramref name="ids"/> que são da empresa e
        /// da pessoa (os dela e os gerais, que voltam para a equipe toda, como a leitura valeu para todos). Escrita direta,
        /// fora da unidade de trabalho. Devolve quantos voltaram.
        /// </summary>
        Task<int> MarcarComoNaoLidasAsync(Guid empresaId, IReadOnlyCollection<Guid> ids, Guid usuarioId);

        /// <summary>
        /// #2258 (F1): marca como lidos os avisos do sino sobre caixa aberto (<c>CaixaAbertoEsquecido</c> e o
        /// <c>PrazoEstourado</c> de caixa) cuja abertura já tem fechamento posterior na mesma empresa/loja, para o sino
        /// não mostrar um caixa que já fechou. Acha a abertura pelo <c>RefEntidadeId</c> do evento ou, nos avisos
        /// antigos, pelo <c>aberturaId</c> do payload. <paramref name="empresaId"/> nulo varre todas (job, sob o bypass de
        /// RLS). Escrita direta, fora da unidade de trabalho. Devolve quantos avisos foram resolvidos.
        /// </summary>
        Task<int> ResolverAvisosDeCaixaFechadoAsync(Guid? empresaId = null, CancellationToken ct = default);
        /// <summary>
        /// #2303: marca como lidos os avisos do sino de <c>PrazoEstourado</c> de cliente sem resposta cujo lembrete
        /// (o <c>RefEntidadeId</c> do evento) não está mais aberto na mesma empresa: a dona respondeu, a conversa fechou ou
        /// o lembrete sumiu. <paramref name="empresaId"/> nulo varre todas (job, sob o bypass de RLS). Escrita direta,
        /// fora da unidade de trabalho. Devolve quantos avisos foram resolvidos.
        /// </summary>
        Task<int> ResolverAvisosDeClienteAtendidoAsync(Guid? empresaId = null, CancellationToken ct = default);
        /// <summary>
        /// #4049: marca como lidos os avisos ainda não lidos da empresa vindos de evento <c>AlertaOperacao</c> com o
        /// <paramref name="codigo"/> dado (<c>CodigosAviso</c>). Escrita direta, fora da unidade de trabalho. Devolve
        /// quantos avisos foram marcados.
        /// </summary>
        Task<int> MarcarAvisosDaOperacaoComoLidosAsync(Guid empresaId, string codigo, CancellationToken ct = default);
        Task DeleteAsync(Guid empresaId, Guid id);
    }

    /// <summary>Alerta automático já gravado, no mínimo que a deduplicação precisa.</summary>
    public sealed record AlertaAutomatico(Guid Id, TipoAlertaEstoque Tipo, Guid? ReferenciaId, bool Lida, DateTime CriadaEm);

    public record NotificacaoResumo
    {
        public int TotalNaoLidas { get; init; }
        public int Criticas { get; init; }
        public int Altas { get; init; }
        public int Medias { get; init; }
        public int Informativas { get; init; }
        public Dictionary<string, int> PorTipo { get; init; } = new();
    }
}
