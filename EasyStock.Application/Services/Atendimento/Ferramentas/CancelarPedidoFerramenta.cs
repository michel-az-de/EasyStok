using System.Text.Json;
using EasyStock.Application.Ports.Output.Persistence.Pagamentos;
using EasyStock.Application.Services.Notifications;
using EasyStock.Application.Services.Pedidos;
using EasyStock.Application.UseCases.CancelarPedido;
using EasyStock.Application.Ports.Output.Notifications;
using EasyStock.Domain.Enums.Pagamentos;
using EasyStock.Domain.Sales;

namespace EasyStock.Application.Services.Atendimento.Ferramentas;

/// <summary>
/// <c>cancelar_pedido(confirmado, pedido_id?, motivo?)</c> (#2993): o cliente desistiu de pedido que ainda não pagou. Só
/// pedido do cliente da conversa (o id vem do LLM), ainda em <c>Aguardando</c> ou <c>AguardandoPagamento</c>, e só depois do
/// sim explícito dele (<c>confirmado</c>). Quem cancela é o <see cref="CancelarPedidoUseCase"/>, como operador: ele recusa
/// pedido com qualquer pagamento, inclusive parcial, sob o lock do pedido. Pago ou fora do status volta para a equipe.
/// O use case commita sozinho e expira o link no Mercado Pago, por isso corre fora da transação do turno.
/// </summary>
public sealed class CancelarPedidoFerramenta(
    IPedidoRepository pedidos,
    Lazy<CancelarPedidoUseCase> cancelar,
    ICobrancaPedidoRepository cobrancas,
    SaldoFinanceiroPedido saldos,
    INotificadorService notificador,
    ILogger<CancelarPedidoFerramenta>? logger = null) : IFerramentaAgente, IFerramentaForaDaTransacao
{
    public const string Origem = "assistente";
    public const int MotivoTamanhoMaximo = 200;

    /// <summary>Quanto tempo a pergunta "confirma o cancelamento?" vale para o sim do cliente.</summary>
    public static readonly TimeSpan ValidadeDaPergunta = TimeSpan.FromMinutes(30);

    private static readonly StatusPedido[] StatusPermitidos = [StatusPedido.Aguardando, StatusPedido.AguardandoPagamento];

    public string Nome => "cancelar_pedido";

    public string Descricao =>
        "Cancela o pedido do cliente desta conversa que AINDA NÃO FOI PAGO, quando ele desiste. Sem confirmado=true não cancela: " +
        "devolve a pergunta que você deve fazer. Chame com confirmado=true só depois de o cliente responder sim a " +
        "\"confirma o cancelamento?\". Pedido pago, com pagamento parcial ou já em preparo não é cancelado aqui: use escalar_para_dona.";

    public string SchemaJson =>
        $$$"""{"type":"object","properties":{"confirmado":{"type":"boolean","description":"true só depois de o cliente confirmar o cancelamento nesta conversa"},"pedido_id":{"type":"string","description":"Id do pedido; sem ele, o pedido em andamento"},"motivo":{"type":"string","maxLength":{{{MotivoTamanhoMaximo}}},"description":"Motivo dito pelo cliente, em uma frase"}},"required":["confirmado"],"additionalProperties":false}""";

    public async Task<string> ExecutarAsync(ContextoTurnoAgente contexto, JsonElement entrada, CancellationToken ct = default)
    {
        var conversa = contexto.Conversa;
        if (conversa.ClienteId is not { } clienteId)
            return FerramentaJson.Serializar(new { erro = "cliente_sem_pedidos" });

        var pedidoId = Guid.TryParse(FerramentaJson.LerTexto(entrada, "pedido_id"), out var informado)
            ? informado
            : conversa.PedidoEmAndamentoId;
        if (pedidoId is null || pedidoId == Guid.Empty)
            return FerramentaJson.Serializar(new { erro = "pedido_nao_informado" });

        var pedido = await pedidos.GetByIdWithDetailsAsync(contexto.EmpresaId, pedidoId.Value);
        if (pedido is null || pedido.EmpresaId != contexto.EmpresaId || pedido.ClienteId != clienteId)
            return FerramentaJson.Serializar(new { erro = "pedido_nao_encontrado" });
        if (pedido.StatusEnum == StatusPedido.Cancelado)
            return FerramentaJson.Serializar(new { erro = "ja_cancelado" });
        if (!StatusPermitidos.Contains(pedido.StatusEnum))
            return Encaminhar("status_nao_permite");

        // Pré-checagem para não perguntar o que não se pode fazer. Quem decide é o use case, sob o lock do pedido
        // (EfeitosCancelamentoPedido.ExigirPermissao): ele recusa pagamento, inclusive parcial, mesmo que apareça depois.
        var cobrancasDoPedido = await cobrancas.ListarDoPedidoAsync(contexto.EmpresaId, pedido.Id, ct);
        var saldo = await saldos.ConsultarAsync(pedido, ct);
        if (EfeitosCancelamentoPedido.TemPagamento(pedido.TotalPago,
                cobrancasDoPedido.Any(x => x.Status == StatusCobrancaPedido.Paga), saldo.Alocado))
            return Encaminhar("pedido_pago");

        // O sim vale só se a pergunta foi feita num turno anterior, sobre este pedido, e o cliente respondeu depois dela.
        var confirmado = entrada.TryGetProperty("confirmado", out var c) && c.ValueKind == JsonValueKind.True
            && conversa.CancelamentoFoiPerguntado(pedido.Id, contexto.Agora, ValidadeDaPergunta);
        if (!confirmado)
        {
            conversa.RegistrarPerguntaCancelamento(pedido.Id, contexto.Agora);
            return FerramentaJson.Serializar(new
            {
                situacao = "aguardando_confirmacao",
                total = FerramentaJson.FormatarReais(pedido.Total.Valor),
                orientacao = "Pergunte ao cliente: confirma o cancelamento do pedido? Só chame de novo com confirmado=true depois do sim dele, em outra mensagem."
            });
        }

        var motivo = FerramentaJson.LerTexto(entrada, "motivo")?.Trim();
        if (motivo?.Length > MotivoTamanhoMaximo) motivo = motivo[..MotivoTamanhoMaximo];
        try
        {
            var resultado = await cancelar.Value.ExecuteAsync(new CancelarPedidoCommand(contexto.EmpresaId, pedido.Id,
                UsuarioNome: "Assistente", Motivo: string.IsNullOrWhiteSpace(motivo)
                    ? "Cancelado pelo Assistente a pedido do cliente"
                    : $"Cancelado pelo Assistente a pedido do cliente: {motivo}",
                Origem: Origem, StatusPermitidos: StatusPermitidos));
            if (resultado is null) return FerramentaJson.Serializar(new { erro = "pedido_nao_encontrado" });
        }
        catch (UnauthorizedAccessException)
        {
            // EfeitosCancelamentoPedido.ExigirPermissao: operador só cancela pedido sem nenhum pagamento (parcial inclusive).
            return Encaminhar("pedido_pago");
        }
        catch (UseCaseValidationException)
        {
            return Encaminhar("cancelamento_recusado");
        }

        conversa.LimparPerguntaCancelamento();
        if (conversa.PedidoEmAndamentoId == pedido.Id) conversa.DefinirPedidoEmAndamento(null);
        await AvisarEquipeAsync(contexto, ct);
        return FerramentaJson.Serializar(new { situacao = "cancelado", pedido_id = pedido.Id });
    }

    private static string Encaminhar(string erro) => FerramentaJson.Serializar(new
    {
        erro,
        orientacao = "Não cancele. Use escalar_para_dona: a equipe decide com o cliente, inclusive devolução."
    });

    /// <summary>Best-effort: o aviso não desfaz o cancelamento, que já foi gravado.</summary>
    private async Task AvisarEquipeAsync(ContextoTurnoAgente contexto, CancellationToken ct)
    {
        try
        {
            await new PublicadorAvisoEquipe(notificador).AtencaoNoAtendimentoAsync(contexto.EmpresaId, contexto.Conversa.Id,
                contexto.Conversa.ContatoNome, "O Assistente cancelou um pedido não pago a pedido do cliente", ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger?.LogWarning(ex, "Pedido cancelado pelo Assistente na conversa {ConversaId}, aviso à equipe falhou.", contexto.Conversa.Id);
        }
    }
}
