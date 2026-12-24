using System.Globalization;
using EasyStock.Application.Ports.Output.Ai;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Services.Atendimento;
using EasyStock.Application.Services.Atendimento.Assistente;
using EasyStock.Application.UseCases.Atendimento.Comanda;
using EasyStock.Application.UseCases.FeatureFlags;
using EasyStock.Domain.Defaults;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Domain.Exceptions.Storefront;

namespace EasyStock.Application.UseCases.Atendimento.Assistente;

public enum DesfechoTurno
{
    /// <summary>Nada a fazer (portão fechado ou turno inexistente); o turno devido foi limpo.</summary>
    Ignorado,
    /// <summary>Mídia do cliente ainda sem texto: o turno volta daqui a pouco.</summary>
    Reagendado,
    /// <summary>A assistente redigiu uma resposta e ela ficou como rascunho para a equipe.</summary>
    Rascunho,
    Silencio,
    /// <summary>A pessoa da equipe foi chamada (pela assistente ou pela guarda).</summary>
    HumanoChamado,
    /// <summary>Falha técnica: a pessoa foi chamada, sem frase pronta.</summary>
    Falha
}

public sealed record ResultadoTurnoDaConversa(DesfechoTurno Desfecho, string Motivo);

/// <summary>
/// #3900, modo sombra: roda UM turno da assistente numa conversa. Nunca cria <see cref="Mensagem"/>, nunca chama o canal e
/// nunca grava pedido ou cobrança: o resultado é só o <see cref="EstadoAssistenteConversa"/> (rascunho, propostas, pessoa chamada)
/// e, quando preciso, a escalada pelo <see cref="IEscaladorConversa"/>.
/// </summary>
public sealed class ExecutarTurnoAssistenteUseCase(
    IEstadoAssistenteConversaRepository estados,
    ITenantFeatureFlagRepository flags,
    IConversaRepository conversas,
    IConfiguracaoAtendimentoRepository configuracoes,
    IClienteRepository clientes,
    IConsultasAssistente consultas,
    IAgenteLlmClient llm,
    LacoAssistente laco,
    FabricaFerramentasAssistenteSombra fabrica,
    IEscaladorConversa escalador,
    IUnitOfWork unitOfWork,
    TimeProvider tempo)
{
    public const int MensagensDoHistorico = 30;
    public static readonly TimeSpan PrazoDaMidia = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan EsperaDaMidia = TimeSpan.FromSeconds(20);

    public const string MotivoMidia = "Assistente: mídia que não consegui ler";
    public const string MotivoFalha = "Assistente: não consegui responder";
    public const string MotivoValor = "Assistente: valor sem origem na resposta";

    public async Task<ResultadoTurnoDaConversa> ExecuteAsync(Guid empresaId, Guid conversaId, CancellationToken ct)
    {
        var estado = await estados.ObterAsync(empresaId, conversaId, ct);
        if (estado?.TurnoDevidoEm is null)
            return new ResultadoTurnoDaConversa(DesfechoTurno.Ignorado, "sem turno devido");

        var agora = tempo.GetUtcNow().UtcDateTime;
        var motivoDoPortao = await MotivoDeNaoResponderAsync(empresaId, conversaId, ct);
        if (motivoDoPortao.Motivo is not null)
            return await EncerrarAsync(estado, agora, DesfechoTurno.Ignorado, motivoDoPortao.Motivo);

        var conversa = motivoDoPortao.Conversa!;
        var mensagens = await conversas.ListarMensagensAsync(empresaId, conversaId, null, MensagensDoHistorico, ct);
        if (EquipeRespondeuDepoisDaEscalada(estado, mensagens))
            estado.Retomar(agora);
        if (!estado.PodeResponder)
            return await EncerrarAsync(estado, agora, DesfechoTurno.Ignorado, "assistente parada nesta conversa");

        var ultima = mensagens.LastOrDefault(m => m.Autor != AutorMensagem.Sistema);
        if (ultima is null || ultima.Autor != AutorMensagem.Cliente)
            return await EncerrarAsync(estado, agora, DesfechoTurno.Ignorado, "a última mensagem não é do cliente");

        if (MidiaSemTexto(ultima))
        {
            if (!ultima.MidiaFalhou && agora - ultima.EnviadaEm < PrazoDaMidia)
            {
                estado.AdiarTurno(agora + EsperaDaMidia, agora);
                await unitOfWork.CommitAsync();
                return new ResultadoTurnoDaConversa(DesfechoTurno.Reagendado, "mídia ainda sem texto");
            }

            return await ChamarPessoaAsync(estado, conversa, MotivoMidia, agora, DesfechoTurno.HumanoChamado, "mídia sem texto legível", ct);
        }

        if (!await llm.DisponivelAsync(empresaId, ct))
            return await ChamarPessoaAsync(estado, conversa, MotivoFalha, agora, DesfechoTurno.Falha, "provedor de IA indisponível", ct);

        CardapioDaComandaResult cardapio;
        try
        {
            cardapio = await consultas.CardapioAsync(empresaId, ct);
        }
        catch (StorefrontNaoEncontradoException)
        {
            return await ChamarPessoaAsync(estado, conversa, MotivoFalha, agora, DesfechoTurno.Falha, "sem vitrine ativa", ct);
        }

        var itens = CardapioParaPrompt.De(cardapio);
        var configuracao = await configuracoes.GetOrDefaultAsync(empresaId);
        var agoraDaLoja = TimeZoneInfo.ConvertTime(new DateTimeOffset(agora, TimeSpan.Zero), OperacionalFuso.Zona);
        var system = PromptAssistente.Montar(new ContextoPromptAssistente(
            configuracao.PersonaAssistente, cardapio.TituloPublico, configuracao.HumanoDas, configuracao.HumanoAte, agoraDaLoja,
            itens, await FichaDoClienteAsync(empresaId, conversa, ct), estado.PropostasJson));

        var executor = fabrica.ParaConversa(new ContextoFerramentasAssistente(
            empresaId, conversa, estado, itens, agoraDaLoja, configuracao.HumanoDas, configuracao.HumanoAte, configuracao.SlaRespostaMinutos));
        var turno = await laco.ExecutarTurnoAsync(
            new RequisicaoTurnoAssistente(empresaId, system, Historico(mensagens), executor), ct);

        if (turno.FalhaTecnica is not null)
            return await ChamarPessoaAsync(estado, conversa, MotivoFalha, agora, DesfechoTurno.Falha, turno.FalhaTecnica, ct);
        if (turno.Silencio || string.IsNullOrWhiteSpace(turno.Resposta))
            return await EncerrarAsync(estado, agora, DesfechoTurno.Silencio, turno.Silencio ? "silêncio" : "sem resposta ao cliente");

        var conhecidos = itens.Select(i => i.Preco)
            .Concat(turno.Chamadas.SelectMany(c => GuardaDeValorAssistente.ValoresDeResultado(c.Resultado)))
            .Concat(GuardaDeValorAssistente.ValoresDeResultado(estado.PropostasJson))
            .ToList();
        if (GuardaDeValorAssistente.ValoresSemOrigem(turno.Resposta, conhecidos).Count > 0)
            return await ChamarPessoaAsync(estado, conversa, MotivoValor, agora, DesfechoTurno.HumanoChamado, "valor sem origem na resposta", ct);

        estado.GuardarRascunho(turno.Resposta, agora);
        var chamouPessoa = estado.HumanoChamadoEm is not null && turno.Chamadas.Any(c => c.Nome == FerramentasAssistente.ChamarHumano && !c.Erro);
        return await EncerrarAsync(estado, agora, chamouPessoa ? DesfechoTurno.HumanoChamado : DesfechoTurno.Rascunho, "rascunho guardado");
    }

    private async Task<(Conversa? Conversa, string? Motivo)> MotivoDeNaoResponderAsync(
        Guid empresaId, Guid conversaId, CancellationToken ct)
    {
        var ligadas = await flags.ListarAtivasAsync(empresaId, ct);
        if (!ligadas.Contains(FeatureCatalogo.AssistenteSombra, StringComparer.OrdinalIgnoreCase))
            return (null, "assistente desligada para a loja");

        var conversa = await conversas.ObterPorIdAsync(empresaId, conversaId, ct);
        if (conversa is null || conversa.EmpresaId != empresaId)
            return (null, "conversa não encontrada");
        if (!conversa.EstaAberta)
            return (null, "conversa encerrada");
        if (conversa.Canal != CanalConversa.WhatsApp)
            return (null, "canal que não é WhatsApp");

        return (conversa, null);
    }

    /// <summary>
    /// Pessoa chamada e a equipe escreveu depois: a conversa volta para a assistente no próximo turno do cliente.
    /// Conta autor humano da empresa, exceto mensagem programada; nota de Sistema não conta. LIMITE: recibo, aviso de cobrança e
    /// eco do celular também saem com autor Dona e nada os separa de uma resposta humana sem campo novo (migração).
    /// </summary>
    private static bool EquipeRespondeuDepoisDaEscalada(EstadoAssistenteConversa estado, IReadOnlyList<Mensagem> mensagens) =>
        estado.HumanoChamadoEm is { } chamadoEm
        && mensagens.Any(m => m.Autor.EhHumanoDaEmpresa() && !m.Programada && m.EnviadaEm > chamadoEm);

    /// <summary>Áudio ou imagem sem transcrição nem legenda utilizável.</summary>
    private static bool MidiaSemTexto(Mensagem m) =>
        m.TipoConteudo is TipoConteudoMensagem.Audio or TipoConteudoMensagem.Imagem && TextoDe(m) is null;

    internal static string? TextoDe(Mensagem m)
    {
        var texto = m.TipoConteudo == TipoConteudoMensagem.Audio && !string.IsNullOrWhiteSpace(m.Transcricao) ? m.Transcricao : m.Texto;
        return string.IsNullOrWhiteSpace(texto) ? null : texto.Trim();
    }

    internal static string Marca(Mensagem m) => m.TipoConteudo switch
    {
        TipoConteudoMensagem.Imagem => "[imagem]",
        TipoConteudoMensagem.Audio => "[áudio]",
        TipoConteudoMensagem.Documento => "[documento]",
        TipoConteudoMensagem.Localizacao => "[localização]",
        TipoConteudoMensagem.Botao => "[botão]",
        _ => "[mensagem]"
    };

    /// <summary>Cliente é user; equipe é assistant; nota interna e sistema ficam fora; papéis seguidos se fundem e o histórico começa pelo primeiro user.</summary>
    private static List<MensagemLlm> Historico(IReadOnlyList<Mensagem> mensagens)
    {
        var blocos = new List<(string Papel, string Texto)>();
        foreach (var m in mensagens.Where(m => m.Autor != AutorMensagem.Sistema))
        {
            var papel = m.Autor == AutorMensagem.Cliente ? MensagemLlm.Usuario : MensagemLlm.Assistente;
            var texto = TextoDe(m) ?? Marca(m);
            if (blocos.Count > 0 && blocos[^1].Papel == papel)
                blocos[^1] = (papel, blocos[^1].Texto + "\n" + texto);
            else
                blocos.Add((papel, texto));
        }

        return [.. blocos.SkipWhile(b => b.Papel != MensagemLlm.Usuario)
            .Select(b => new MensagemLlm(b.Papel, [new BlocoTextoLlm(b.Texto)]))];
    }

    /// <summary>Nome, endereços e resumo dos últimos pedidos, sem valores em reais (valor só vem do cardápio e das ferramentas).</summary>
    private async Task<ClientePrompt?> FichaDoClienteAsync(Guid empresaId, Conversa conversa, CancellationToken ct)
    {
        if (conversa.ClienteId is not { } clienteId) return null;
        var cliente = await clientes.GetByIdWithDetailsAsync(empresaId, clienteId);
        if (cliente is null) return null;

        var enderecos = cliente.Enderecos.Select(Endereco).Where(e => e.Length > 0).ToList();
        if (enderecos.Count == 0 && !string.IsNullOrWhiteSpace(cliente.Endereco)) enderecos.Add(cliente.Endereco.Trim());

        var pedidos = await consultas.UltimosPedidosAsync(empresaId, clienteId, ct);
        return new ClientePrompt(cliente.Nome, enderecos, [.. pedidos.Select(p =>
            string.Create(CultureInfo.InvariantCulture, $"{(p.AgendadoParaEm ?? p.CriadoEm):dd/MM/yyyy}, {p.ItensCount} item(ns), {p.Status}"))]);
    }

    private static string Endereco(ClienteEndereco e) => string.Join(", ",
        new[] { e.Logradouro, e.Numero, e.Complemento, e.Bairro, e.Cidade, e.Estado, e.Cep }.Where(p => !string.IsNullOrWhiteSpace(p)));

    /// <summary>
    /// Escala uma vez só (a ferramenta <c>chamar_humano</c> pode já ter escalado neste turno), marca a pessoa chamada e conclui.
    /// Conversa assumida: não escala nem marca, só conclui o turno (<see cref="EscaladaDaAssistente"/>).
    /// </summary>
    private async Task<ResultadoTurnoDaConversa> ChamarPessoaAsync(
        EstadoAssistenteConversa estado, Conversa conversa, string motivoDaEscalada, DateTime agora,
        DesfechoTurno desfecho, string motivo, CancellationToken ct)
    {
        if (!await EscaladaDaAssistente.ChamarEquipeAsync(escalador, estado, conversa, motivoDaEscalada, agora, ct))
            return await EncerrarAsync(estado, agora, DesfechoTurno.Ignorado, "conversa assumida pela equipe: a assistente não escala");

        return await EncerrarAsync(estado, agora, desfecho, motivo);
    }

    private async Task<ResultadoTurnoDaConversa> EncerrarAsync(EstadoAssistenteConversa estado, DateTime agora, DesfechoTurno desfecho, string motivo)
    {
        estado.ConcluirTurno(agora);
        await unitOfWork.CommitAsync();
        return new ResultadoTurnoDaConversa(desfecho, motivo);
    }
}
