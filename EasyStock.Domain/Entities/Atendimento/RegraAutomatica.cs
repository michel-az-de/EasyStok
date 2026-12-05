using EasyStock.Domain.Enums.Atendimento;

namespace EasyStock.Domain.Entities.Atendimento;

/// <summary>
/// Mensagem automática por gatilho (S42, protótipo <c>dominio/automacao.js</c>): uma regra por gatilho e
/// empresa. Desligar é o rollback. O texto aceita as variáveis de <see cref="ModeloTextoAtendimento"/>.
/// </summary>
public class RegraAutomatica
{
    public const int TextoTamanhoMaximo = 1024;

    public Guid Id { get; private set; }
    public Guid EmpresaId { get; private set; }
    public GatilhoAutomacao Gatilho { get; private set; }
    public bool Ligada { get; private set; }
    public string Texto { get; private set; } = null!;
    public DateTime CriadaEm { get; private set; }
    public DateTime AlteradaEm { get; private set; }

    private RegraAutomatica() { }

    public static RegraAutomatica Criar(Guid empresaId, GatilhoAutomacao gatilho, string texto, bool ligada, DateTime agora)
    {
        if (empresaId == Guid.Empty) throw new RegraDeDominioVioladaException("EmpresaId é obrigatório.");
        if (!Enum.IsDefined(gatilho)) throw new RegraDeDominioVioladaException($"Gatilho inválido: {(int)gatilho}.");
        var regra = new RegraAutomatica { Id = Guid.NewGuid(), EmpresaId = empresaId, Gatilho = gatilho, CriadaEm = agora };
        regra.Alterar(texto, ligada, agora);
        return regra;
    }

    public void Alterar(string texto, bool ligada, DateTime agora)
    {
        var novo = RespostaPronta.Obrigatorio(texto, "Texto", TextoTamanhoMaximo);
        // Só valida o que muda: desligar uma regra antiga manda o texto já gravado e não pode voltar 400.
        if (novo != Texto && ModeloTextoAtendimento.ChavesDesconhecidas(novo, Gatilho) is { } desconhecidas)
            throw new RegraDeDominioVioladaException(desconhecidas);
        Texto = novo;
        Ligada = ligada;
        AlteradaEm = agora;
    }

    /// <summary>
    /// #1610: texto do lembrete do link quando a dona ainda não gravou a regra. Só usa <c>{pedido}</c>, que o disparo
    /// sempre preenche: <c>{nome}</c> pode faltar, e variável sem valor não sai.
    /// </summary>
    public const string TextoPadraoCobrancaVencendo =
        "Oi! O link de pagamento do pedido {pedido} vence em poucos minutos. Para garantir o pedido, é só pagar por ele. "
        + "Se precisar de outro link, é só pedir por aqui.";

    /// <summary>
    /// Texto de "Pagamento confirmado" enquanto a dona não grava o dela, com o que o aviso S13 de pago diz (nome e
    /// entrega). Pedido sem horário agendado não tem <c>{faixa}</c>: a automática não sai e o aviso S13 avisa.
    /// </summary>
    public const string TextoPadraoPagamentoConfirmadoSemRecibo =
        "Oi, {nome}! Pagamento recebido. Seu pedido está confirmado para {faixa}.";

    /// <summary>
    /// S89 (plano 24, P5): o padrão de "Pagamento confirmado" leva o recibo em texto. Se algum campo do recibo faltar, sai
    /// <see cref="TextoPadraoPagamentoConfirmadoSemRecibo"/> (<see cref="Renderizar"/>): o aviso nunca some por falta de recibo.
    /// </summary>
    public const string TextoPadraoPagamentoConfirmado =
        "Oi, {nome}! Pagamento recebido do pedido {pedido}: {itens}, total {total}, {forma_pagamento} em {data}. Pronto para {faixa}.";

    /// <summary>
    /// S89: o mesmo padrão quando só a forma de pagamento falta (método que o recibo não nomeia, como "outro"): itens, total
    /// e data seguem, sem a forma e sem vírgula solta.
    /// </summary>
    public const string TextoPadraoPagamentoConfirmadoSemForma =
        "Oi, {nome}! Pagamento recebido do pedido {pedido}: {itens}, total {total} em {data}. Pronto para {faixa}.";

