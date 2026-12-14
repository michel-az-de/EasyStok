using System.Globalization;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.ValueObjects;

namespace EasyStock.Application.Services.Atendimento;

/// <summary>
/// Valores das variáveis de <see cref="ModeloTextoAtendimento"/> para uma conversa (S42). O que a conversa
/// não tem fica nulo, e o render recusa: nunca sai <c>{pedido}</c> literal para o cliente.
/// <list type="bullet">
/// <item><c>{nome}</c>: primeiro nome do cliente vinculado, senão o nome do perfil do contato.</item>
/// <item><c>{pedido}</c>: o número que o cliente lê (<see cref="NumeroDoPedido"/>): a comanda da conversa, senão os 8
/// primeiros caracteres do id do pedido (o mesmo código curto do resto do sistema).</item>
/// <item><c>{faixa}</c>: horário agendado do pedido, no fuso de São Paulo.</item>
/// </list>
/// </summary>
public sealed class VariaveisAtendimento(IClienteRepository clientes, IPedidoRepository pedidos)
{
    public async Task<IReadOnlyDictionary<string, string?>> ResolverAsync(
        Guid empresaId, Conversa conversa, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(conversa);

        var cliente = conversa.ClienteId is { } c ? await clientes.GetByIdAsync(empresaId, c) : null;
        var nome = NomesDeContato.PrimeiroNome(cliente?.Nome) ?? NomesDeContato.PrimeiroNome(conversa.ContatoNome);

        var idPedido = conversa.PedidoEmAndamentoId;
        string? faixa = null;
        if (idPedido is { } p)
        {
            var pedido = await pedidos.GetByIdAsync(empresaId, p);
            if (pedido?.AgendadoParaEm is { } agendado)
                faixa = HorarioBrasil.ConverterParaBrasilia(agendado)
                    .ToString("dd/MM 'às' HH:mm", CultureInfo.InvariantCulture);
        }

        return new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["nome"] = nome,
            ["pedido"] = idPedido is { } id ? NumeroDoPedido(id, conversa) : null,
            ["faixa"] = faixa,
        };
    }

    /// <summary>
    /// #2004: o número do pedido que o cliente lê, igual na cobrança, no reembolso e nas respostas prontas
    /// (<c>{pedido}</c>): a comanda da conversa quando ela é a do pedido, senão o <see cref="CodigoCurto.De"/>. A comanda
    /// é da conversa, não do pedido: só vale se o pedido é o que a conversa tem em andamento.
    /// </summary>
    public static string NumeroDoPedido(Guid pedidoId, Conversa? conversa) =>
        conversa is { NumeroComanda: > 0 } && conversa.PedidoEmAndamentoId == pedidoId
            ? conversa.NumeroComanda.ToString(CultureInfo.InvariantCulture)
            : CodigoCurto.De(pedidoId);
}
