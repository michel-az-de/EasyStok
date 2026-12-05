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
/// <item>S89, só com <c>recibo</c>: <c>{itens}</c>, <c>{total}</c>, <c>{forma_pagamento}</c> e <c>{data}</c>, lidos do pedido
/// no banco. Falha ao ler ou campo sem dado deixa a chave nula e o aviso cai no texto sem recibo.</item>
/// </list>
/// </summary>
public sealed class VariaveisAtendimento(IClienteRepository clientes, IPedidoRepository pedidos, ILogger<VariaveisAtendimento>? logger = null)
{
    /// <summary>Brasil sem horário de verão desde 2019: offset fixo, sem depender do banco de fusos do SO.</summary>
    private static readonly TimeSpan FusoSaoPaulo = TimeSpan.FromHours(-3);

    public async Task<IReadOnlyDictionary<string, string?>> ResolverAsync(
        Guid empresaId, Conversa conversa, Guid? clienteId = null, Guid? pedidoId = null, CancellationToken ct = default,
        bool recibo = false)
    {
        ArgumentNullException.ThrowIfNull(conversa);

        var idCliente = clienteId ?? conversa.ClienteId;
        var cliente = idCliente is { } c ? await clientes.GetByIdAsync(empresaId, c) : null;
        var nome = NomesDeContato.PrimeiroNome(cliente?.Nome) ?? NomesDeContato.PrimeiroNome(conversa.ContatoNome);

        var idPedido = pedidoId ?? conversa.PedidoEmAndamentoId;
        string? faixa = null;
        Pedido? pedidoDoRecibo = null;
        if (idPedido is { } p)
        {
            // S89: recibo lê o pedido uma vez, com os detalhes; sem eles (falha ou nulo) a faixa segue pela leitura simples.
            if (recibo) pedidoDoRecibo = await LerComDetalhesAsync(empresaId, p);
            var pedido = pedidoDoRecibo ?? await pedidos.GetByIdAsync(empresaId, p);
            if (pedido?.AgendadoParaEm is { } agendado)
                faixa = DateTime.SpecifyKind(agendado, DateTimeKind.Utc).Add(FusoSaoPaulo)
                    .ToString("dd/MM 'às' HH:mm", CultureInfo.InvariantCulture);
        }

        var valores = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["nome"] = nome,
            ["pedido"] = idPedido is { } id ? NumeroDoPedido(id, conversa) : null,
            ["faixa"] = faixa,
        };
        if (recibo && idPedido is not null) PreencherRecibo(valores, pedidoDoRecibo);
        return valores;
    }

    private async Task<Pedido?> LerComDetalhesAsync(Guid empresaId, Guid pedidoId)
    {
        try { return await pedidos.GetByIdWithDetailsAsync(empresaId, pedidoId); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger?.LogWarning(ex, "Recibo S89 sem detalhes do pedido {PedidoId}: o aviso sai sem recibo.", pedidoId);
            return null;
        }
    }

    private void PreencherRecibo(Dictionary<string, string?> valores, Pedido? pedido)
    {
        foreach (var chave in ModeloTextoAtendimento.VariaveisRecibo) valores[chave] = null;
        if (pedido is null) return;

        // O recibo é um extra: sem ele o aviso de pagamento sai com o texto sem recibo.
        var produtos = pedido.Itens.Where(i => !i.EhLinhaDeFrete).ToList();
        var linhas = produtos.Where(i => !string.IsNullOrWhiteSpace(i.Nome) && i.Quantidade > 0).Take(10)
            .Select(i => $"{i.Quantidade.ToString("0.###", Cultura.PtBr)}x {i.Nome.Trim()}").ToList();
        if (produtos.Count > linhas.Count && linhas.Count > 0) linhas.Add("e mais itens");
        valores["itens"] = linhas.Count == 0 ? null : string.Join(", ", linhas);

        decimal total = pedido.Total;
        valores["total"] = total > 0 ? $"R$ {total.ToString("N2", Cultura.PtBr)}" : null;

        var pagamentos = pedido.Pagamentos.OrderByDescending(p => p.PagoEm).ToList();
        if (pagamentos.Count > 0)
        {
            valores["forma_pagamento"] = FormasDoPagamento(pagamentos);
            valores["data"] = DateTime.SpecifyKind(pagamentos[0].PagoEm, DateTimeKind.Utc).Add(FusoSaoPaulo)
                .ToString("dd/MM 'às' HH:mm", CultureInfo.InvariantCulture);
        }

        var faltam = ModeloTextoAtendimento.VariaveisRecibo.Where(k => valores[k] is null).ToList();
        if (faltam.Count > 0)
            logger?.LogWarning("Recibo S89 incompleto no pedido {PedidoId} (faltou {Chaves}; método {Metodos}): sai o texto sem recibo ou sem a forma.",
                pedido.Id, string.Join(", ", faltam), string.Join(", ", pagamentos.Select(p => p.Metodo)));
    }

    /// <summary>Formas distintas ("Pix e dinheiro"); com alguma não nomeada no meio, "pagamento misto"; só uma não nomeada, nulo.</summary>
    private static string? FormasDoPagamento(List<PedidoPagamento> pagamentos)
    {
        var metodos = pagamentos.Select(p => p.Metodo?.Trim().ToLowerInvariant()).Distinct().ToList();
        var nomes = metodos.Select(FormaDePagamento).ToList();
        if (metodos.Count == 1) return nomes[0];
        if (nomes.Any(n => n is null)) return "pagamento misto";
        return nomes.Count == 2 ? $"{nomes[0]} e {nomes[1]}" : $"{string.Join(", ", nomes.Take(nomes.Count - 1))} e {nomes[^1]}";
    }

    private static string? FormaDePagamento(string? metodo) => metodo switch
    {
        "pix" => "Pix",
        "dinheiro" => "dinheiro",
        "credito" => "cartão de crédito",
        "debito" => "cartão de débito",
        "transferencia" => "transferência",
        _ => null,
    };

    /// <summary>
    /// #2004: o número do pedido que o cliente lê, igual no aviso S13 ("pedido nº 12") e nas automáticas ("pedido {pedido}"):
    /// a comanda da conversa quando ela é a do pedido, senão o <see cref="CodigoCurto.De"/>. A comanda é da conversa, não do
    /// pedido: sem <paramref name="conversaEhDoPedido"/> (quem já achou a conversa pelo pedido), só vale se o pedido é o
    /// que a conversa tem em andamento.
    /// </summary>
    public static string NumeroDoPedido(Guid pedidoId, Conversa? conversa, bool conversaEhDoPedido = false) =>
        conversa is { NumeroComanda: > 0 } && (conversaEhDoPedido || conversa.PedidoEmAndamentoId == pedidoId)
            ? conversa.NumeroComanda.ToString(CultureInfo.InvariantCulture)
            : CodigoCurto.De(pedidoId);
}