    /// <summary>#2885 (S75, D3): texto sugerido da saudação solta. A regra nasce desligada.</summary>
    public const string TextoPadraoSaudacaoSolta = "Oi! Como a Casa pode ajudar?";

    /// <summary>S87 (plano 24): texto sugerido do primeiro contato. Sem chave: nome não vem em todo contato. A regra nasce desligada.</summary>
    public const string TextoPadraoPrimeiroContato =
        "Oi! Aqui é a Casa. Conta o que você procura que a Casa já responde por aqui.";

    /// <summary>S87 (plano 24): texto sugerido de fora do horário, sem chave. A regra nasce desligada.</summary>
    public const string TextoPadraoForaDoHorario =
        "Oi! A Casa não está atendendo agora. Pode deixar seu pedido por aqui, e a Casa responde quando abrir.";

    /// <summary>
    /// Regra que vale enquanto a empresa não gravou a do gatilho (não é persistida). Nascem ligadas "Pagamento
    /// confirmado" (decisão do Felipe, 23/10, #1765-4) e o lembrete do link (#1610); a saudação solta (#2885), o
    /// primeiro contato e o fora do horário (S87) nascem desligados com texto sugerido; as demais nascem desligadas (nulo).
    /// Salvar a regra, ligada ou desligada, substitui o padrão.
    /// </summary>
    public static RegraAutomatica? Padrao(Guid empresaId, GatilhoAutomacao gatilho, DateTime agora) =>
        gatilho switch
        {
            GatilhoAutomacao.PagamentoConfirmado => Criar(empresaId, gatilho, TextoPadraoPagamentoConfirmado, ligada: true, agora),
            GatilhoAutomacao.CobrancaVencendo => Criar(empresaId, gatilho, TextoPadraoCobrancaVencendo, ligada: true, agora),
            GatilhoAutomacao.SaudacaoSolta => Criar(empresaId, gatilho, TextoPadraoSaudacaoSolta, ligada: false, agora),
            GatilhoAutomacao.PrimeiroContato => Criar(empresaId, gatilho, TextoPadraoPrimeiroContato, ligada: false, agora),
            GatilhoAutomacao.ForaDoHorario => Criar(empresaId, gatilho, TextoPadraoForaDoHorario, ligada: false, agora),
            _ => null
        };

    public string Renderizar(IReadOnlyDictionary<string, string?> valores)
    {
        // S89: recibo incompleto (campo vazio, pedido não achado) cai no texto sem recibo em vez de impedir o aviso.
        var reciboIncompleto = Gatilho == GatilhoAutomacao.PagamentoConfirmado && ModeloTextoAtendimento.UsaRecibo(Texto)
            && (ModeloTextoAtendimento.VariaveisRecibo.Append("pedido")
                .Any(k => !valores.TryGetValue(k, out var v) || string.IsNullOrWhiteSpace(v)));
        if (reciboIncompleto && Texto == TextoPadraoPagamentoConfirmado && SoFaltaAForma(valores))
            return ModeloTextoAtendimento.Renderizar(TextoPadraoPagamentoConfirmadoSemForma, valores, Gatilho);
        return reciboIncompleto
            ? ModeloTextoAtendimento.Renderizar(TextoPadraoPagamentoConfirmadoSemRecibo, valores)
            : ModeloTextoAtendimento.Renderizar(Texto, valores, Gatilho);
    }

    private static bool SoFaltaAForma(IReadOnlyDictionary<string, string?> valores) =>
        ModeloTextoAtendimento.VariaveisRecibo.Append("pedido").Where(k => k != "forma_pagamento")
            .All(k => valores.TryGetValue(k, out var v) && !string.IsNullOrWhiteSpace(v));

    /// <summary>
    /// Na primeira mensagem de uma conversa sai só uma automática: loja fechada na mão vence fora do
    /// horário, que vence o primeiro contato.
    /// </summary>
    public static GatilhoAutomacao GatilhoDaPrimeiraEntrada(bool lojaAberta, bool fechadaNaMao) =>
        lojaAberta ? GatilhoAutomacao.PrimeiroContato
        : fechadaNaMao ? GatilhoAutomacao.LojaFechada
        : GatilhoAutomacao.ForaDoHorario;
}
