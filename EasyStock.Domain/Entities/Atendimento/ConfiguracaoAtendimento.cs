namespace EasyStock.Domain.Entities.Atendimento;

/// <summary>
/// Configuração do atendimento por WhatsApp de UMA empresa (ADR-0050): prazos, tempo de preparo padrão,
/// modelo de retomada e fecho do canhoto. <see cref="EmpresaId"/> é a chave primária:
/// uma linha por tenant, criada sob demanda (ver <see cref="CriarPadrao"/>) — <c>GET</c> sem
/// registro persistido devolve o padrão em memória, nunca 404.
/// </summary>
public class ConfiguracaoAtendimento
{
    public Guid EmpresaId { get; set; }

    public string MensagemForaArea { get; set; } = "Por enquanto a gente só entrega em algumas regiões.";

    /// <summary>Minutos de respiro do prazo do checkout.</summary>
    public int RespiroMinutos { get; set; } = 40;

    public int TempoPreparoPadraoMinutos { get; set; } = 60;

    public const int SlaRespostaPadraoMinutos = 5;
    public const int SlaRespostaMinimoMinutos = 1;
    public const int SlaRespostaMaximoMinutos = 240;

    /// <summary>
    /// Prazo de primeira resposta da loja (#1427): minutos que o cliente pode esperar depois de falar por
    /// último. Um só por loja, não por canal. Estourado, o cartão pisca no console e nasce o lembrete
    /// <c>ClienteSemResposta</c>. Console e avaliador pausam a contagem fora do expediente.
    /// </summary>
    public int SlaRespostaMinutos { get; set; } = SlaRespostaPadraoMinutos;

    /// <summary>Carimbo do status de integração (S01/S03) — nulo até o webhook confirmar.</summary>
    public DateTime? WebhookVerificadoEm { get; set; }
    public DateTime? UltimaMensagemRecebidaEm { get; set; }

    public const int ModeloNomeTamanhoMaximo = 512;
    public const string IdiomaModeloPadrao = "pt_BR";

    /// <summary>
    /// S58 (#1391): modelo aprovado na Meta que reabre a conversa quando a janela de 24 h venceu. Precisa ter
    /// exatamente uma variável no corpo, o primeiro nome do cliente. Nulo: sem retomada.
    /// </summary>
    public string? ModeloRetomadaNome { get; private set; }
    public string ModeloRetomadaIdioma { get; private set; } = IdiomaModeloPadrao;

    public ModeloRetomada? ModeloRetomada =>
        ModeloRetomadaNome is null ? null : new ModeloRetomada(ModeloRetomadaNome, ModeloRetomadaIdioma);

    public DateTime CriadoEm { get; set; }
    public DateTime AlteradoEm { get; set; }

    public static ConfiguracaoAtendimento CriarPadrao(Guid empresaId)
    {
        var agora = DateTime.UtcNow;
        return new ConfiguracaoAtendimento
        {
            EmpresaId = empresaId,
            CriadoEm = agora,
            AlteradoEm = agora
        };
    }

    public void Atualizar(
        string? mensagemForaArea,
        int? respiroMinutos,
        int? tempoPreparoPadraoMinutos,
        int? slaRespostaMinutos = null)
    {
        if (respiroMinutos is < 0)
            throw new ArgumentOutOfRangeException(nameof(respiroMinutos), "RespiroMinutos não pode ser negativo.");
        if (tempoPreparoPadraoMinutos is <= 0)
            throw new ArgumentOutOfRangeException(nameof(tempoPreparoPadraoMinutos), "TempoPreparoPadraoMinutos deve ser maior que zero.");
        if (slaRespostaMinutos is < SlaRespostaMinimoMinutos or > SlaRespostaMaximoMinutos)
            throw new ArgumentOutOfRangeException(nameof(slaRespostaMinutos),
                $"SlaRespostaMinutos deve ficar entre {SlaRespostaMinimoMinutos} e {SlaRespostaMaximoMinutos}.");

        if (!string.IsNullOrWhiteSpace(mensagemForaArea)) MensagemForaArea = mensagemForaArea.Trim();
        if (respiroMinutos.HasValue) RespiroMinutos = respiroMinutos.Value;
        if (tempoPreparoPadraoMinutos.HasValue) TempoPreparoPadraoMinutos = tempoPreparoPadraoMinutos.Value;
        if (slaRespostaMinutos.HasValue) SlaRespostaMinutos = slaRespostaMinutos.Value;
        AlteradoEm = DateTime.UtcNow;
    }

