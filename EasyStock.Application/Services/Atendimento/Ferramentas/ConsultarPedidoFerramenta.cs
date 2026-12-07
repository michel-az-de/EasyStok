using System.Text.Json;
using EasyStock.Application.UseCases.ObterPedidoDetalhes;
using EasyStock.Application.Services.Pedidos;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.UseCases.Atendimento.Comanda;
using EasyStock.Domain.Sales;

namespace EasyStock.Application.Services.Atendimento.Ferramentas;

/// <summary>
/// <c>consultar_pedido(pedido_id?)</c>: status e previsão do pedido. Sem id, usa o pedido em andamento
/// da conversa ou o último do cliente ainda não finalizado. Só devolve pedido do cliente da conversa: o id vem do LLM e
/// não pode abrir pedido de outra pessoa.
/// </summary>
public sealed class ConsultarPedidoFerramenta(
    IPedidoRepository pedidoRepository,
    ObterPedidoDetalhesUseCase obterPedidoDetalhes,
    IConfiguracaoAtendimentoRepository configuracaoRepository, SaldoFinanceiroPedido saldos,
    ICreditoClienteComandaRepository creditos, ComandaClienteUseCase? comanda = null,
    ILinkCardapioConversaRepository? links = null) : IFerramentaAgente
{
    public string Nome => "consultar_pedido";

    public string Descricao =>
        "Consulta status, itens e previsão de um pedido do cliente desta conversa. Sem pedido_id, usa o pedido " +
        "em andamento; sem pedido em andamento, devolve só o resumo do último pedido, que é passado e não deve ser " +
        "confundido com o pedido que o cliente está fazendo agora. Horários em horário de Brasília.";

    public string SchemaJson =>
        """{"type":"object","properties":{"pedido_id":{"type":"string","description":"Id do pedido, se o cliente informou"}},"additionalProperties":false}""";

    public async Task<string> ExecutarAsync(ContextoTurnoAgente contexto, JsonElement entrada, CancellationToken ct = default)
    {
        var conversa = contexto.Conversa;
        // #3651: na conferência do site não há cadastro: sem pedido_id, nunca se lista o histórico.
        var clienteId = conversa.ClienteId;
        if (clienteId is null && !conversa.ConferenciaDeVisitanteDoSite)
            return FerramentaJson.Serializar(new { erro = "cliente_sem_pedidos" });

        var pedidoId = Guid.TryParse(FerramentaJson.LerTexto(entrada, "pedido_id"), out var informado)
            ? informado
            : conversa.PedidoEmAndamentoId;
        // F8 (#3662): o vínculo da conversa pode apontar para comanda já cancelada ou entregue; isso não é o pedido atual.
        if (pedidoId is { } vinculado && vinculado != informado && vinculado != Guid.Empty
            && await pedidoRepository.GetByIdAsync(contexto.EmpresaId, vinculado) is { EmpresaId: var empresaDoVinculo } finalizado
            && empresaDoVinculo == contexto.EmpresaId && finalizado.EstaFinalizado)
            pedidoId = null;
        if (pedidoId == Guid.Empty)
            return FerramentaJson.Serializar(new { erro = "pedido_nao_encontrado" });
        if (pedidoId is null)
        {
            if (clienteId is not { } donoId)
                return FerramentaJson.Serializar(new { erro = "cliente_sem_pedidos" });
            var ultimo = (await pedidoRepository.ListByClienteAsync(contexto.EmpresaId, donoId, max: 1)).FirstOrDefault();
            if (ultimo is null)
                return FerramentaJson.Serializar(new { erro = "cliente_sem_pedidos" });
            // #2515: pedido finalizado não é o atendimento em andamento (#2126). Virar resposta verificada fazia o "2"
            // da lista de janelas receber "Situação registrada: Cancelado... Falta pagar" de um pedido de dias atrás.
            if (ultimo.EstaFinalizado)
                return FerramentaJson.Serializar(new
                {
                    erro = "sem_pedido_em_andamento",
                    ultimoPedido = new
                    {
                        pedido_id = ultimo.Id,
                        situacao = StatusPedidoVocabulario.RotuloLojista(ultimo.StatusEnum),
                        criadoEm = Brasilia(ultimo.CriadoEm),
                        canceladoEm = ultimo.CanceladoEm is { } canceladoUltimo ? Brasilia(canceladoUltimo) : null,
                        entregueEm = ultimo.EntreguEm is { } entregue ? Brasilia(entregue) : null
                    },
                    orientacao = "Não há pedido em andamento. Só fale do último pedido se o cliente perguntar dele; " +
                        "para os detalhes, chame de novo com o pedido_id."
                });
            pedidoId = ultimo.Id;
        }

        var detalhe = await obterPedidoDetalhes.ExecuteAsync(new ObterPedidoDetalhesQuery(contexto.EmpresaId, pedidoId.Value, MaxEventos: 20), ct);
        if (detalhe is null || !contexto.PedidoEhDaConversa(detalhe.Pedido.Id, detalhe.Pedido.ClienteId))
            return FerramentaJson.Serializar(new { erro = "pedido_nao_encontrado" });

        var configuracao = await configuracaoRepository.GetByEmpresaIdAsync(contexto.EmpresaId);
        var p = detalhe.Pedido;
        var pedido = await pedidoRepository.GetByIdWithDetailsAsync(contexto.EmpresaId, p.Id);
        if (pedido is null || pedido.EmpresaId != contexto.EmpresaId || !contexto.PedidoEhDaConversa(pedido.Id, pedido.ClienteId))
            return FerramentaJson.Serializar(new { erro = "pedido_nao_encontrado" });
        var financeiro = await saldos.ConsultarAsync(pedido, ct);
        ComandaClienteResult? estado = null;
        if (links is not null && comanda is not null)
        {
            var ultimo = (await links.ListarDaConversaAsync(contexto.EmpresaId, conversa.Id, contexto.Agora.AddDays(-1), ct))
                .FirstOrDefault(l => l.PedidoRegistradoId == pedido.Id);
            if (ultimo is not null) estado = await comanda.EstadoAsync(ultimo, ct);
        }

        var cupons = clienteId is { } cliente ? await creditos.ListarAsync(contexto.EmpresaId, cliente, ct) : [];
        // #2515: pedido cancelado não cobra nada nem tem entrega a prever.
        var cancelado = pedido.StatusEnum == StatusPedido.Cancelado;
        var faltaPagar = cancelado ? 0 : Math.Max(0, p.Total - financeiro.Alocado);
        // F8 (#3662): pedido finalizado (cancelado ou entregue) vai só como fato estruturado. O texto verificado sai direto
        // ao cliente (FinalizacaoDoTurno) e vazava a comanda velha. Mesma regra de AgenteAtendimentoService.cs:140.
        if (!pedido.EstaFinalizado)
        {
            // Texto em linguagem de cliente: sem rótulo de lojista nem termos de livro-caixa (recebido, alocado, reservado).
            var numero = conversa.NumeroComanda > 0 && conversa.PedidoEmAndamentoId == p.Id ? $" #{conversa.NumeroComanda}" : $" de {Brasilia(p.CriadoEm)}";
            var situacao = StatusPedidoVocabulario.RotuloLojista(pedido.StatusEnum).ToLowerInvariant();
            var resposta = new List<string>
            {
                $"Seu pedido{numero} está {situacao}. Total {FerramentaJson.FormatarReais(p.Total)}" +
                    (financeiro.Alocado > 0 ? $", pago {FerramentaJson.FormatarReais(financeiro.Alocado)}" : "") +
                    (faltaPagar > 0 ? $", falta {FerramentaJson.FormatarReais(faltaPagar)}." : "."),
            };
            if (financeiro.Devolvido > 0) resposta.Add($"Devolvido: {FerramentaJson.FormatarReais(financeiro.Devolvido)}.");
            if (financeiro.Reservado > 0) resposta.Add($"Devolução em andamento: {FerramentaJson.FormatarReais(financeiro.Reservado)}.");
            if (financeiro.ConvertidoEmCupom > 0) resposta.Add($"Crédito em cupom: {FerramentaJson.FormatarReais(financeiro.ConvertidoEmCupom)}.");
            if (financeiro.CupomAplicado > 0) resposta.Add($"Cupom aplicado ao pedido: {FerramentaJson.FormatarReais(financeiro.CupomAplicado)}.");
            resposta.Add(
                estado?.Pedido?.Janela is { } janela
                    ? $"Entrega agendada para {janela.Data:dd/MM/yyyy}, das {janela.HoraInicio:HH:mm} às {janela.HoraFim:HH:mm}."
                    : p.AgendadoParaEm is { } agendado
                        ? $"Data de entrega registrada: {HorarioBrasil.ConverterParaBrasilia(agendado):dd/MM/yyyy}. A equipe pode conferir a janela com você."
                        : "Sem previsão de entrega registrada.");
            if (estado?.Acerto is { Tipo: "estorno" } acerto)
                foreach (var devolucao in acerto.Devolucoes)
                    resposta.Add($"Solicitação de devolução desta alteração: {FerramentaJson.FormatarReais(devolucao.Valor)}, " +
                        (devolucao.Situacao switch { "confirmado" => "registrada", "recusado" => "recusada, não confirmada pelo provedor", _ => "pendente" }) + ".");
            if (estado?.Acerto is { Tipo: "cupom", CodigoCupom: not null, SaldoCupom: { } saldo } cupom)
                resposta.Add($"Cupom {cupom.CodigoCupom}. Saldo atual: {FerramentaJson.FormatarReais(saldo)}.");
            if (estado?.Envio?.CupomAplicado is { } aplicado)
                resposta.Add($"Cupom {aplicado.Codigo}: crédito aplicado de {FerramentaJson.FormatarReais(aplicado.Valor)}. Saldo atual: {FerramentaJson.FormatarReais(aplicado.SaldoCupom)}.");
            foreach (var cupomDisponivel in cupons)
                resposta.Add($"Cupom disponível {cupomDisponivel.Codigo}: {FerramentaJson.FormatarReais(cupomDisponivel.Saldo)}.");
            if (financeiro.Devolvido > 0 || financeiro.Reservado > 0 || estado?.Acerto?.Tipo == "estorno")
                resposta.Add("O registro de devolução no sistema não comprova o crédito na sua conta. A equipe pode conferir isso com você.");
            contexto.RegistrarRespostaVerificada(string.Join("\n", resposta));
        }

        return FerramentaJson.Serializar(new
        {
            pedido_id = p.Id,
            numeroComanda = conversa.PedidoEmAndamentoId == p.Id ? conversa.NumeroComanda : 0,
            situacao = StatusPedidoVocabulario.RotuloLojista(pedido.StatusEnum),
            status = p.Status,
            total = FerramentaJson.FormatarReais(p.Total),
            pago = FerramentaJson.FormatarReais(financeiro.Alocado),
            recebido = FerramentaJson.FormatarReais(financeiro.Recebido),
            faltaPagar = FerramentaJson.FormatarReais(faltaPagar),
            financeiro,
            acerto = estado?.Acerto,
            cupomAplicado = estado?.Envio?.CupomAplicado,
            cupons = cupons.Select(c => new { codigo = c.Codigo, saldo = c.Saldo }),
            criadoEm = Brasilia(p.CriadoEm),
            agendadoPara = p.AgendadoParaEm is { } a ? Brasilia(a) : null,
            entregueEm = p.EntreguEm is { } e ? Brasilia(e) : null,
            canceladoEm = p.CanceladoEm is { } c ? Brasilia(c) : null,
            previsao = p.AgendadoParaEm is null ? "sem previsão registrada" : null,
            tempoPreparoMinutos = configuracao?.TempoPreparoPadraoMinutos
                ?? Domain.Entities.Atendimento.ConfiguracaoAtendimento.CriarPadrao(contexto.EmpresaId).TempoPreparoPadraoMinutos,
            itens = detalhe.Itens.Select(i => new { nome = i.Nome, quantidade = i.Quantidade, unidade = i.Unidade })
        });
    }

    private static string Brasilia(DateTime utc) => HorarioBrasil.ConverterParaBrasilia(utc).ToString("dd/MM/yyyy HH:mm");
}
