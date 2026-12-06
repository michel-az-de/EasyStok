using System.Text.Json;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Domain.ValueObjects;

namespace EasyStock.Domain.Entities.Atendimento;

/// <summary>
/// Conversa de atendimento com um contato num canal (S04, ADR-0050; multicanal na S34, ADR-0051).
///
/// <para>
/// E o estado que o agente e o console precisam: se a dona assumiu (o agente cala,
/// RN-04), qual pedido esta em andamento, o contexto do carrinho e a janela de 24 h
/// da Meta (contada da ultima mensagem de entrada). Uma conversa fica aberta ate ser
/// encerrada; sem reabertura explícita, a proxima mensagem do contato abre outra. A unicidade "uma aberta por
/// canal, contato e empresa" e garantida por indice parcial no banco.
/// </para>
///
/// <para>
/// O instante vem sempre por parametro (UTC): o dominio nao le relogio ambiente.
/// </para>
/// </summary>
public class Conversa
{
    public const int ContatoWaIdTamanhoMinimo = 8;
    public const int ContatoWaIdTamanhoMaximo = 15;
    public const int ContatoIdExternoTamanhoMaximo = 256;
    public const int ContatoNomeTamanhoMaximo = 120;
    public const int MotivoEscaladaTamanhoMaximo = 500;
    public const string ChaveAjudaComandaSolicitadaEm = "comandaAjudaSolicitadaEm";
    public const string ChaveAutomaticoLiberadoPelaEquipe = "automaticoLiberadoPelaEquipe";
    public const string ChaveClienteDesistiuPedidoId = "clienteDesistiuPedidoId";
    public const string ChaveCancelamentoPerguntado = "cancelamentoPerguntado";
    public const string ChaveRetomadaPorTempoEntradaId = "retomadaPorTempoEntradaId";

    public Guid Id { get; private set; }
    public long NumeroComanda { get; private set; }
    public Guid EmpresaId { get; private set; }
    public Guid? ClienteId { get; private set; }
    public Guid? ClienteAnteriorId { get; private set; }
    public long VinculoRevisao { get; private set; }
    public bool VinculoEmRevisao { get; private set; }
    public bool HistoricoPedidosVerificado { get; private set; }
    public Guid[] PedidosHistoricoIds { get; private set; } = [];

    /// <summary>
    /// Quem e o contato no canal: <c>wa_id</c> e telefone de SMS em digitos E.164, IGSID do
    /// Instagram, PSID do Messenger, sessao do chat do site ou e-mail minusculo.
    /// </summary>
    public string ContatoIdExterno { get; private set; } = null!;

    /// <summary>Nome do perfil no canal, quando informado.</summary>
    public string? ContatoNome { get; private set; }

    /// <summary>
    /// Chat do site (#1430): telefone (E.164) e e-mail que o visitante escreveu no formulário, e o instante
    /// do aceite da política. É "informado pelo visitante": não liga a conversa a cliente nenhum; a loja
    /// confirma pela Ficha (<c>POST .../cliente</c>).
    /// </summary>
    public string? ContatoTelefoneInformado { get; private set; }
    public string? ContatoEmailInformado { get; private set; }
    public DateTime? ContatoInformadoEm { get; private set; }

    /// <summary>Nulo quando o contato não preencheu o formulário do chat do site.</summary>
    public ContatoInformadoVisitante? ContatoInformado =>
        ContatoInformadoVisitante.Gravado(ContatoNome, ContatoTelefoneInformado, ContatoEmailInformado, ContatoInformadoEm);
    /// <summary>#1432: assunto do último e-mail recebido, sem "Re:"/"Fwd:". Só no canal E-mail.</summary>
    public string? Assunto { get; private set; }

    public CanalConversa Canal { get; private set; }
    public SituacaoConversa Situacao { get; private set; }
    public Guid? PedidoEmAndamentoId { get; private set; }

    /// <summary>#2928: anúncio que trouxe a conversa (o último vence, D2). Nula quando não veio de anúncio.</summary>
    public OrigemAnuncio? OrigemAnuncio { get; private set; }

    /// <summary>Objeto JSON com o estado do atendimento (carrinho em montagem, endereco extraido, etapa).</summary>
    public string ContextoJson { get; private set; } = "{}";