    /// <summary>S58: nome vazio desliga a retomada. O nome segue o formato da Meta (minúsculas, dígitos e _).</summary>
    public void DefinirModeloRetomada(string? nome, string? idioma)
    {
        var limpo = string.IsNullOrWhiteSpace(nome) ? null : nome.Trim();
        if (limpo is not null && (limpo.Length > ModeloNomeTamanhoMaximo || !limpo.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_')))
            throw new RegraDeDominioVioladaException("Nome do modelo deve usar só letras minúsculas, dígitos e _ (formato da Meta).");
        ModeloRetomadaNome = limpo;
        ModeloRetomadaIdioma = string.IsNullOrWhiteSpace(idioma) ? IdiomaModeloPadrao : idioma.Trim();
        AlteradoEm = DateTime.UtcNow;
    }
    public const int FraseFechoCanhotoTamanhoMaximo = 60;

    /// <summary>#2937: frase que fecha o canhoto em imagem mandado à cliente (ex.: "Boa massa!"). Nula: sem fecho.</summary>
    public string? FraseFechoCanhoto { get; private set; }

    /// <summary>#2937: nulo mantém; vazio tira o fecho. Uma linha curta, que cabe na faixa do canhoto.</summary>
    public void DefinirFraseFechoCanhoto(string? frase)
    {
        if (frase is null) return;
        var limpa = frase.Trim();
        if (limpa.Length > FraseFechoCanhotoTamanhoMaximo || limpa.Contains(Convert.ToChar(10)) || limpa.Contains(Convert.ToChar(13)))
            throw new RegraDeDominioVioladaException(
                $"A frase de fecho tem de caber em uma linha de até {FraseFechoCanhotoTamanhoMaximo} caracteres.");
        FraseFechoCanhoto = Vazio(limpa);
        AlteradoEm = DateTime.UtcNow;
    }

    private static string? Vazio(string texto) => texto.Length == 0 ? null : texto;

    /// <summary>Avisos da operação para a dona e o gerente (#2096). Linha antiga sem o documento lê o padrão.</summary>
    public AvisosOperacao Avisos { get; private set; } = AvisosOperacao.Padrao;

    public void DefinirAvisos(AvisosOperacao avisos)
    {
        ArgumentNullException.ThrowIfNull(avisos);
        Avisos = avisos.Validado();
        AlteradoEm = DateTime.UtcNow;
    }

    public const string PersonaAssistentePadrao = "Baba";
    public const int PersonaAssistenteTamanhoMaximo = 40;
    public static readonly TimeOnly HumanoDasPadrao = new(8, 0);
    public static readonly TimeOnly HumanoAtePadrao = new(19, 0);

    /// <summary>#3900: nome com que a assistente se apresenta (1 a 40 caracteres, sem acento na marca).</summary>
    public string PersonaAssistente { get; private set; } = PersonaAssistentePadrao;

    /// <summary>#3900: janela do dia em que há gente da loja para assumir; fora dela a assistente avisa.</summary>
    public TimeOnly HumanoDas { get; private set; } = HumanoDasPadrao;
    public TimeOnly HumanoAte { get; private set; } = HumanoAtePadrao;

    public void DefinirAssistente(string persona, TimeOnly das, TimeOnly ate, DateTime agora)
    {
        var limpa = persona?.Trim();
        if (string.IsNullOrEmpty(limpa) || limpa.Length > PersonaAssistenteTamanhoMaximo)
            throw new RegraDeDominioVioladaException(
                $"A persona da assistente precisa ter de 1 a {PersonaAssistenteTamanhoMaximo} caracteres.");
        if (das >= ate)
            throw new RegraDeDominioVioladaException("O início do atendimento humano tem de ser antes do fim.");
        PersonaAssistente = limpa;
        HumanoDas = das;
        HumanoAte = ate;
        AlteradoEm = agora;
    }

    public void RegistrarWebhookVerificado(DateTime quando) => WebhookVerificadoEm = quando;

    public void RegistrarMensagemRecebida(DateTime quando) => UltimaMensagemRecebidaEm = quando;
}

/// <summary>S58: modelo aprovado que reabre a conversa fora da janela de 24 h.</summary>
public sealed record ModeloRetomada(string Nome, string Idioma);
