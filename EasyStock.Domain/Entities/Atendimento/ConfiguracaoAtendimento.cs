using EasyStock.Domain.Enums.Atendimento;

namespace EasyStock.Domain.Entities.Atendimento;

/// <summary>
/// Configuração do atendimento por WhatsApp de UMA empresa (ADR-0050) — tom, autonomia do agente
/// (S06), saudações (S05) e tempo de preparo padrão. <see cref="EmpresaId"/> é a chave primária:
/// uma linha por tenant, criada sob demanda (ver <see cref="CriarPadrao"/>) — <c>GET</c> sem
/// registro persistido devolve o padrão em memória, nunca 404.
/// </summary>
public class ConfiguracaoAtendimento
{
    public Guid EmpresaId { get; set; }

    /// <summary>Tom curto para o system prompt do agente, ex.: "acolhedor, direto, sem gíria".</summary>
    public string Tom { get; set; } = "acolhedor, direto, sem gíria";

    public NivelSugestaoAtendimento NivelSugestao { get; set; } = NivelSugestaoAtendimento.Discreto;

    /// <summary>
    /// Enviada antes do agente, na primeira mensagem de uma conversa nova (S05). Sem link (#2544, D1): o Assistente
    /// conduz e oferece a comanda só a quem quer escolher sozinho. <c>{link}</c> no texto da loja ainda vira o cardápio.
    /// </summary>
    public string SaudacaoPrimeiroContato { get; set; } = SaudacaoPrimeiroContatoPadrao;

    /// <summary>Com <c>{nome}</c> — cliente já conhecido, identificado pelo telefone (S05). Sem link (#2544).</summary>
    public string SaudacaoRetorno { get; set; } = SaudacaoRetornoPadrao;

    public const string SaudacaoPrimeiroContatoPadrao = "Olá, {periodo}! Seja bem-vindo! Em que posso te ajudar?";
    public const string SaudacaoRetornoPadrao = "Olá, {nome}, {periodo}! Seja bem-vindo! Em que posso te ajudar?";

    // #3681 (R01): os padrões antigos, gravados nas lojas, passam a ser lidos como os novos (sem migração). Vão do
    // mais recente ao original (S05, #2898, migração 20261114042828_SaudacaoSemLinkDoCardapio).
    private static readonly string[] SaudacoesPrimeiroContatoAntigas =
    [
        "Oi! Aqui é a Casa da Baba.",
        "Oi! Seja bem-vindo(a) à Casa da Baba 🍝",
        "Oi! Seja bem-vindo(a) à Casa da Baba 🍝 Dá uma olhada no nosso cardápio: {link}"
    ];

    private static readonly string[] SaudacoesRetornoAntigas =
    [
        "Oi, {nome}! Que bom ter você de volta.",
        "Oi, {nome}! Que bom te ver de novo por aqui.",
        "Oi, {nome}! Que bom te ver de novo por aqui. Segue nosso cardápio: {link}"
    ];

    /// <summary>#3681: o molde da saudação de primeiro contato; qualquer padrão antigo gravado sai como o novo.</summary>
    public string MoldeSaudacaoPrimeiroContato() =>
        SaudacoesPrimeiroContatoAntigas.Contains(SaudacaoPrimeiroContato) ? SaudacaoPrimeiroContatoPadrao : SaudacaoPrimeiroContato;

    /// <summary>#3681: o molde da saudação de retorno; qualquer padrão antigo gravado sai como o novo.</summary>
    public string MoldeSaudacaoRetorno() =>
        SaudacoesRetornoAntigas.Contains(SaudacaoRetorno) ? SaudacaoRetornoPadrao : SaudacaoRetorno;

    /// <summary>Frase de espera enviada junto da saudação, antes do agente responder (RN-01).</summary>
    public string FraseEspera { get; set; } = FraseEsperaPadrao;

    /// <summary>#3379: o padrão gravado anuncia robô; a saudação não o manda. Só a frase escrita pela loja sai.</summary>
    public const string FraseEsperaPadrao = "Um instante, a Casa já responde.";

    public string MensagemForaArea { get; set; } = "Por enquanto a gente só entrega em algumas regiões.";

