namespace EasyStock.Domain.Integration;

/// <summary>Em que ponto o evento do iFood está depois de gravado e confirmado (F1.3, #3859).</summary>
public enum SituacaoEventoIfood
{
    /// <summary>Gravado e confirmado; ainda não passou pelo processador.</summary>
    Pendente = 0,

    /// <summary>O processador do pedido (F1.5, #3861) ainda não existe ou ainda não importou: o evento fica guardado.</summary>
    AguardandoImportacao = 1,
    Processado = 2,

    /// <summary>Estourou o limite de tentativas: fica visível aqui e no log de erro, e não é tentado de novo.</summary>
    Falhou = 3,
}

/// <summary>
/// Evento do polling do iFood, por empresa (<c>ifood_eventos</c>, RLS forçado). Único por <see cref="EventoId"/>. Guarda só o
/// necessário para ordenar e reprocessar: sem corpo do pedido nem metadata.
/// </summary>
public sealed class EventoIfood
{
    public const int LimiteDeTentativas = 5;
    public const int ErroMaximo = 500;

    public Guid Id { get; private set; }
    public Guid EmpresaId { get; private set; }
    public string EventoId { get; private set; } = "";
    public string MerchantId { get; private set; } = "";
    public string Codigo { get; private set; } = "";
    public string OrderId { get; private set; } = "";
    public DateTime CriadoNoIfood { get; private set; }
    public DateTime RecebidoEm { get; private set; }
    public SituacaoEventoIfood Situacao { get; private set; }
    public DateTime? ProcessadoEm { get; private set; }
    public int Tentativas { get; private set; }
    public string? UltimoErro { get; private set; }

    private EventoIfood() { }

    /// <summary>Marca o resultado do processador. <see cref="SituacaoEventoIfood.Processado"/> carimba a hora.</summary>
    public void Concluir(SituacaoEventoIfood situacao, DateTime agora)
    {
        Situacao = situacao;
        UltimoErro = null;
        if (situacao == SituacaoEventoIfood.Processado) ProcessadoEm = agora;
    }

    /// <summary>Conta a tentativa; no limite o evento vira <see cref="SituacaoEventoIfood.Falhou"/>. Devolve true quando virou.</summary>
    public bool RegistrarFalha(string erro, int limite = LimiteDeTentativas)
    {
        Tentativas++;
        UltimoErro = erro.Length > ErroMaximo ? erro[..ErroMaximo] : erro;
        if (Tentativas < limite) return false;
        Situacao = SituacaoEventoIfood.Falhou;
        return true;
    }
}

/// <summary>
/// Evento de merchant sem vínculo com nenhuma empresa (<c>ifood_eventos_sem_vinculo</c>): tabela de plataforma, sem
/// <c>empresa_id</c> e sem RLS por desenho (não há tenant a que pertença). Sem corpo do pedido; serve ao alerta.
/// </summary>
public sealed class EventoIfoodSemVinculo
{
    public Guid Id { get; private set; }
    public string EventoId { get; private set; } = "";
    public string MerchantId { get; private set; } = "";
    public string Codigo { get; private set; } = "";
    public string OrderId { get; private set; } = "";
    public DateTime CriadoNoIfood { get; private set; }
    public DateTime RecebidoEm { get; private set; }

    private EventoIfoodSemVinculo() { }
}