    public DateTime IniciadaEm { get; private set; }
    public DateTime UltimaMensagemEm { get; private set; }

    /// <summary>Ultima mensagem do cliente: e dela que a janela de 24 h da Meta e contada.</summary>
    public DateTime? UltimaMensagemEntradaEm { get; private set; }

    public int NaoLidas { get; private set; }
    public DateTime? EncerradaEm { get; private set; }
    public Guid? AssumidaPorUsuarioId { get; private set; }

    /// <summary>
    /// Por que o agente (ou o escalador) passou a conversa para humano. Some quando alguém assume, recebe
    /// a transferência ou devolve ao automático: aí deixa de ser pendência da fila "Precisa de você".
    /// </summary>
    public string? MotivoEscalada { get; private set; }

    public bool EstaAberta => Situacao != SituacaoConversa.Encerrada;

    /// <summary>
    /// O cliente falou por ultimo e a conversa segue aberta: e o que o SLA de primeira resposta da loja
    /// conta (#1427). Qualquer saida registrada depois (agente, dona ou sistema) zera a espera.
    /// </summary>
    public bool AguardaResposta =>
        EstaAberta && UltimaMensagemEntradaEm is { } entrada && entrada >= UltimaMensagemEm;

    /// <summary>
    /// O agente responde no WhatsApp (envia pelo cliente da Cloud API) e no chat do site (#2876: grava a saida
    /// que o stream do widget le). Nos demais canais quem atende e sempre a dona (#1288).
    /// </summary>
    public bool TemAgente => Canal is CanalConversa.WhatsApp or CanalConversa.ChatSite;

    // EF Core ctor sem parametros
    private Conversa() { }

    public static Conversa Abrir(
        Guid empresaId,
        string contatoIdExterno,
        DateTime agora,
        string? contatoNome = null,
        Guid? clienteId = null,
        CanalConversa canal = CanalConversa.WhatsApp)
    {
        if (empresaId == Guid.Empty)
            throw new RegraDeDominioVioladaException("EmpresaId e obrigatorio.");
        if (clienteId == Guid.Empty)
            throw new RegraDeDominioVioladaException("ClienteId nao pode ser Guid.Empty; use null para conversa sem cliente.");

        var instante = Utc(agora);
        return new Conversa
        {
            Id = Guid.NewGuid(),
            EmpresaId = empresaId,
            ClienteId = clienteId,
            HistoricoPedidosVerificado = true,
            ContatoIdExterno = NormalizarContato(canal, contatoIdExterno),
            ContatoNome = NormalizarNome(contatoNome),
            Canal = canal,
            Situacao = SituacaoConversa.Automatica,
            ContextoJson = "{}",
            IniciadaEm = instante,
            UltimaMensagemEm = instante,
            UltimaMensagemEntradaEm = null,
            NaoLidas = 0,
        };
    }

    /// <summary>Forma canonica do contato no canal. Usado tambem pelo repositorio para o lookup.</summary>
    public static string NormalizarContato(CanalConversa canal, string? contato)
    {
        _ = CapacidadesCanal.Para(canal); // canal nao declarado nao abre conversa
        return canal switch
        {
            CanalConversa.WhatsApp or CanalConversa.Sms => NormalizarWaId(contato),
            CanalConversa.Email => NormalizarEmail(contato),
            _ => NormalizarOpaco(contato),
        };
    }

    /// <summary>
    /// Reduz qualquer grafia (<c>+55 (11) 99999-0001</c>) aos digitos do <c>wa_id</c>.
    /// Entre 8 e 15 digitos (E.164).
    /// </summary>
    private static string NormalizarWaId(string? waId)
    {
        var digitos = TelefoneE164.SoDigitos(waId);
        if (digitos.Length < ContatoWaIdTamanhoMinimo || digitos.Length > ContatoWaIdTamanhoMaximo)
            throw new RegraDeDominioVioladaException(
                $"ContatoWaId invalido: esperado entre {ContatoWaIdTamanhoMinimo} e {ContatoWaIdTamanhoMaximo} digitos (recebido '{waId}').");
        return digitos;
    }