    public const int MoldeTamanhoMaximo = 500;
    /// <summary>
    /// Texto padrão gravado da escalada. Fica sem marcador para um rollback só de código (<c>vps-deploy.sh --rollback</c>)
    /// nunca mandar marcador ao cliente; a escalada padrão sai como <see cref="MensagemEscaladaHumana"/> (S68, #2597).
    /// </summary>
    public const string MensagemEscaladaPadrao = "Vou encaminhar sua mensagem para a equipe conferir e responder por aqui.";
    /// <summary>#3379, #3663: o que a cliente lê quando a conversa passa à equipe. Sem promessa de retorno e sem citar equipe ou dona: o aviso interno sai em silêncio.</summary>
    public const string MensagemEscaladaHumana = "Estou verificando isso para você.";
    /// <summary>#3663: o padrão de quem pediu uma pessoa: registra o pedido, sem oferecer cardápio e sem prazo.</summary>
    public const string MensagemEscaladaPediuPessoa = "Certo, deixei registrado que você quer falar com uma pessoa da loja.";
    /// <summary>#3663: quando o cliente escreve de novo e o texto da escalada seria idêntico à última fala: nem repete, nem cala.</summary>
    public const string MensagemEscaladaRepetida = "Continuo verificando isso para você.";
    /// <summary>#3682: dúvida de produto é, de fato, da cozinha; é a única categoria que a cita.</summary>
    public const string MensagemEscaladaCozinha = "Estou verificando com a cozinha.";
    public const string MensagemEscaladaCozinhaRepetida = "Continuo verificando com a cozinha.";

    /// <summary>#3663, #3682: a variante curta para o cliente que escreve de novo depois do aviso.</summary>
    public static string EscaladaRepetida(CategoriaEscalada? categoria = null) =>
        categoria == CategoriaEscalada.DuvidaProduto ? MensagemEscaladaCozinhaRepetida : MensagemEscaladaRepetida;

    /// <summary>Texto padrão gravado (default da coluna); por dizer "automático", sai como <see cref="MensagemEncaminhamentoHumana"/> (#3379).</summary>
    public const string MensagemEncaminhamentoPadrao =
        "Oi, {nome}! Eu sou o atendimento automático da Casa da Baba. Já passei sua mensagem para a responsável, que te responde por aqui.";
    public const string MensagemEncaminhamentoHumana = "Oi, {nome}! Recebi sua mensagem e já passei para {dona}, que te responde por aqui.";

    /// <summary>#2249: o que o robô diz ao passar a conversa de cliente para a equipe. Com <c>{nome}</c>.</summary>
    public string MensagemEscalada { get; private set; } = MensagemEscaladaPadrao;

    /// <summary>S68 (#2597): o molde que a escalada usa; o texto padrão gravado passa a citar a dona.</summary>
    /// <summary>#3663: quem pediu uma pessoa lê um fato, sem oferta nem prazo. O texto da loja vale em qualquer motivo.</summary>
    public string MoldeEscalada(string? motivo = null, CategoriaEscalada? categoria = null) =>
        MensagemEscalada != MensagemEscaladaPadrao ? MensagemEscalada
        : categoria == CategoriaEscalada.DuvidaProduto ? MensagemEscaladaCozinha
        : categoria == CategoriaEscalada.PediuPessoa || motivo?.Contains("pessoa", StringComparison.OrdinalIgnoreCase) == true ? MensagemEscaladaPediuPessoa
        : MensagemEscaladaHumana;

    /// <summary>#3682: a repetição só cita a cozinha no texto padrão; loja com texto próprio fica na variante neutra.</summary>
    public string MoldeEscaladaRepetida(CategoriaEscalada? categoria = null) =>
        EscaladaRepetida(MensagemEscalada != MensagemEscaladaPadrao ? null : categoria);

    /// <summary>#2249: o que o robô diz a quem não é cliente (fornecedor, pessoal) ao encaminhar à responsável. Com <c>{nome}</c>.</summary>
    public string MensagemEncaminhamento { get; private set; } = MensagemEncaminhamentoPadrao;

    /// <summary>#3379: o molde que o encaminhamento usa; o padrão gravado não se diz automático.</summary>
    public string MoldeEncaminhamento() =>
        MensagemEncaminhamento == MensagemEncaminhamentoPadrao ? MensagemEncaminhamentoHumana : MensagemEncaminhamento;

