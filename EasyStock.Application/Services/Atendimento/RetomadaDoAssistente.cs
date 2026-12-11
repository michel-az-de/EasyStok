using EasyStock.Application.UseCases.Atendimento;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Entities.Storefront;
using EasyStock.Domain.Enums.Atendimento;
using Microsoft.Extensions.Configuration;

namespace EasyStock.Application.Services.Atendimento;

/// <summary>
/// #3068: prazo que a equipe tem para responder antes de o Assistente retomar a conversa. Configuração em
/// <c>Atendimento:RetomadaAssistente</c>; <see cref="Segundos"/> zero ou negativo desliga a retomada. #3412: o padrão
/// é 5 min, o mesmo do prazo de primeira resposta padrão, mas sem depender dele; com 60 s a conversa ia e voltava.
/// </summary>
public sealed class RetomadaAssistenteOptions
{
    public const string Secao = "Atendimento:RetomadaAssistente";
    public const int PadraoSegundos = 300;
    public const int PadraoVarreduraSegundos = 15;
    public const int PadraoJanelaMinutos = 30;

    public int Segundos { get; set; } = PadraoSegundos;

    /// <summary>Intervalo da varredura que procura conversa parada com a equipe.</summary>
    public int VarreduraSegundos { get; set; } = PadraoVarreduraSegundos;

    /// <summary>Espera máxima que a varredura ainda retoma; além dela a conversa é velha e fica com a equipe.</summary>
    public int JanelaMinutos { get; set; } = PadraoJanelaMinutos;

    public TimeSpan Prazo => TimeSpan.FromSeconds(Math.Max(0, Segundos));
    public TimeSpan Janela => TimeSpan.FromMinutes(Math.Max(0, JanelaMinutos));

    public void Ler(IConfiguration configuracao)
    {
        var secao = configuracao.GetSection(Secao);
        if (int.TryParse(secao[nameof(Segundos)], out var segundos)) Segundos = segundos;
        if (int.TryParse(secao[nameof(VarreduraSegundos)], out var varredura)) VarreduraSegundos = varredura;
        if (int.TryParse(secao[nameof(JanelaMinutos)], out var janela)) JanelaMinutos = janela;
    }
}

/// <summary>
/// #3068: quando a conversa que está com a equipe volta ao Assistente por tempo. Uma regra só, usada pelo turno: a
/// varredura só indica candidatas. Volta quando o cliente espera (escreveu e ninguém respondeu, ou o robô passou a
/// conversa para a equipe) há mais que o prazo, sem resposta humana depois da última mensagem dele, uma vez por mensagem.
/// </summary>
public static class RetomadaDoAssistente
{
    public const string PrefixoNota = "Assistente retomou: ";

    /// <summary>Marca do bloco de orientação no prompt do turno, para o teste e para quem lê o histórico.</summary>
    public const string MarcaNoPrompt = "Retomada do atendimento";

    public static string Nota(TimeSpan prazo, string? motivoAnterior) =>
        $"{PrefixoNota}a equipe não respondeu em {prazo.TotalSeconds:0} s"
        + (string.IsNullOrWhiteSpace(motivoAnterior) ? "." : $" (estava com a equipe por: {motivoAnterior}).");