    private static string NormalizarEmail(string? email)
    {
        var limpo = (email ?? string.Empty).Trim().ToLowerInvariant();
        var arroba = limpo.IndexOf('@');
        if (arroba <= 0 || arroba == limpo.Length - 1 || limpo.Length > ContatoIdExternoTamanhoMaximo)
            throw new RegraDeDominioVioladaException($"E-mail do contato invalido (recebido '{email}').");
        return limpo;
    }

    /// <summary>IGSID, PSID ou sessao do site: identificador opaco do canal, so sem espacos nas pontas.</summary>
    private static string NormalizarOpaco(string? id)
    {
        var limpo = (id ?? string.Empty).Trim();
        if (limpo.Length == 0 || limpo.Length > ContatoIdExternoTamanhoMaximo)
            throw new RegraDeDominioVioladaException($"Identificador do contato invalido (recebido '{id}').");
        return limpo;
    }

    public void VincularCliente(Guid clienteId)
    {
        if (clienteId == Guid.Empty)
            throw new RegraDeDominioVioladaException("ClienteId e obrigatorio para vincular.");
        if (VinculoEmRevisao)
            throw new RegraDeDominioVioladaException("A identidade desta conversa está em revisão. Confirme a pessoa no Atendimento.");
        if (ClienteId is not null && ClienteId != clienteId)
            throw new RegraDeDominioVioladaException("Retire o vínculo atual antes de confirmar outra pessoa.");
        if (ClienteId != clienteId) VinculoRevisao++;
        ClienteId = clienteId;
    }

    /// <summary>
    /// #3651: visitante do chat do site cujo telefone já tinha cadastro. O vínculo fica em revisão e sem cliente, mas o
    /// Assistente atende sem os dados do cadastro. Em qualquer outro caso a revisão de vínculo continua barrando.
    /// </summary>
    public bool ConferenciaDeVisitanteDoSite => Canal == CanalConversa.ChatSite && VinculoEmRevisao && ClienteId is null
        && ClienteAnteriorId is null; // cliente retirado pelo console: o histórico é de outra pessoa, segue barrando

    public void ExigirConferenciaCliente()
    {
        if (ClienteId is not null)
            throw new RegraDeDominioVioladaException("Retire o vínculo atual antes de conferir outra pessoa.");
        if (!VinculoEmRevisao) VinculoRevisao++;
        VinculoEmRevisao = true;
    }

    public void CorrigirVinculoCliente(Guid? clienteId, long revisao)
    {
        if (!HistoricoPedidosVerificado)
            throw new RegraDeDominioVioladaException("O histórico antigo desta conversa não permite confirmar a ausência de pedidos.");
        if (PedidosHistoricoIds.Length > 0 || PedidoEmAndamentoId is not null)
            throw new RegraDeDominioVioladaException("Esta conversa já possui pedido. Confira o histórico antes de continuar.");
        if (revisao != VinculoRevisao || clienteId == ClienteId || clienteId == Guid.Empty)
            throw new RegraDeDominioVioladaException("A identidade mudou. Atualize a conversa e confira novamente.");
        if (ClienteId is not null && clienteId is not null)
            throw new RegraDeDominioVioladaException("Retire o vínculo atual antes de confirmar outra pessoa.");
        if (clienteId is null) ClienteAnteriorId = ClienteId;
        ClienteId = clienteId;
        VinculoEmRevisao = clienteId is null;
        VinculoRevisao++;
    }

    public void AtualizarContatoNome(string? nome) => ContatoNome = NormalizarNome(nome);

    /// <summary>
    /// Grava o que o visitante informou (#1430). Sem cliente vinculado, o nome dele passa a ser o do contato;
    /// com cliente, o nome do cadastro continua valendo.
    /// </summary>
    public void RegistrarContatoInformado(ContatoInformadoVisitante contato)
    {
        ArgumentNullException.ThrowIfNull(contato);
        ContatoTelefoneInformado = contato.Telefone;
        ContatoEmailInformado = contato.Email;
        ContatoInformadoEm = contato.InformadoEm;
        if (ClienteId is null) ContatoNome = NormalizarNome(contato.Nome);
    }