    /// <summary>#2249: vazio mantém o molde atual.</summary>
    public void DefinirMoldes(string? escalada, string? encaminhamento)
    {
        var escaladaLimpa = string.IsNullOrWhiteSpace(escalada) ? null : escalada.Trim();
        var encaminhamentoLimpo = string.IsNullOrWhiteSpace(encaminhamento) ? null : encaminhamento.Trim();
        if (escaladaLimpa?.Length > MoldeTamanhoMaximo || encaminhamentoLimpo?.Length > MoldeTamanhoMaximo)
            throw new RegraDeDominioVioladaException($"A mensagem passa de {MoldeTamanhoMaximo} caracteres.");
        if (escaladaLimpa is not null) MensagemEscalada = escaladaLimpa;
        if (encaminhamentoLimpo is not null) MensagemEncaminhamento = encaminhamentoLimpo;
        AlteradoEm = DateTime.UtcNow;
    }

    /// <summary>Minutos de respiro entre uma sugestão e outra do agente — evita insistência.</summary>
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

    /// <summary>
    /// Agente automático da loja. Nasce desligado (#1889, decisão do Felipe em 20/10/2026): a dona liga em
    /// Atendimento › Horários quando quiser que a IA responda sozinha.
    /// </summary>
    public bool Ativo { get; set; }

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