    /// <summary>
    /// A entrada do cliente que ficou sem resposta da equipe além do prazo; nulo quando não cabe retomar.
    /// <paramref name="historico"/> vem em ordem de envio, como o turno o carrega.
    /// #3722: com a loja fechada no horário cadastrado (<paramref name="expediente"/>) a equipe não está; a conversa segue com ela.
    /// </summary>
    public static Mensagem? EntradaSemResposta(
        Conversa conversa, IReadOnlyList<Mensagem> historico, DateTime agora, TimeSpan prazo, ExpedienteLoja? expediente = null)
    {
        if (prazo <= TimeSpan.Zero || conversa.Situacao != SituacaoConversa.Assumida || !conversa.TemAgente)
            return null;
        if (expediente?.FechadaNoHorarioConfigurado(agora) == true)
            return null;

        var indice = -1;
        for (var i = historico.Count - 1; i >= 0 && indice < 0; i--)
            if (EhEntradaQueEsperaResposta(historico[i])) indice = i;
        if (indice < 0) return null;

        var entrada = historico[indice];
        if (conversa.RetomadaPorTempoDecidida(entrada.Id)) return null;

        // #2833: a apagada para todos não é resposta: o cliente não a vê mais e continua esperando.
        var depois = historico.Skip(indice + 1).Where(m => m.Status != StatusMensagem.Falhou && m.ApagadaEm is null).ToList();
        if (depois.Any(m => m.Autor.EhHumanoDaEmpresa())) return null;
        // #3721: evento ou encomenda grande fica com a equipe; o robô não responde ao cliente por tempo. #3728: vale também
        // quando a escalada veio do modelo (motivo livre) ou quando o cliente escreveu de novo depois dela.
        if (depois.Any(EhEscaladaDeEvento) || GuardaRespostaAgente.PedidoDeEventoOuGrande(PedidoDoCliente.Montar(historico))) return null;

        // Resposta do robô sem escalada depois dela: o cliente foi atendido e a equipe só assumiu a conversa.
        var escalada = depois.Any(m => m.Autor == AutorMensagem.Sistema
            && m.Texto?.StartsWith(EscalarConversaUseCase.PrefixoMotivo, StringComparison.Ordinal) == true);
        if (depois.Any(m => m.Autor == AutorMensagem.Agente) && !escalada) return null;

        // O relógio é o da última atividade: fala de gente ou do robô, nota com autor (reabertura feita pela equipe) e,
        // pela conversa, qualquer entrada ou saída gravada. Aviso automático no meio só adia a retomada.
        var ultimaFala = historico.Skip(indice)
            .Where(m => m.Status != StatusMensagem.Falhou && (m.Autor != AutorMensagem.Sistema || m.EnviadaPorUsuarioId is not null))
            // #2833: apagar para todos também é atividade: quem apagou está corrigindo e tem o prazo inteiro.
            .Max(m => m.ApagadaEm ?? m.EnviadaEm);
        // Assumir e transferir não gravam mensagem, mas movem a última atividade da conversa: quem acabou de pegar
        // o atendimento tem o prazo inteiro.
        if (conversa.UltimaMensagemEm > ultimaFala) ultimaFala = conversa.UltimaMensagemEm;
        return agora - ultimaFala >= prazo ? entrada : null;
    }

    private static bool EhEscaladaDeEvento(Mensagem m) =>
        m.Autor == AutorMensagem.Sistema && m.Texto?.Contains(GuardaRespostaAgente.MotivoEventoOuEncomenda, StringComparison.Ordinal) == true;

    /// <summary>
    /// Reação, figurinha, vídeo e mensagem sem suporte chegam como <see cref="TipoConteudoMensagem.Outro"/>, e o toque em
    /// botão de ação (<see cref="RoteadorAcoesBotao.Prefixo"/>) é resolvido sem o robô: o fluxo normal não os leva ao
    /// robô, e aqui eles não contam como cliente esperando. A consulta da varredura (<c>RetomadasPendentesQuery</c>) usa
    /// o mesmo corte.
    /// </summary>
    public static bool EhEntradaQueEsperaResposta(Mensagem mensagem) =>
        mensagem.Autor == AutorMensagem.Cliente && mensagem.TipoConteudo != TipoConteudoMensagem.Outro
        && mensagem.BotaoId?.StartsWith(RoteadorAcoesBotao.Prefixo, StringComparison.Ordinal) != true;

    /// <summary>
    /// Orientação do turno retomado. Sem futuro sobre a equipe ("a equipe vai..."): a guarda da resposta barra promessa de
    /// encaminhamento que nenhuma ferramenta do turno sustenta, e a escalada já aconteceu antes.
    /// </summary>
    public static string Orientacao(TimeSpan prazo) =>
        $"\n\n{MarcaNoPrompt}: a conversa voltou para você porque o atendimento interno não respondeu em {prazo.TotalSeconds:0} segundos; isso é interno e o cliente não deve ler nada sobre isso. "
        + "O cliente continua esperando. Responda agora à última mensagem dele. Se ela trouxer um pedido, uma dúvida ou a "
        + "confirmação de algo que foi pedido a ele, diga em uma frase que anotou e que você segue com ele por aqui, sem citar equipe nem dona, "
        + "resolva o que as ferramentas permitirem e peça só o dado que falta. Se for só um cumprimento, responda com cordialidade em "
        + "uma frase e pergunte em que pode ajudar, sem retomar por conta própria o assunto que estava com a equipe. "
        // #3111: o motivo anterior e o aviso de frete do dossiê podem estar velhos, e a guarda barra o que não vem de ferramenta.
        + "O motivo pelo qual a conversa estava com a equipe, as notas internas e as mensagens automáticas podem estar "
        + "desatualizados: não repita nada deles ao cliente. Sem uma ferramenta deste turno mostrar, não afirme nada como combinado ou "
        + "acertado sobre frete, taxa ou entrega, nem cite valor, prazo ou gratuidade de frete. "
        + "Não use escalar_para_dona nem encaminhar_para_responsavel de novo pelo mesmo motivo, e não diga que a equipe vai responder, "
        + "ligar ou resolver, nem dê prazo. Se o assunto depender só da equipe (dinheiro, cancelamento, reclamação), acolha, anote o "
        + "que o cliente quer com registrar_nota quando a ferramenta existir e continue disponível.";
}