    /// <summary>
    /// #1432: guarda o assunto do e-mail (aparado e cortado em <see cref="Mensagem.AssuntoTamanhoMaximo"/>).
    /// Vazio não apaga o anterior: resposta sem assunto continua o mesmo fio.
    /// </summary>
    public void DefinirAssunto(string? assunto)
    {
        if (Mensagem.NormalizarAssunto(assunto) is { } limpo)
            Assunto = limpo;
    }

    /// <summary>
    /// #1332: a conversa pode ter sido achada pela outra grafia do celular (com/sem o nono dígito, #1290).
    /// A resposta sai para <see cref="ContatoIdExterno"/>, então ele passa a ser o <c>wa_id</c> que escreveu,
    /// o endereço que a Meta comprovadamente entrega. Só WhatsApp.
    /// </summary>
    public void AtualizarContatoWhatsApp(string waId)
    {
        if (Canal != CanalConversa.WhatsApp) return;
        ContatoIdExterno = NormalizarContato(CanalConversa.WhatsApp, waId);
    }

    /// <summary>
    /// A dona assumiu (escreveu pelo console) ou o agente escalou. Idempotente.
    /// Em conversa encerrada e erro: quem quer falar de novo abre outra conversa.
    /// </summary>
    public void Assumir(DateTime agora, Guid? usuarioId = null)
    {
        GarantirAberta("assumir");
        Situacao = SituacaoConversa.Assumida;
        if (usuarioId is { } u && u != Guid.Empty)
        {
            AssumidaPorUsuarioId = u;
            MotivoEscalada = null;
        }
        UltimaMensagemEm = Max(UltimaMensagemEm, Utc(agora));
    }

    /// <summary>
    /// O agente ou o escalador passou a conversa para a fila humana, sem responsável, guardando o motivo
    /// (aparado e cortado em <see cref="MotivoEscaladaTamanhoMaximo"/>).
    /// </summary>
    public void Escalar(DateTime agora, string? motivo)
    {
        Assumir(agora);
        AssumidaPorUsuarioId = null;
        var limpo = string.IsNullOrWhiteSpace(motivo) ? null : motivo.Trim();
        MotivoEscalada = limpo is { Length: > MotivoEscaladaTamanhoMaximo } ? limpo[..MotivoEscaladaTamanhoMaximo] : limpo;
    }

    /// <summary>
    /// Passa a conversa para outro atendente (S41). Fica assumida: o agente continua calado. Quem
    /// pode receber (permissao de atender) e decidido fora do dominio.
    /// </summary>
    public void Transferir(Guid paraUsuarioId, DateTime agora)
    {
        GarantirAberta("transferir");
        if (paraUsuarioId == Guid.Empty)
            throw new RegraDeDominioVioladaException("Destino da transferencia e obrigatorio.");
        Situacao = SituacaoConversa.Assumida;
        AssumidaPorUsuarioId = paraUsuarioId;
        MotivoEscalada = null;
        UltimaMensagemEm = Max(UltimaMensagemEm, Utc(agora));
    }

    /// <summary>
    /// Devolve ao agente por decisao da dona (D4). A volta por tempo e <see cref="RetomarPorTempo"/>. Canal sem
    /// agente recusa: a conversa ficaria sem ninguem e fora do lembrete (#1288).
    /// </summary>
    public void LiberarAutomatico()
    {
        GarantirAberta("liberar o automatico de");
        if (!TemAgente)
            throw new RegraDeDominioVioladaException($"O canal {Canal} não tem atendimento automático: a conversa continua com você.");
        Situacao = SituacaoConversa.Automatica;
        AssumidaPorUsuarioId = null;
        MotivoEscalada = null;
        // Um novo atendimento humano não reativa a solicitação já encerrada.
        var contexto = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(ContextoJson)!;
        contexto.Remove(ChaveAjudaComandaSolicitadaEm);
        // #2493: a devolução é da equipe e não pode ser desfeita pela regra do contato da equipe (#2211).
        contexto[ChaveAutomaticoLiberadoPelaEquipe] = JsonSerializer.SerializeToElement(true);
        ContextoJson = JsonSerializer.Serialize(contexto);
    }

