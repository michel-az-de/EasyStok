using EasyStock.Domain.Enums.Operacao;

namespace EasyStock.Domain.Entities.Operacao;

/// <summary>
/// Mensagem que um agente ou script manda para o deck e que o Felipe responde com uma tecla (#3612).
/// Até 3 opções (sem opções, a resposta é só "visto"). Quem muda o estado é o repositório, por UPDATE
/// condicional (aberta e não vencida), então a segunda resposta nunca vence a primeira. O instante vem
/// sempre por parâmetro (<see cref="TimeProvider"/> no chamador).
/// </summary>
public class DeckMensagem
{
    public const int OrigemMaximo = 60;
    public const int TituloMaximo = 40;
    public const int TextoMaximo = 280;
    public const int OpcoesMaximo = 3;
    public const int OpcaoMaximo = 20;
    public const int ChaveMaximo = 100;
    public const int ExpiraPadraoMinutos = 1440;
    public const int ExpiraMaximoMinutos = 10080;

    public Guid Id { get; private set; }
    public Guid EmpresaId { get; private set; }
    public string Origem { get; private set; } = "";
    public string Titulo { get; private set; } = "";
    public string Texto { get; private set; } = "";
    public NivelDeckMensagem Nivel { get; private set; }
    public string[] Opcoes { get; private set; } = [];
    public string? ChaveIdempotencia { get; private set; }
    public EstadoDeckMensagem Estado { get; private set; }
    public DateTime CriadaEm { get; private set; }
    public DateTime ExpiraEm { get; private set; }
    public DateTime? EntregueEm { get; private set; }
    public DateTime? RespondidaEm { get; private set; }
    public string? OpcaoEscolhida { get; private set; }

    private DeckMensagem() { }

    /// <summary>Mensagem de erro do primeiro campo inválido, ou null se está tudo certo.</summary>
    public static string? Validar(string? origem, string? titulo, string? texto, IReadOnlyList<string>? opcoes,
        int? expiraEmMinutos, string? chaveIdempotencia)
    {
        if (string.IsNullOrWhiteSpace(origem) || origem.Trim().Length > OrigemMaximo)
            return $"origem é obrigatória, até {OrigemMaximo} caracteres.";
        if (string.IsNullOrWhiteSpace(titulo) || titulo.Trim().Length > TituloMaximo)
            return $"titulo é obrigatório, até {TituloMaximo} caracteres.";
        if (string.IsNullOrWhiteSpace(texto) || texto.Trim().Length > TextoMaximo)
            return $"texto é obrigatório, até {TextoMaximo} caracteres.";
        if (opcoes is { Count: > OpcoesMaximo })
            return $"opcoes aceita no máximo {OpcoesMaximo} itens.";
        if (opcoes is not null && opcoes.Any(o => string.IsNullOrWhiteSpace(o) || o.Trim().Length > OpcaoMaximo))
            return $"cada opção é obrigatória, até {OpcaoMaximo} caracteres.";
        if (expiraEmMinutos is { } m && (m < 1 || m > ExpiraMaximoMinutos))
            return $"expiraEmMinutos vai de 1 a {ExpiraMaximoMinutos}.";
        if (chaveIdempotencia is not null && chaveIdempotencia.Trim().Length > ChaveMaximo)
            return $"chaveIdempotencia aceita até {ChaveMaximo} caracteres.";
        return null;
    }

    public static DeckMensagem Criar(Guid empresaId, string origem, string titulo, string texto, NivelDeckMensagem nivel,
        IReadOnlyList<string>? opcoes, int? expiraEmMinutos, string? chaveIdempotencia, DateTime agora)
    {
        if (empresaId == Guid.Empty) throw new ArgumentException("Empresa obrigatória.", nameof(empresaId));
        var erro = Validar(origem, titulo, texto, opcoes, expiraEmMinutos, chaveIdempotencia);
        if (erro is not null) throw new ArgumentException(erro);
        return new DeckMensagem
        {
            Id = Guid.NewGuid(),
            EmpresaId = empresaId,
            Origem = origem.Trim(),
            Titulo = titulo.Trim(),
            Texto = texto.Trim(),
            Nivel = nivel,
            Opcoes = opcoes?.Select(o => o.Trim()).ToArray() ?? [],
            ChaveIdempotencia = string.IsNullOrWhiteSpace(chaveIdempotencia) ? null : chaveIdempotencia.Trim(),
            Estado = EstadoDeckMensagem.Pendente,
            CriadaEm = agora,
            ExpiraEm = agora.AddMinutes(expiraEmMinutos ?? ExpiraPadraoMinutos),
        };
    }

    public bool Vencida(DateTime agora) => ExpiraEm <= agora;

    /// <summary>Regra da entrega: só pendente e não vencida muda. O repositório aplica a mesma regra no UPDATE.</summary>
    public bool Entregar(DateTime agora)
    {
        if (Estado != EstadoDeckMensagem.Pendente || Vencida(agora)) return false;
        Estado = EstadoDeckMensagem.Entregue;
        EntregueEm = agora;
        return true;
    }

    /// <summary>Regra da resposta: só aberta (pendente ou entregue) e não vencida muda. Mesma regra do UPDATE.</summary>
    public bool Responder(string? opcao, DateTime agora)
    {
        if (Estado == EstadoDeckMensagem.Respondida || Vencida(agora)) return false;
        Estado = EstadoDeckMensagem.Respondida;
        OpcaoEscolhida = opcao;
        RespondidaEm = agora;
        return true;
    }

    /// <summary>pendente, entregue, respondida ou expirada (vencida e sem resposta).</summary>
    public string EstadoExibido(DateTime agora) =>
        Estado == EstadoDeckMensagem.Respondida ? "respondida"
        : Vencida(agora) ? "expirada"
        : Estado == EstadoDeckMensagem.Entregue ? "entregue"
        : "pendente";

    /// <summary>Mesmo conteúdo enviado de novo (a expiração não conta: o retry sai com outro relógio).</summary>
    public bool MesmoConteudo(string origem, string titulo, string texto, NivelDeckMensagem nivel, IReadOnlyList<string>? opcoes) =>
        Origem == origem.Trim() && Titulo == titulo.Trim() && Texto == texto.Trim() && Nivel == nivel
        && Opcoes.SequenceEqual((opcoes ?? []).Select(o => o.Trim()), StringComparer.Ordinal);
}
