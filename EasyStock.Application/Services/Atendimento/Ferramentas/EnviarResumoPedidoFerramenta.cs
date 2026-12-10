using System.Text.Json;
using EasyStock.Domain.Sales;

namespace EasyStock.Application.Services.Atendimento.Ferramentas;

/// <summary>
/// <c>enviar_resumo_pedido</c> (#2544, S73): manda o resumo do pedido pelo <see cref="EnvioResumoPedido"/>, que também o
/// manda sozinho quando <c>criar_pedido</c> monta o pedido (#3449). Aqui ficam a busca do pedido, a conferência de dono e
/// as recusas que o modelo lê.
/// </summary>
public sealed class EnviarResumoPedidoFerramenta(IPedidoRepository pedidoRepository, EnvioResumoPedido envio) : IFerramentaAgente
{
    public string Nome => "enviar_resumo_pedido";

    public string Descricao =>
        "Manda ao cliente o resumo do pedido como imagem (itens, frete, total, entrega e endereço) para ele conferir. " +
        "Use só para reenviar o resumo de um pedido já criado (ex.: o cliente pediu de novo), com o pedido_id devolvido. " +
        "O resumo de criar_pedido sai sozinho. Peça o ok; com o ok, use enviar_link_pagamento.";

    public string SchemaJson =>
        """{"type":"object","properties":{"pedido_id":{"type":"string","description":"id devolvido por criar_pedido"}},"required":["pedido_id"],"additionalProperties":false}""";

    public async Task<string> ExecutarAsync(ContextoTurnoAgente contexto, JsonElement entrada, CancellationToken ct = default)
    {
        // A grafia nova (pedido_id) é a que o modelo recebe; a antiga (pedidoId) segue aceita.
        if (!Guid.TryParse(FerramentaJson.LerTexto(entrada, "pedido_id") ?? FerramentaJson.LerTexto(entrada, "pedidoId"), out var pedidoId))
            return Recusa("pedido_nao_encontrado", "Use o pedido_id que criar_pedido devolveu.");

        var pedido = await pedidoRepository.GetByIdWithDetailsAsync(contexto.EmpresaId, pedidoId);
        if (pedido is null || !contexto.PedidoEhDaConversa(pedido.Id, pedido.ClienteId))
            return Recusa("pedido_nao_encontrado", "Use o pedido_id que criar_pedido devolveu.");
        if (PedidoStateMachine.EstaFinalizado(pedido.StatusEnum))
            return Recusa("pedido_finalizado",
                "O pedido foi cancelado ou já foi entregue. Se o cliente ainda quiser, monte de novo com criar_pedido.");

        return await envio.EnviarAsync(contexto, pedido, ct) switch
        {
            EnvioResumoPedido.Estado.Enviado => RespostaEnviado(pedido),
            EnvioResumoPedido.Estado.JaEnviado => Recusa("resumo_ja_enviado",
                "O resumo deste pedido já foi enviado nesta conversa. Peça o ok ao cliente; com o ok, use enviar_link_pagamento."),
            EnvioResumoPedido.Estado.Indisponivel => Recusa("resumo_indisponivel", "O resumo não pode sair agora; use escalar_para_dona."),
            _ => Recusa("falha_no_envio", "O resumo não chegou ao cliente. Não diga que mandou; use escalar_para_dona."),
        };
    }

    private static string RespostaEnviado(Pedido pedido) => FerramentaJson.Serializar(new
    {
        enviado = true,
        total = FerramentaJson.FormatarReais(pedido.Total.Valor),
        orientacao = "O resumo chegou ao cliente com o pedido de ok. Responda curto; o link sai com enviar_link_pagamento depois do ok.",
    });

    private static string Recusa(string motivo, string orientacao) =>
        FerramentaJson.Serializar(new { enviado = false, motivo, orientacao });
}
