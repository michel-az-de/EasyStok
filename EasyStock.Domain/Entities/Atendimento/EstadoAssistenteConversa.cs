using System.Text.Json;
using System.Text.Json.Nodes;

namespace EasyStock.Domain.Entities.Atendimento;

/// <summary>
/// Estado da assistente de atendimento em UMA conversa (#3900, modo sombra): uma linha por conversa.
/// Guarda o turno agendado, o teto de respostas seguidas, o rascunho redigido para a equipe e as propostas.
/// Nada daqui sai para o cliente. O instante entra sempre por parâmetro: o domínio não lê relógio ambiente.
/// </summary>
public class EstadoAssistenteConversa
{
    /// <summary>Respostas seguidas sem o cliente falar; no teto a assistente para e espera a pessoa.</summary>
    public const int TetoDeRespostasSeguidas = 3;

    public Guid EmpresaId { get; private set; }
    public Guid ConversaId { get; private set; }

    /// <summary>A dona desligou a assistente nesta conversa.</summary>
    public bool Desligada { get; private set; }

    public DateTime? TurnoDevidoEm { get; private set; }
    public int RespostasSeguidas { get; private set; }
    public DateTime? HumanoChamadoEm { get; private set; }
    public string? RascunhoTexto { get; private set; }
    public DateTime? RascunhoEm { get; private set; }

    /// <summary>Lista JSON de objetos (propostas da assistente); <c>[]</c> quando vazia.</summary>
    public string PropostasJson { get; private set; } = "[]";

    public DateTime CriadoEm { get; private set; }
    public DateTime AlteradoEm { get; private set; }

    private EstadoAssistenteConversa() { }

    /// <summary>Pode redigir: ligada, sem pessoa chamada e abaixo do teto de respostas seguidas.</summary>
    public bool PodeResponder =>
        !Desligada && HumanoChamadoEm is null && RespostasSeguidas < TetoDeRespostasSeguidas;

    public static EstadoAssistenteConversa Criar(Guid empresaId, Guid conversaId, DateTime agora)
    {
        if (empresaId == Guid.Empty) throw new ArgumentException("EmpresaId é obrigatório.", nameof(empresaId));
        if (conversaId == Guid.Empty) throw new ArgumentException("ConversaId é obrigatório.", nameof(conversaId));
        return new EstadoAssistenteConversa
        {
            EmpresaId = empresaId,
            ConversaId = conversaId,
            CriadoEm = agora,
            AlteradoEm = agora
        };
    }

    /// <summary>O cliente falou: zera a sequência e marca o turno; havendo um marcado, fica o mais tarde (junta rajada).</summary>
    public void AgendarTurno(DateTime devidoEm, DateTime agora)
    {
        RespostasSeguidas = 0;
        TurnoDevidoEm = TurnoDevidoEm is { } atual && atual > devidoEm ? atual : devidoEm;
        AlteradoEm = agora;
    }

    /// <summary>Empurra o turno para depois (espera de mídia): só move a data, sem zerar a sequência de respostas.</summary>
    public void AdiarTurno(DateTime devidoEm, DateTime agora)
    {
        TurnoDevidoEm = TurnoDevidoEm is { } atual && atual > devidoEm ? atual : devidoEm;
        AlteradoEm = agora;
    }

    public void ConcluirTurno(DateTime agora)
    {
        TurnoDevidoEm = null;
        AlteradoEm = agora;
    }

    public void GuardarRascunho(string texto, DateTime agora)
    {
        if (string.IsNullOrWhiteSpace(texto)) throw new ArgumentException("O rascunho não pode ser vazio.", nameof(texto));
        RascunhoTexto = texto;
        RascunhoEm = agora;
        RespostasSeguidas++;
        AlteradoEm = agora;
    }

    /// <summary>
    /// A dona descarta o rascunho. Só limpa o texto e o instante dele: o chamado da pessoa, o desligamento, o turno marcado
    /// e a sequência de respostas ficam como estão. Sem rascunho, nada muda.
    /// </summary>
    public void DescartarRascunho(DateTime agora)
    {
        if (RascunhoTexto is null && RascunhoEm is null) return;
        RascunhoTexto = null;
        RascunhoEm = null;
        AlteradoEm = agora;
    }

    public void RegistrarProposta(string json, DateTime agora)
    {
        JsonNode? proposta;
        try
        {
            proposta = JsonNode.Parse(json ?? throw new ArgumentException("A proposta não pode ser nula.", nameof(json)));
        }
        catch (JsonException)
        {
            throw new ArgumentException("A proposta tem de ser um objeto JSON válido.", nameof(json));
        }
        if (proposta is not JsonObject)
            throw new ArgumentException("A proposta tem de ser um objeto JSON.", nameof(json));

        var lista = JsonNode.Parse(PropostasJson)!.AsArray();
        lista.Add(proposta);
        PropostasJson = lista.ToJsonString();
        AlteradoEm = agora;
    }

    public void MarcarHumanoChamado(DateTime agora)
    {
        HumanoChamadoEm = agora;
        AlteradoEm = agora;
    }

    /// <summary>A equipe devolve a conversa à assistente.</summary>
    public void Retomar(DateTime agora)
    {
        HumanoChamadoEm = null;
        RespostasSeguidas = 0;
        AlteradoEm = agora;
    }

    public void Desligar(DateTime agora)
    {
        Desligada = true;
        AlteradoEm = agora;
    }

    public void Ligar(DateTime agora)
    {
        Desligada = false;
        AlteradoEm = agora;
    }
}
