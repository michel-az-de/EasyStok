namespace EasyStock.Application.Services.Notifications;

/// <summary>
/// Limites e interruptor dos quatro prazos que chegam à dona e à equipe (N11), seção <c>Notifications:Prazos</c>.
/// Os valores padrão são os que o código usava como constante. Pedido atrasado e caixa esquecido não têm limite
/// numérico: usam o início previsto e o dia anterior.
/// </summary>
public sealed class PrazosOptions
{
    public const string Section = "Notifications:Prazos";

    /// <summary>Falso pula o enfileiramento do <c>PrazoEstourado</c> nos quatro adaptadores, sem deploy. SSE e Push não mudam.</summary>
    public bool Habilitado { get; set; } = true;

    /// <summary>Minutos sem resposta ao cliente até virar lembrete e aviso.</summary>
    public int ClienteSemRespostaMin { get; set; } = 10;

    /// <summary>Minutos de impressão pendente até o aviso.</summary>
    public int ImpressaoPendenteMin { get; set; } = 3;

    public TimeSpan ClienteSemResposta => TimeSpan.FromMinutes(ClienteSemRespostaMin > 0 ? ClienteSemRespostaMin : 10);

    public TimeSpan ImpressaoPendente => TimeSpan.FromMinutes(ImpressaoPendenteMin > 0 ? ImpressaoPendenteMin : 3);

    /// <summary>Endereço do console da equipe, sem barra no fim. O aviso leva o link para resolver (#1765-8).</summary>
    public string ConsoleUrl { get; set; } = "https://app.easystok.online";

    /// <summary>Onde o aviso abre: o cliente sem resposta vai direto ao Balcão; o resto, ao console.</summary>
    public string LinkPara(TipoPrazo tipo) =>
        tipo == TipoPrazo.ClienteSemResposta ? LinkBalcao() : LinkConsole();

    /// <summary>Raiz do console, com barra no fim.</summary>
    public string LinkConsole() => $"{Console()}/";

    /// <summary>O Balcão do atendimento, onde a equipe responde a conversa.</summary>
    public string LinkBalcao() => $"{Console()}/#/m/atendimento/balcao";

    /// <summary>#3539: o pedido aberto na cozinha, para o aviso do registro.</summary>
    public string LinkPedidoNaCozinha(Guid pedidoId) => $"{Console()}/#/cozinha/pedido/{pedidoId}";

    private string Console() =>
        (string.IsNullOrWhiteSpace(ConsoleUrl) ? "https://app.easystok.online" : ConsoleUrl.Trim()).TrimEnd('/');
}
