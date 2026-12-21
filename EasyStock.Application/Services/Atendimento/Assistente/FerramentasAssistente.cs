using EasyStock.Application.Ports.Output.Ai;

namespace EasyStock.Application.Services.Atendimento.Assistente;

/// <summary>#3900: nomes e definições das ferramentas da assistente de atendimento: as 8 de negócio e o silêncio como ação.</summary>
public static class FerramentasAssistente
{
    public const string VerificarEntrega = "verificar_entrega";
    public const string ConsultarDisponibilidade = "consultar_disponibilidade";
    public const string CriarPedido = "criar_pedido";
    public const string AlterarPedido = "alterar_pedido";
    public const string EnviarCobranca = "enviar_cobranca";
    public const string ConsultarPedido = "consultar_pedido";
    public const string CancelarPedido = "cancelar_pedido";
    public const string ChamarHumano = "chamar_humano";
    public const string FicarEmSilencio = "ficar_em_silencio";

    private const string ItensSchema =
        """{"type":"array","minItems":1,"items":{"type":"object","properties":{"item_id":{"type":"string","description":"Id do cardápio."},"quantidade":{"type":"number","description":"Na unidade do item (kg ou un)."}},"required":["item_id","quantidade"]}}""";

    public static IReadOnlyList<FerramentaLlm> Definicoes { get; } =
    [
        new(VerificarEntrega, "Diz se o endereço está na área de entrega e quanto custa o frete. O texto do endereço precisa trazer o CEP (8 dígitos) e o número; sem CEP, peça ao cliente antes.",
            """{"type":"object","properties":{"endereco":{"type":"string"}},"required":["endereco"]}"""),
        new(ConsultarDisponibilidade, "Diz se há estoque ou produção de um item do cardápio para a data pedida. Use antes de afirmar que tem.",
            """{"type":"object","properties":{"item_id":{"type":"string"},"quantidade":{"type":"number"},"data":{"type":"string","description":"AAAA-MM-DD ou AAAA-MM-DDTHH:MM."}},"required":["item_id"]}"""),
        new(CriarPedido, "Cria o rascunho do pedido e devolve itens, frete e total. O total dito ao cliente vem sempre daqui.",
            """{"type":"object","properties":{"itens":""" + ItensSchema + ""","tipo_entrega":{"type":"string","enum":["entrega","retirada"]},"data":{"type":"string","description":"Data da entrega ou da retirada: AAAA-MM-DD ou AAAA-MM-DDTHH:MM."},"endereco":{"type":"string","description":"Obrigatório na entrega."}},"required":["itens","tipo_entrega","data"]}"""),
        new(AlterarPedido, "Altera um pedido ainda não pago e devolve o total recalculado. Mande só o que muda.",
            """{"type":"object","properties":{"pedido_id":{"type":"string"},"itens":""" + ItensSchema + ""","tipo_entrega":{"type":"string","enum":["entrega","retirada"]},"data":{"type":"string"},"endereco":{"type":"string"}},"required":["pedido_id"]}"""),
        new(EnviarCobranca, "Envia a cobrança do pedido depois que o cliente confirmou itens e total. Só Pix ou link de cartão.",
            """{"type":"object","properties":{"pedido_id":{"type":"string"},"forma":{"type":"string","enum":["pix","link_cartao"]}},"required":["pedido_id","forma"]}"""),
        new(ConsultarPedido, "Consulta os pedidos deste cliente: itens, total, data e situação.",
            """{"type":"object","properties":{"pedido_id":{"type":"string","description":"Vazio lista todos."}}}"""),
        new(CancelarPedido, "Cancela um pedido deste cliente que ainda não foi pago. Pedido pago só a dona cancela.",
            """{"type":"object","properties":{"pedido_id":{"type":"string"},"motivo":{"type":"string"}},"required":["pedido_id","motivo"]}"""),
        new(ChamarHumano, "Passa a conversa para a dona e devolve o prazo real de retorno, que deve ser dito ao cliente.",
            """{"type":"object","properties":{"motivo":{"type":"string"},"resumo":{"type":"string"}},"required":["motivo","resumo"]}"""),
        new(FicarEmSilencio, "Encerra o turno sem responder nada. Use quando o contato não é sobre produto ou pedido da loja, ou é outro robô.",
            """{"type":"object","properties":{"motivo":{"type":"string"}},"required":["motivo"]}""")
    ];
}