    /// <summary>
    /// #2493: a equipe devolveu esta conversa ao robô. Vale para a conversa inteira e se sobrepõe à regra do contato
    /// da equipe (#2211), que sem isto desfazia a devolução na mensagem seguinte.
    /// </summary>
    public bool AutomaticoLiberadoPelaEquipe =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(ContextoJson) is { } contexto
        && contexto.TryGetValue(ChaveAutomaticoLiberadoPelaEquipe, out var valor)
        && valor.ValueKind == JsonValueKind.True;

    /// <summary>
    /// #3068: a equipe não respondeu no prazo e o Assistente retoma. Vale para conversa na fila e para a que tem
    /// responsável. Guarda a entrada do cliente que motivou a volta, para valer uma vez só por mensagem
    /// (<see cref="RetomadaPorTempoDecidida(Guid)"/>). Não liga <see cref="AutomaticoLiberadoPelaEquipe"/>: quem devolve ali é a
    /// equipe, e o sinal faria o robô responder o contato da equipe para sempre.
    /// </summary>
    public void RetomarPorTempo(Guid entradaId)
    {
        GarantirAberta("retomar");
        if (entradaId == Guid.Empty)
            throw new RegraDeDominioVioladaException("A retomada precisa da mensagem do cliente que ficou sem resposta.");
        if (Situacao != SituacaoConversa.Assumida)
            throw new RegraDeDominioVioladaException("Só a conversa que está com a equipe volta ao Assistente por tempo.");
        if (!TemAgente)
            throw new RegraDeDominioVioladaException($"O canal {Canal} não tem atendimento automático: a conversa continua com você.");
        Situacao = SituacaoConversa.Automatica;
        AssumidaPorUsuarioId = null;
        MotivoEscalada = null;
        MarcarRetomadaPorTempoDecidida(entradaId);
    }

    /// <summary>
    /// #3068: a retomada desta entrada foi avaliada e recusada (um portão do Assistente barrou). A conversa fica como a
    /// equipe deixou; a marca só impede a varredura de reavaliar a mesma mensagem a cada passada.
    /// </summary>
    public void DispensarRetomadaPorTempo(Guid entradaId)
    {
        if (entradaId == Guid.Empty)
            throw new RegraDeDominioVioladaException("A retomada precisa da mensagem do cliente que ficou sem resposta.");
        MarcarRetomadaPorTempoDecidida(entradaId);
    }

    private void MarcarRetomadaPorTempoDecidida(Guid entradaId)
    {
        var contexto = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(ContextoJson)!;
        contexto[ChaveRetomadaPorTempoEntradaId] = JsonSerializer.SerializeToElement(entradaId);
        ContextoJson = JsonSerializer.Serialize(contexto);
    }

    /// <summary>#3068: a retomada por causa desta entrada do cliente já foi decidida (retomou ou foi dispensada).</summary>
    public bool RetomadaPorTempoDecidida(Guid entradaId) => RetomadaPorTempoDecidida(ContextoJson, entradaId);

    /// <summary>A mesma leitura para quem tem só a coluna do contexto, sem a entidade (varredura entre lojas).</summary>
    public static bool RetomadaPorTempoDecidida(string contextoJson, Guid entradaId) =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(contextoJson) is { } contexto
        && contexto.TryGetValue(ChaveRetomadaPorTempoEntradaId, out var valor)
        && valor.ValueKind == JsonValueKind.String
        && Guid.TryParse(valor.GetString(), out var retomada)
        && retomada == entradaId;

    /// <summary>Idempotente: preserva o carimbo até uma reabertura explícita.</summary>
    public void Encerrar(DateTime agora)
    {
        if (!EstaAberta) return;
        Situacao = SituacaoConversa.Encerrada;
        EncerradaEm = Utc(agora);
    }

    /// <summary>Volta à fila humana sem renovar a janela do canal. Repetição não toma o atendimento de ninguém.</summary>
    public bool Reabrir(DateTime agora)
    {
        if (EstaAberta) return false;
        Situacao = SituacaoConversa.Assumida;
        EncerradaEm = null;
        AssumidaPorUsuarioId = null;
        MotivoEscalada = "Conversa reaberta para atendimento.";
        UltimaMensagemEm = Max(UltimaMensagemEm, Utc(agora));
        return true;
    }