    /// <summary>#2957: modelo de IA escolhido para o atendimento; nulo segue o padrão da loja. Só coluna na S1.</summary>
    public Guid? ModeloIaId { get; private set; }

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
        string? tom,
        NivelSugestaoAtendimento? nivelSugestao,
        string? saudacaoPrimeiroContato,
        string? saudacaoRetorno,
        string? fraseEspera,
        string? mensagemForaArea,
        int? respiroMinutos,
        int? tempoPreparoPadraoMinutos,
        bool? ativo,
        int? slaRespostaMinutos = null)
    {
        if (respiroMinutos is < 0)
            throw new ArgumentOutOfRangeException(nameof(respiroMinutos), "RespiroMinutos não pode ser negativo.");
        if (tempoPreparoPadraoMinutos is <= 0)
            throw new ArgumentOutOfRangeException(nameof(tempoPreparoPadraoMinutos), "TempoPreparoPadraoMinutos deve ser maior que zero.");
        if (slaRespostaMinutos is < SlaRespostaMinimoMinutos or > SlaRespostaMaximoMinutos)
            throw new ArgumentOutOfRangeException(nameof(slaRespostaMinutos),
                $"SlaRespostaMinutos deve ficar entre {SlaRespostaMinimoMinutos} e {SlaRespostaMaximoMinutos}.");

        if (!string.IsNullOrWhiteSpace(tom)) Tom = tom.Trim();
        if (nivelSugestao.HasValue) NivelSugestao = nivelSugestao.Value;
        if (!string.IsNullOrWhiteSpace(saudacaoPrimeiroContato)) SaudacaoPrimeiroContato = saudacaoPrimeiroContato.Trim();
        if (!string.IsNullOrWhiteSpace(saudacaoRetorno)) SaudacaoRetorno = saudacaoRetorno.Trim();
        if (!string.IsNullOrWhiteSpace(fraseEspera)) FraseEspera = fraseEspera.Trim();
        if (!string.IsNullOrWhiteSpace(mensagemForaArea)) MensagemForaArea = mensagemForaArea.Trim();
        if (respiroMinutos.HasValue) RespiroMinutos = respiroMinutos.Value;
        if (tempoPreparoPadraoMinutos.HasValue) TempoPreparoPadraoMinutos = tempoPreparoPadraoMinutos.Value;
        if (ativo.HasValue) Ativo = ativo.Value;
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

    public const int NomeDonaTamanhoMaximo = 60;
    public const int ModeloAgenteTamanhoMaximo = 200;
    public const int ObservacoesLojaTamanhoMaximo = 500;
    public const int RoteiroTamanhoMaximo = 20_000;

    /// <summary>S68 (#2597): como o robô chama a dona na escalada e no prompt. Nulo: "a dona" e "a equipe".</summary>
    public string? NomeDona { get; private set; }

    /// <summary>S68 (ADR-0066): modelo do Assistente da loja, conferido na lista aprovada pelo caso de uso. Nulo: o padrão.</summary>
    public string? ModeloAgente { get; private set; }

    /// <summary>S68: limite mensal de tokens do Assistente, aplicado pela etapa da cota (S69, #2853). Nulo: sem cota.</summary>
    public long? CotaTokensMes { get; private set; }

    /// <summary>S68: etapas do roteiro em JSON, no formato da aplicação. Nulo: o roteiro padrão.</summary>
    public string? RoteiroJson { get; private set; }

    /// <summary>S68: orientação livre da loja para o Assistente, abaixo das regras. Nulo: nenhuma.</summary>
    public string? ObservacoesLoja { get; private set; }

    public const int FraseFechoCanhotoTamanhoMaximo = 60;

    /// <summary>#2937: frase que fecha o canhoto em imagem mandado à cliente (ex.: "Boa massa!"). Nula: sem fecho.</summary>
    public string? FraseFechoCanhoto { get; private set; }

    public const int FerramentasDesligadasTamanhoMaximo = 4_000;

    /// <summary>#2853: nomes das ferramentas do Assistente que a loja desligou, em JSON. Nulo: todas ligadas.</summary>
    public string? FerramentasDesligadasJson { get; private set; }

    /// <summary>#2853: nulo mantém; vazio liga todas de novo. Quem valida os nomes é o caso de uso.</summary>
    public void DefinirFerramentasDesligadas(string? json)
    {
        if (json is null) return;
        if (json.Length > FerramentasDesligadasTamanhoMaximo)
            throw new RegraDeDominioVioladaException($"A lista de ferramentas desligadas passa de {FerramentasDesligadasTamanhoMaximo} caracteres.");
        FerramentasDesligadasJson = Vazio(json);
        AlteradoEm = DateTime.UtcNow;
    }

    public const int DicionarioTamanhoMaximo = 16_000;

    /// <summary>#3139: termos da loja e seus significados, em JSON, para o prompt do Assistente. Nulo: sem dicionário.</summary>
    public string? DicionarioJson { get; private set; }

    /// <summary>#3139: nulo mantém; vazio apaga. Quem valida os termos é o caso de uso.</summary>
    public void DefinirDicionario(string? json)
    {
        if (json is null) return;
        if (json.Length > DicionarioTamanhoMaximo)
            throw new RegraDeDominioVioladaException($"O dicionário passa de {DicionarioTamanhoMaximo} caracteres.");
        DicionarioJson = Vazio(json);
        AlteradoEm = DateTime.UtcNow;
    }

    /// <summary>
    /// S68 (#2597): nulo mantém o valor; vazio (ou cota 0) volta ao padrão. Valida tudo antes de mudar qualquer campo.
    /// </summary>
    public void DefinirAssistente(string? nomeDona, string? modeloAgente, long? cotaTokensMes, string? roteiroJson,
        string? observacoesLoja)
    {
        var nome = nomeDona?.Trim();
        var modelo = modeloAgente?.Trim();
        var roteiro = roteiroJson?.Trim();
        var observacoes = observacoesLoja?.Trim();
        // Sem chaves: um "{nome}" no nome da dona seria trocado pelo nome do cliente no molde.
        if (nome?.Length > NomeDonaTamanhoMaximo || nome?.Any(c => char.IsControl(c) || c is '{' or '}') == true)
            throw new RegraDeDominioVioladaException(
                $"O nome da dona tem de caber em uma linha de até {NomeDonaTamanhoMaximo} caracteres, sem chaves.");
        if (modelo?.Length > ModeloAgenteTamanhoMaximo)
            throw new RegraDeDominioVioladaException($"O modelo passa de {ModeloAgenteTamanhoMaximo} caracteres.");
        if (cotaTokensMes is < 0)
            throw new RegraDeDominioVioladaException("A cota mensal de tokens não pode ser negativa.");
        if (roteiro?.Length > RoteiroTamanhoMaximo)
            throw new RegraDeDominioVioladaException($"O roteiro passa de {RoteiroTamanhoMaximo} caracteres.");
        if (observacoes?.Length > ObservacoesLojaTamanhoMaximo)
            throw new RegraDeDominioVioladaException($"As observações passam de {ObservacoesLojaTamanhoMaximo} caracteres.");

        if (nome is not null) NomeDona = Vazio(nome);
        if (modelo is not null) ModeloAgente = Vazio(modelo);
        if (cotaTokensMes.HasValue) CotaTokensMes = cotaTokensMes == 0 ? null : cotaTokensMes;
        if (roteiro is not null) RoteiroJson = Vazio(roteiro);
        if (observacoes is not null) ObservacoesLoja = Vazio(observacoes);
        AlteradoEm = DateTime.UtcNow;
    }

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

    public void RegistrarWebhookVerificado(DateTime quando) => WebhookVerificadoEm = quando;

    public void RegistrarMensagemRecebida(DateTime quando) => UltimaMensagemRecebidaEm = quando;
}

/// <summary>S58: modelo aprovado que reabre a conversa fora da janela de 24 h.</summary>
public sealed record ModeloRetomada(string Nome, string Idioma);
