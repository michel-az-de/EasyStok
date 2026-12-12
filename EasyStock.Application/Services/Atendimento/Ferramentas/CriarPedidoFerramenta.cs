using System.Globalization;
using System.Text.Json;
using EasyStock.Application.Ports.Output.Notifications;
using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Application.Services.Notifications;
using EasyStock.Application.Services.Storefront;
using EasyStock.Application.UseCases.Atendimento;
using EasyStock.Application.UseCases.Atendimento.Endereco;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Domain.Exceptions.Storefront;

namespace EasyStock.Application.Services.Atendimento.Ferramentas;

/// <summary>
/// <c>criar_pedido</c> (S06 ligada na S11): fecha o pedido da conversa pelo núcleo do checkout (S10,
/// <see cref="CriarPedidoAtendimentoUseCase"/>) sem cobrar (#2544, S73): devolve <c>pedidoId</c> e o resumo. O cliente
/// confere o resumo em imagem (<c>enviar_resumo_pedido</c>) e só com o ok o link sai (<c>enviar_link_pagamento</c>).
///
/// <para>
/// Janela e endereço são opcionais: sem janela, vale a única ativa do dia; sem endereço, o padrão (ou o
/// único) do cliente. Havendo mais de uma opção, devolve a lista para o agente perguntar
/// (<c>listar_janelas</c>, S16, oferece só janelas no prazo; <c>validar_endereco</c> chega na S14).
/// </para>
///
/// <para>
/// Retirada na loja (#3449): com <c>modalidade</c> retirada e <c>horario_retirada</c> dentro de
/// <see cref="JanelaDeRetirada"/>, o pedido sai sem endereço e sem frete (linha de frete zerada). O horário agenda o preparo
/// (<c>AgendadoParaEm</c>, com o corte de agora mais o prazo de preparo) e vai nas observações; não usa janela de entrega
/// nem ocupa vaga. Horário passado ou curto volta como <c>horario_retirada_indisponivel</c>.
/// </para>
/// </summary>
public sealed class CriarPedidoFerramenta(
    CriarPedidoAtendimentoUseCase criarPedido,
    IClienteRepository clienteRepository,
    IStorefrontRepository storefrontRepository,
    IJanelaEntregaRepository janelaRepository,
    INotificadorService notificador,
    IPedidoRepository pedidoRepository,
    IEscaladorConversa escalador) : IFerramentaAgente
{
    /// <summary>#3651: motivo do aviso à equipe quando o pedido nasce na conferência do site (visitante sem cadastro).</summary>
    public const string MotivoPedidoEmConferencia = "pedido de visitante do site sem cadastro: confira contato e endereco na conversa";

    public string Nome => "criar_pedido";

    public string Descricao =>
        "Cria o pedido do cliente desta conversa, ainda sem link de pagamento. Use os ids de consultar_cardapio. " +
        "Devolve pedido_id, itens, frete, total e entrega; se faltar janela ou endereço, devolve as opções para você " +
        "perguntar ao cliente. Para retirada na loja use modalidade retirada e horario_retirada (HH:mm): sem endereço e sem frete; " +
        "sem janela de entrega; fora do horário de retirada devolve o erro com abre e fecha. O resumo sai sozinho para o cliente; peça o ok. Use enviar_resumo_pedido com o pedido_id só para reenviar o resumo de um pedido já criado.";

    public string SchemaJson => """
        {"type":"object","properties":{
          "itens":{"type":"array","minItems":1,"items":{"type":"object","properties":{
            "cardapio_item_id":{"type":"string"},
            "quantidade":{"type":"integer","minimum":1},
            "observacao":{"type":"string"}},
            "required":["cardapio_item_id","quantidade"],"additionalProperties":false}},
          "data_entrega":{"type":"string","description":"AAAA-MM-DD"},
          "janela_id":{"type":"string"},
          "endereco_id":{"type":"string"},
          "observacoes":{"type":"string"},
          "modalidade":{"type":"string","enum":["entrega","retirada"]},
          "horario_retirada":{"type":"string","description":"HH:mm, só para retirada"}},
         "required":["itens","data_entrega"],"additionalProperties":false}
        """;

    public async Task<string> ExecutarAsync(ContextoTurnoAgente contexto, JsonElement entrada, CancellationToken ct = default)
    {
        var conversa = contexto.Conversa;
        // #3744: com pedido em andamento na conversa, não se abre outro em paralelo: a cotação antiga não vira cobrança.
        if (await PedidoEmAndamentoDaConversa.ResolverAsync(pedidoRepository, contexto.EmpresaId, conversa, contexto.Agora, ct) is { } aberto)
            return await RecusarPorPedidoEmAndamentoAsync(contexto, aberto, entrada, ct);
        // #3651: na conferência do site o pedido nasce sem cliente, e o cadastro antigo não é lido nem alterado.
        var conferencia = conversa.ConferenciaDeVisitanteDoSite;
        Guid? clienteId = contexto.ClienteIdEsperado;
        if (!conferencia && clienteId is null)
            return Erro("cliente_nao_identificado");

        var itens = LerItens(entrada);
        if (itens is null)
            return Erro("itens_invalidos");

        if (!DateOnly.TryParseExact(FerramentaJson.LerTexto(entrada, "data_entrega"), "yyyy-MM-dd",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var dataEntrega))
            return Erro("data_entrega_invalida");

        var retirada = string.Equals(FerramentaJson.LerTexto(entrada, "modalidade"), "retirada", StringComparison.OrdinalIgnoreCase);
        TimeOnly horarioRetirada = default;
        if (retirada)
        {
            var fatoJanela = new { retirada_abre = Hora(JanelaDeRetirada.Abre), retirada_fecha = Hora(JanelaDeRetirada.Fecha) };
            if (!TimeOnly.TryParseExact(FerramentaJson.LerTexto(entrada, "horario_retirada"), "HH:mm",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out horarioRetirada))
                return FerramentaJson.Serializar(new { erro = "informe_horario_retirada", fatoJanela.retirada_abre, fatoJanela.retirada_fecha });
            if (!JanelaDeRetirada.Contem(horarioRetirada))
                return FerramentaJson.Serializar(new
                {
                    erro = "horario_retirada_fora_da_janela", horario_informado = Hora(horarioRetirada),
                    fatoJanela.retirada_abre, fatoJanela.retirada_fecha,
                });
        }

        Guid? enderecoId = null;
        if (conferencia)
        {
            // #3651: sem cadastro. O endereço é o que o visitante confirmou na conversa; a lista do cadastro não é lida.
            // Endereço validado depois e ainda não confirmado (pendente) invalida o que foi confirmado antes.
            if (!retirada && (ContextoConversaJson.Ler<EnderecoNormalizado>(conversa, ContextoConversaJson.EnderecoPendente) is not null
                || ContextoConversaJson.Ler<EnderecoNormalizado>(conversa, ContextoConversaJson.EnderecoConfirmadoSite) is not { Completo: true }))
                return FerramentaJson.Serializar(new { erro = "informe_endereco", enderecos = Array.Empty<object>() });
        }
        else
        {
            if (clienteId is not { } idCliente)
                return Erro("cliente_nao_identificado");
            var cliente = await clienteRepository.GetByIdWithDetailsAsync(contexto.EmpresaId, idCliente);
            if (cliente is null)
                return Erro("cliente_nao_identificado");
            if (cliente.Bloqueado)
                return Erro(ClienteBloqueadoException.CodigoErro); // S24: o motivo é interno

            enderecoId = Guid.TryParse(FerramentaJson.LerTexto(entrada, "endereco_id"), out var informado)
                ? informado
                : CriarPedidoAtendimentoUseCase.EnderecoPadrao(cliente);
            if (enderecoId is null && !retirada)
            {
                return FerramentaJson.Serializar(new
                {
                    erro = "informe_endereco",
                    enderecos = cliente.Enderecos.Select(e => new { id = e.Id, endereco = $"{e.Logradouro}, {e.Numero} {e.Bairro}".Trim() })
                });
            }
        }

        // Retirada não usa janela de entrega: não pergunta janela, não ocupa vaga; o horário agenda o preparo.
        var janelaId = retirada ? Guid.Empty
            : Guid.TryParse(FerramentaJson.LerTexto(entrada, "janela_id"), out var janelaInformada)
                ? janelaInformada
                : (Guid?)null;
        if (janelaId is null)
        {
            var janelas = await JanelasDoDiaAsync(contexto.EmpresaId, dataEntrega, ct);
            if (janelas.Count != 1)
                return FerramentaJson.Serializar(new { erro = "informe_janela", janelas = janelas.Select(j => new { id = j.Id, janela = j.Label }) });
            janelaId = janelas[0].Id;
        }

        PedidoReservado reservado;
        try
        {
            reservado = await criarPedido.ExecuteAsync(new CriarPedidoAtendimentoInput(
                contexto.EmpresaId, conversa.Id, clienteId, itens, janelaId.Value, dataEntrega, retirada ? null : enderecoId,
                ObservacoesDoPedido(FerramentaJson.LerTexto(entrada, "observacoes"), retirada, horarioRetirada),
                VinculoRevisaoEsperada: contexto.VinculoRevisaoEsperada,
                SituacaoEsperada: contexto.SituacaoEsperada,
                HorarioRetirada: retirada ? horarioRetirada : null), ct);
        }
        catch (ClienteBloqueadoException)
        {
            return Erro(ClienteBloqueadoException.CodigoErro);
        }
        catch (ContextoPedidoAtendimentoAlteradoException)
        {
            contexto.Interromper();
            return Erro("contexto_alterado");
        }
        catch (JanelaIndisponivelException ex) when (retirada)
        {
            return FerramentaJson.Serializar(new
            {
                erro = "horario_retirada_indisponivel", motivo = ex.Message, horario_informado = Hora(horarioRetirada),
                retirada_abre = Hora(JanelaDeRetirada.Abre), retirada_fecha = Hora(JanelaDeRetirada.Fecha),
            });
        }
        catch (RegraDeDominioVioladaException ex)
        {
            return FerramentaJson.Serializar(new { erro = "pedido_recusado", motivo = ex.Message });
        }

        if (conferencia)
            await new PublicadorAvisoEquipe(notificador).AtencaoNoAtendimentoAsync(contexto.EmpresaId, conversa.Id, conversa.ContatoNome, MotivoPedidoEmConferencia, ct);

        // #3340: o pedido novo muda o que uma consulta da mesma volta descreveu; o status velho não sai no lugar do texto dele.
        contexto.LimparRespostaVerificada();
        contexto.RegistrarPedidoCriado(reservado.Pedido.Id);
        return FerramentaJson.Serializar(new
        {
            pedido_id = reservado.Pedido.Id,
            itens = reservado.Itens.Select(i => new
            {
                nome = i.Nome,
                quantidade = i.Quantidade,
                subtotal = FerramentaJson.FormatarReais(i.Subtotal),
                observacao = i.Observacao,
            }),
            frete = FerramentaJson.FormatarReais(reservado.ItemFrete.PrecoUnitario),
            total = FerramentaJson.FormatarReais(reservado.Total),
            entrega = dataEntrega.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture),
            modalidade = retirada ? "retirada" : "entrega",
            horario_retirada = retirada ? Hora(horarioRetirada) : null,
            orientacao = "Pedido criado, ainda sem link. O resumo já sai sozinho para o cliente: peça o ok; " +
                "com o ok, use enviar_link_pagamento.",
        });
    }

    private static string Hora(TimeOnly hora) => hora.ToString("HH:mm", CultureInfo.InvariantCulture);

    private static string? ObservacoesDoPedido(string? observacoes, bool retirada, TimeOnly horario) =>
        retirada ? string.Join(" ", new[] { $"Retirada na loja às {Hora(horario)}.", observacoes }.Where(t => !string.IsNullOrWhiteSpace(t))) : observacoes;

    private static string Erro(string codigo) => FerramentaJson.Serializar(new { erro = codigo });

    private async Task<string> RecusarPorPedidoEmAndamentoAsync(ContextoTurnoAgente contexto, Pedido aberto, JsonElement entrada, CancellationToken ct)
    {
        var itens = LerItens(entrada);
        if (itens is not null && MesmosItens(aberto, itens))
            return FerramentaJson.Serializar(new
            {
                erro = "pedido_em_andamento", pedido_id = aberto.Id,
                orientacao = "Esta conversa já tem este pedido em andamento. Não crie outro; para reenviar o resumo use enviar_resumo_pedido com o pedido_id.",
            });

        // Pedido diferente do que está em andamento: a conversa vai para a equipe, que confere com a cliente.
        await escalador.EscalarAsync(contexto.EmpresaId, contexto.Conversa, "cliente pediu outro pedido com um pedido em andamento", contexto.Agora, ct);
        return FerramentaJson.Serializar(new
        {
            erro = "pedido_em_andamento", pedido_id = aberto.Id,
            escalado = contexto.Conversa.Situacao != SituacaoConversa.Automatica,
            orientacao = "A cliente pediu algo diferente do pedido em andamento. Não cote nem crie outro pedido; a equipe vai responder.",
        });
    }

    /// <summary>Mesmos pratos, variações e quantidades (sem frete, sem truncar). Linha sem item do cardápio não bate: a equipe confere.</summary>
    private static bool MesmosItens(Pedido aberto, List<ItemPedidoCheckout> itens)
    {
        var doAberto = aberto.Itens.Where(i => !i.EhLinhaDeFrete).ToList();
        if (doAberto.Any(i => i.CardapioItemId is null)) return false;
        var linhasAbertas = doAberto
            .Select(i => (Id: i.CardapioItemId!.Value, Variacao: i.CardapioItemVariacaoId, Qtd: i.Quantidade))
            .OrderBy(x => x.Id).ThenBy(x => x.Variacao).ThenBy(x => x.Qtd).ToList();
        var linhasAgora = itens
            .Select(i => (Id: i.CardapioItemId, Variacao: i.VariacaoId, Qtd: (decimal)i.Qtd))
            .OrderBy(x => x.Id).ThenBy(x => x.Variacao).ThenBy(x => x.Qtd).ToList();
        return linhasAbertas.SequenceEqual(linhasAgora);
    }

    private static List<ItemPedidoCheckout>? LerItens(JsonElement entrada)
    {
        if (entrada.ValueKind != JsonValueKind.Object
            || !entrada.TryGetProperty("itens", out var lista)
            || lista.ValueKind != JsonValueKind.Array)
            return null;

        var itens = new List<ItemPedidoCheckout>();
        foreach (var item in lista.EnumerateArray())
        {
            if (!Guid.TryParse(FerramentaJson.LerTexto(item, "cardapio_item_id"), out var cardapioItemId)
                || !item.TryGetProperty("quantidade", out var qtd)
                || qtd.ValueKind != JsonValueKind.Number
                || !qtd.TryGetInt32(out var quantidade)
                || quantidade < 1)
                return null;
            itens.Add(new ItemPedidoCheckout(cardapioItemId, quantidade, FerramentaJson.LerTexto(item, "observacao")));
        }
        return itens.Count == 0 ? null : itens;
    }

    private async Task<IReadOnlyList<Domain.Entities.Storefront.JanelaEntrega>> JanelasDoDiaAsync(
        Guid empresaId, DateOnly data, CancellationToken ct)
    {
        var storefront = await storefrontRepository.GetByEmpresaAsync(empresaId, ct);
        if (storefront is null) return [];
        var janelas = await janelaRepository.GetAtivasDoStorefrontAsync(storefront.Id, ct);
        return janelas.Where(j => j.DiaDaSemana == (int)data.DayOfWeek).OrderBy(j => j.HoraInicio).ToList();
    }
}