    /// <summary>Mensagem do cliente: move a janela de 24 h e conta como nao lida.</summary>
    public void RegistrarEntrada(DateTime em)
    {
        GarantirAberta("registrar mensagem em");
        var instante = Utc(em);
        UltimaMensagemEm = Max(UltimaMensagemEm, instante);
        UltimaMensagemEntradaEm = UltimaMensagemEntradaEm is { } ultima ? Max(ultima, instante) : instante;
        NaoLidas++;
    }

    /// <summary>Mensagem nossa (agente, dona ou sistema): nao mexe na janela nem nas nao lidas.</summary>
    public void RegistrarSaida(DateTime em)
    {
        GarantirAberta("registrar mensagem em");
        UltimaMensagemEm = Max(UltimaMensagemEm, Utc(em));
    }

    public void MarcarLida() => NaoLidas = 0;

    /// <summary>Aceita apenas objeto JSON; nulo ou vazio vira <c>{}</c>.</summary>
    public void DefinirContexto(string? contextoJson)
    {
        if (string.IsNullOrWhiteSpace(contextoJson))
        {
            ContextoJson = "{}";
            return;
        }

        try
        {
            using var doc = JsonDocument.Parse(contextoJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                throw new RegraDeDominioVioladaException("ContextoJson precisa ser um objeto JSON.");
        }
        catch (JsonException ex)
        {
            throw new RegraDeDominioVioladaException($"ContextoJson invalido: {ex.Message}");
        }

        ContextoJson = contextoJson.Trim();
    }

    /// <summary>
    /// #2992: o cliente desistiu do pedido. Marca só na conversa assumida pela equipe e uma vez por pedido. Devolve
    /// false se a conversa é automática ou se a desistência desse pedido já estava marcada.
    /// </summary>
    public bool MarcarClienteDesistiuDoPedido(Guid pedidoId)
    {
        if (Situacao != SituacaoConversa.Assumida || pedidoId == Guid.Empty || ClienteDesistiuDoPedido(pedidoId))
            return false;
        var contexto = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(ContextoJson)!;
        contexto[ChaveClienteDesistiuPedidoId] = JsonSerializer.SerializeToElement(pedidoId);
        ContextoJson = JsonSerializer.Serialize(contexto);
        return true;
    }

    /// <summary>
    /// #2993: o Assistente perguntou ao cliente se confirma o cancelamento deste pedido. Guarda o pedido e o instante no
    /// contexto da conversa (sem coluna nova); uma pergunta por vez, a nova substitui a anterior.
    /// </summary>
    public void RegistrarPerguntaCancelamento(Guid pedidoId, DateTime em)
    {
        var contexto = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(ContextoJson)!;
        contexto[ChaveCancelamentoPerguntado] = JsonSerializer.SerializeToElement(
            new Dictionary<string, string> { ["pedidoId"] = pedidoId.ToString(), ["em"] = Utc(em).ToString("O", System.Globalization.CultureInfo.InvariantCulture) });
        ContextoJson = JsonSerializer.Serialize(contexto);
    }

    /// <summary>
    /// #2993: o sim do cliente vale só se a pergunta foi sobre este pedido, há menos de <paramref name="validade"/> e a
    /// última mensagem do cliente chegou depois dela. Sem isso o modelo poderia cancelar na primeira chamada.
    /// </summary>
    public bool CancelamentoFoiPerguntado(Guid pedidoId, DateTime agora, TimeSpan validade)
    {
        if (JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(ContextoJson) is not { } contexto
            || !contexto.TryGetValue(ChaveCancelamentoPerguntado, out var valor)
            || valor.ValueKind != JsonValueKind.Object
            || !valor.TryGetProperty("pedidoId", out var id) || !Guid.TryParse(id.GetString(), out var perguntado) || perguntado != pedidoId
            || !valor.TryGetProperty("em", out var quando)
            || !DateTime.TryParse(quando.GetString(), System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.RoundtripKind, out var em))
            return false;
        return Utc(agora) - Utc(em) < validade && UltimaMensagemEntradaEm is { } resposta && resposta > Utc(em);
    }

    /// <summary>#2993: a pergunta foi usada (ou o pedido mudou): o próximo cancelamento pergunta de novo.</summary>
    public void LimparPerguntaCancelamento()
    {
        var contexto = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(ContextoJson)!;
        if (!contexto.Remove(ChaveCancelamentoPerguntado)) return;
        ContextoJson = JsonSerializer.Serialize(contexto);
    }

    /// <summary>#2992: a desistência vale só para o pedido marcado; outro pedido da conversa segue normal.</summary>
    public bool ClienteDesistiuDoPedido(Guid pedidoId) =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(ContextoJson) is { } contexto
        && contexto.TryGetValue(ChaveClienteDesistiuPedidoId, out var valor)
        && valor.ValueKind == JsonValueKind.String
        && Guid.TryParse(valor.GetString(), out var marcado)
        && marcado == pedidoId;

    public void DefinirPedidoEmAndamento(Guid? pedidoId)
    {
        if (pedidoId == Guid.Empty)
            throw new RegraDeDominioVioladaException("PedidoId nao pode ser Guid.Empty; use null para limpar.");
        PedidoEmAndamentoId = pedidoId;
        if (pedidoId is { } id && !PedidosHistoricoIds.Contains(id))
            PedidosHistoricoIds = [.. PedidosHistoricoIds, id];
    }

    /// <summary>#2928, D2: um anúncio novo substitui o anterior. Null não apaga a origem já gravada.</summary>
    public void RegistrarOrigemAnuncio(OrigemAnuncio? origem)
    {
        if (origem is not null)
            OrigemAnuncio = origem;
    }

    public CapacidadesCanal Capacidades => CapacidadesCanal.Para(Canal);

    /// <summary>
    /// Janela de atendimento do canal: no WhatsApp, Instagram e Messenger texto livre so sai ate
    /// 24 h depois da ultima mensagem do cliente. Canal sem janela (site, e-mail, SMS) esta
    /// sempre dentro.
    /// </summary>
    public bool DentroDaJanela(DateTime agora) => DentroDaJanela(Canal, UltimaMensagemEntradaEm, agora);

    /// <summary>A mesma janela para quem leu so as colunas da conversa, sem a entidade (inbox, #1575).</summary>
    public static bool DentroDaJanela(CanalConversa canal, DateTime? ultimaMensagemEntradaEm, DateTime agora)
    {
        if (CapacidadesCanal.Para(canal).HorasJanela is not { } horas) return true;
        return ultimaMensagemEntradaEm is { } ultima && Utc(agora) - ultima < TimeSpan.FromHours(horas);
    }

    /// <summary>
    /// Recusa texto livre fora da janela. Fora dela so passa com <paramref name="tag"/> que o canal
    /// aceita e dentro do prazo da tag; no WhatsApp o caminho e o modelo aprovado, que nao passa
    /// por aqui.
    /// </summary>
    public void GarantirPodeEnviarTextoLivre(DateTime agora, string? tag = null)
    {
        if (DentroDaJanela(agora)) return;

        var capacidades = Capacidades;
        var tagValida = tag is not null
            && capacidades.TagsForaDaJanela.Contains(tag, StringComparer.Ordinal)
            && capacidades.DiasMaximosComTag is { } dias
            && UltimaMensagemEntradaEm is { } ultima
            && Utc(agora) - ultima < TimeSpan.FromDays(dias);
        if (tagValida) return;

        throw new RegraDeDominioVioladaException(capacidades.AceitaModelo
            ? "Fora da janela de atendimento: use um modelo aprovado."
            : "Fora da janela de atendimento: o canal so aceita resposta humana com tag valida dentro do prazo.");
    }

    private void GarantirAberta(string acao)
    {
        if (!EstaAberta)
            throw new RegraDeDominioVioladaException($"Nao e possivel {acao} uma conversa encerrada.");
    }

    private static string? NormalizarNome(string? nome)
    {
        if (string.IsNullOrWhiteSpace(nome)) return null;
        var limpo = nome.Trim();
        return limpo.Length > ContatoNomeTamanhoMaximo ? limpo[..ContatoNomeTamanhoMaximo] : limpo;
    }

    private static DateTime Max(DateTime a, DateTime b) => a >= b ? a : b;

    private static DateTime Utc(DateTime d) => d.Kind switch
    {
        DateTimeKind.Utc => d,
        DateTimeKind.Local => d.ToUniversalTime(),
        _ => DateTime.SpecifyKind(d, DateTimeKind.Utc),
    };
}
