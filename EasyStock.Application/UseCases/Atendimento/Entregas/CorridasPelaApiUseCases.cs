using EasyStock.Application.Events.Pedidos;
using EasyStock.Application.Ports.Output.Integration;
using EasyStock.Application.Ports.Output.Integration.Logistica;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Domain.Sales;
using EasyStock.Domain.ValueObjects;

namespace EasyStock.Application.UseCases.Atendimento.Entregas;

// #2160 (ADR-0064): corrida chamada pela API do provedor. O operador cota e chama; depois disso o status vem
// do provedor (webhook, consulta de contingência ou o "atualizar" da tela), sempre por reconsulta.

public sealed record CorridaApiResult(
    Guid Id, Guid ViagemId, EmpresaEntregador Provedor, StatusCorrida Status, VeiculoCorrida? Veiculo, int CustoCentavos,
    int? CustoCotadoCentavos, string? IdExterno, string? LinkRastreio, string? Motorista, string? MotoristaTelefone,
    string? MotoristaPlaca, DateTime RegistradoEm, DateTime? EncerradaEm, bool PodeCancelar,
    int GorjetaCentavos = 0, DateTime? CancelaSemCustoAte = null, bool ConferirNoProvedor = false)
{
    internal static CorridaApiResult De(CorridaExterna c, DateTime agora) => new(
        c.Id, c.ViagemId, c.Provedor, c.Status ?? StatusCorrida.Falha, c.Veiculo, c.CustoCentavos, c.CustoCotadoCentavos,
        c.IdExterno, c.LinkRastreio, c.Motorista, c.MotoristaTelefone, c.MotoristaPlaca, c.RegistradoEm, c.EncerradaEm,
        c.PodeCancelar(agora), c.GorjetaCentavos, c.CancelaSemCustoAte, c.AguardaConferencia(agora));
}

public sealed record CotacaoCorridaResult(
    string CotacaoId, EmpresaEntregador Provedor, VeiculoCorrida Veiculo, int ValorCentavos, DateTimeOffset ExpiraEm, int? DistanciaMetros);

public sealed record CotarCorridaInput(Guid EmpresaId, Guid ViagemId, VeiculoCorrida Veiculo, DateTimeOffset? AgendarPara);

public sealed record ChamarCorridaInput(
    Guid EmpresaId, Guid UsuarioId, Guid ViagemId, string CotacaoId, VeiculoCorrida Veiculo, string? Observacao);

/// <summary>Monta coleta, entrega e contatos da viagem de uma parada só (R7) para o provedor.</summary>
internal sealed class MontagemCorrida(IViagemRepository viagens, IPedidoRepository pedidos, IStorefrontRepository storefronts)
{
    public sealed record Dados(Viagem Viagem, Domain.Entities.Pedido Pedido, PontoCorrida Coleta, PontoCorrida Entrega,
        ContatoCorrida Remetente, ContatoCorrida Destinatario);

    public async Task<Dados> MontarAsync(Guid empresaId, Guid viagemId, CancellationToken ct)
    {
        var viagem = await viagens.ObterAsync(empresaId, viagemId, ct) ?? throw new ViagemNaoEncontradaException(viagemId);
        if (viagem.Situacao != SituacaoViagem.Montando)
            throw new UseCaseValidationException("Só viagem montando chama corrida.");
        if (viagem.Paradas.Count != 1)
            throw new UseCaseValidationException("A corrida pela API leva um pedido por vez: deixe uma parada só nesta viagem.");

        var pedidoId = viagem.Paradas.Single().PedidoId;
        var pedido = await pedidos.GetByIdAsync(empresaId, pedidoId) ?? throw new PedidoNaoEncontradoParaViagemException(pedidoId);
        if (pedido.EntregaLat is not { } lat || pedido.EntregaLng is not { } lng || string.IsNullOrWhiteSpace(pedido.EnderecoEntrega))
            throw new UseCaseValidationException($"Pedido {CodigoCurto.De(pedidoId)} sem endereço localizado no mapa. Confirme o endereço antes de chamar a corrida.");
        if (string.IsNullOrWhiteSpace(pedido.ClienteNome) || string.IsNullOrWhiteSpace(pedido.ClienteTelefone))
            throw new UseCaseValidationException($"Pedido {CodigoCurto.De(pedidoId)} sem nome ou telefone de quem recebe.");

        var loja = await storefronts.GetByEmpresaAsync(empresaId, ct);
        if (loja?.CozinhaLat is not { } origemLat || loja.CozinhaLng is not { } origemLng)
            throw new UseCaseValidationException("A localização da cozinha não está configurada. Configure em Gestão > Entregas.");
        if (string.IsNullOrWhiteSpace(loja.WhatsappPedidos))
            throw new UseCaseValidationException("O telefone de pedidos da loja não está configurado: o motorista liga para ele na coleta.");

        var endereco = string.Join(", ", new[] { pedido.EnderecoEntrega, pedido.ClienteApt, pedido.BairroEntrega, pedido.CepEntrega }
            .Where(p => !string.IsNullOrWhiteSpace(p)));
        return new Dados(viagem, pedido,
            new PontoCorrida(origemLat, origemLng, loja.TituloPublico),
            new PontoCorrida(lat, lng, endereco),
            new ContatoCorrida(loja.TituloPublico, loja.WhatsappPedidos),
            new ContatoCorrida(pedido.ClienteNome, pedido.ClienteTelefone));
    }
}

public sealed class CotarCorridaUseCase(
    IViagemRepository viagens, IPedidoRepository pedidos, IStorefrontRepository storefronts, ILogisticaGateway gateway)
{
    public async Task<CotacaoCorridaResult> ExecuteAsync(CotarCorridaInput input, CancellationToken ct = default)
    {
        var dados = await new MontagemCorrida(viagens, pedidos, storefronts).MontarAsync(input.EmpresaId, input.ViagemId, ct);
        if (!await gateway.ConectadoAsync(input.EmpresaId, ct)) throw new LogisticaNaoConectadaException(gateway.Provedor.ToString());
        var cotacao = await Provedor.ChamarAsync(() => gateway.CotarAsync(input.EmpresaId,
            new PedidoCotacaoCorrida(dados.Coleta, dados.Entrega, input.Veiculo, input.AgendarPara), ct));
        return new CotacaoCorridaResult(cotacao.CotacaoId, gateway.Provedor, input.Veiculo, cotacao.ValorCentavos, cotacao.ExpiraEm, cotacao.DistanciaMetros);
    }
}

/// <summary>
/// Chama a corrida de uma cotação. A corrida é gravada <c>Solicitando</c> antes do POST (R4) e o índice de uma em
/// curso por viagem barra o segundo clique. Recusa definitiva encerra a corrida; timeout deixa para a reconsulta.
/// </summary>
public sealed class ChamarCorridaUseCase(
    IViagemRepository viagens, IPedidoRepository pedidos, IStorefrontRepository storefronts, ICorridaExternaRepository corridas,
    ILogisticaGateway gateway, IUnitOfWork unitOfWork, TimeProvider relogio, ILogger<ChamarCorridaUseCase> logger)
{
    public async Task<CorridaApiResult> ExecuteAsync(ChamarCorridaInput input, CancellationToken ct = default)
    {
        var dados = await new MontagemCorrida(viagens, pedidos, storefronts).MontarAsync(input.EmpresaId, input.ViagemId, ct);
        // R8: a coleta põe o pedido em "saiu para entrega"; de "preparando" a transição derrubaria a viagem.
        if (dados.Pedido.StatusEnum != StatusPedido.Pronto)
            throw new UseCaseValidationException($"Pedido {CodigoCurto.De(dados.Pedido.Id)} ainda não está pronto: a corrida só sai com o pedido pronto.");
        if (!await gateway.ConectadoAsync(input.EmpresaId, ct)) throw new LogisticaNaoConectadaException(gateway.Provedor.ToString());

        var cotacao = await Provedor.ChamarAsync(() => gateway.ObterCotacaoAsync(input.EmpresaId, input.CotacaoId, ct));
        if (cotacao.ExpiraEm <= relogio.GetUtcNow())
            throw new UseCaseValidationException("A cotação venceu. Cote de novo para ver o preço atual.");
        if (cotacao.Coleta is null || cotacao.Entrega is null)
            logger.LogWarning("Cotação {CotacaoId} da viagem {ViagemId} voltou sem o ponto de {Ponto}: o endereço não foi conferido.",
                cotacao.CotacaoId, input.ViagemId, cotacao.Coleta is null ? "coleta" : "entrega");
        // entregas-4: a cotação guarda o destino e a coleta de quando foi feita; outra viagem ou parada trocada depois não vale.
        if (PontoDivergente(cotacao.Coleta, dados.Coleta) || PontoDivergente(cotacao.Entrega, dados.Entrega))
            throw new UseCaseValidationException("Esta cotação é de outro endereço (a parada mudou depois de cotar). Cote de novo.");

        var corrida = Regra.Validar(() => CorridaExterna.SolicitarPorApi(
            dados.Viagem, gateway.Provedor, input.Veiculo, cotacao.CotacaoId, cotacao.ValorCentavos, input.UsuarioId, Agora));
        await corridas.AddAsync(corrida, ct);
        try
        {
            await unitOfWork.CommitAsync();
        }
        catch (Exception ex) when (unitOfWork.EhViolacaoDeUnicidade(ex))
        {
            unitOfWork.DescartarAlteracoesPendentes();
            throw new UseCaseValidationException("Esta viagem já tem uma corrida em curso. Acompanhe ou cancele a que está aberta.");
        }

        try
        {
            var observacao = string.IsNullOrWhiteSpace(input.Observacao) ? null : input.Observacao.Trim();
            var situacao = await gateway.ChamarAsync(input.EmpresaId,
                new PedidoChamadaCorrida(cotacao, dados.Remetente, dados.Destinatario, observacao, corrida.Id), ct);
            corrida.ConfirmarNoProvedor(situacao.IdExterno, situacao.LinkRastreio);
        }
        catch (LogisticaRecusadaException ex)
        {
            corrida.FalharSolicitacao(Agora);
            await unitOfWork.CommitAsync();
            throw new UseCaseValidationException(ex.Message);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // R4 (#2168): o POST não é repetido e o pedido pode existir na Lalamove sem o número aqui. A corrida fica
            // "solicitando", segura a viagem, e só a atendente libera depois de conferir no painel (ADR-0064 D4).
            logger.LogWarning(ex, "Corrida {CorridaId} sem confirmação da Lalamove ({Tipo}); fica para a conferência.", corrida.Id, ex.GetType().Name);
            throw new UseCaseValidationException(SemConfirmacao);
        }
        await unitOfWork.CommitAsync();
        return CorridaApiResult.De(corrida, Agora);
    }

    /// <summary>~11 m: a margem do arredondamento do provedor. Cotação sem o ponto não há como conferir: passa (avisa no log).</summary>
    private bool PontoDivergente(PontoCorrida? cotado, PontoCorrida viagem)
    {
        if (cotado is null) return false;
        return Math.Abs(cotado.Lat - viagem.Lat) >= 1e-4 || Math.Abs(cotado.Lng - viagem.Lng) >= 1e-4;
    }

    public const string SemConfirmacao =
        "A Lalamove não confirmou a corrida. Não chame de novo: confira no painel da Lalamove se ela foi criada.";

    private DateTime Agora => relogio.GetUtcNow().UtcDateTime;
}

/// <summary>
/// #2168: a corrida que a Lalamove não confirmou segura a viagem. A atendente confere no painel da Lalamove e, sem
/// pedido lá, libera a viagem para chamar de novo ou passar ao entregador próprio.
/// </summary>
public sealed class DescartarSolicitacaoCorridaUseCase(ICorridaExternaRepository corridas, IUnitOfWork unitOfWork, TimeProvider relogio)
{
    public async Task<CorridaApiResult> ExecuteAsync(Guid empresaId, Guid viagemId, Guid corridaId, CancellationToken ct = default)
    {
        var corrida = await CorridaDaApi.ObterAsync(corridas, empresaId, viagemId, corridaId, ct);
        var agora = relogio.GetUtcNow().UtcDateTime;
        Regra.Validar(() => corrida.DescartarSemPedidoNoProvedor(agora));
        await unitOfWork.CommitAsync();
        return CorridaApiResult.De(corrida, agora);
    }
}

/// <summary>Como terminou a tentativa de cancelar uma corrida sob a trava dela.</summary>
public enum DesfechoCancelamento
{
    /// <summary>Cancelada no provedor e reconsultada.</summary>
    Cancelada,
    /// <summary>Cancelada no provedor, mas a reconsulta falhou: o estado local ainda não reflete.</summary>
    CanceladaSemReconsulta,
    /// <summary>A reconsulta mostrou a corrida encerrada por outro caminho: nada a cancelar.</summary>
    JaEncerrada,
    /// <summary>Ativa, mas a Lalamove não cancela mais por aqui (janela passada, já coletou, ainda confirmando).</summary>
    SemComoCancelar,
    /// <summary>A consulta ao provedor falhou ou voltou vazia quando se exigia o estado lido: não se cancela às cegas.</summary>
    EstadoNaoLido,
    /// <summary>O provedor não respondeu ao cancelamento: a corrida pode seguir cobrando, e vale tentar de novo.</summary>
    FalhaNoCancelamento,
}

public sealed record ResultadoCancelamento(DesfechoCancelamento Desfecho, CorridaExterna Corrida, Exception? Erro = null);

/// <summary>
/// Cancela sem custo: procurando motorista, ou até 5 minutos depois do match. Depois reconsulta. Todo cancelamento passa
/// por <see cref="CancelarSobTravaAsync"/>: a trava da corrida, a reconsulta prévia e o cancelamento são um bloco só, então
/// o botão, o cancelamento do pedido e a nova tentativa do job nunca cancelam a mesma corrida duas vezes (#3789).
/// </summary>
public sealed class CancelarCorridaUseCase(
    ICorridaExternaRepository corridas, ILogisticaGateway gateway, SincronizarCorridaUseCase sincronizar, TimeProvider relogio)
{
    public async Task<CorridaApiResult> ExecuteAsync(Guid empresaId, Guid viagemId, Guid corridaId, CancellationToken ct = default)
    {
        var r = await CancelarSobTravaAsync(empresaId, viagemId, corridaId, exigirEstadoLido: false, ct);
        if (r.Desfecho == DesfechoCancelamento.CanceladaSemReconsulta)
            throw new UseCaseValidationException("A Lalamove aceitou o cancelamento, mas ainda não mostrou a corrida cancelada. Não precisa cancelar de novo: a tela atualiza em instantes.");
        if (r.Erro is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(r.Erro);
        if (r.Desfecho == DesfechoCancelamento.SemComoCancelar) throw new UseCaseValidationException(MotivoSemComoCancelar(r.Corrida));
        return CorridaApiResult.De(r.Corrida, relogio.GetUtcNow().UtcDateTime);
    }

    /// <summary>
    /// Dentro da trava: relê a corrida, reconsulta o provedor e só então, se ela segue ativa e <c>PodeCancelar</c>, cancela
    /// uma vez e reconsulta. <paramref name="viagemId"/> nulo vale para quem já achou a corrida pela viagem.
    /// Com <paramref name="exigirEstadoLido"/>, consulta que falhou ou voltou vazia (404) não autoriza o cancelamento; sem ele
    /// vale o estado gravado, porque a janela sem custo é de 5 minutos e não espera a consulta voltar. Recusa do provedor é
    /// definitiva (<see cref="DesfechoCancelamento.SemComoCancelar"/>), menos 408 e 429; sem resposta, a reconsulta diz se ele cancelou.
    /// Erro do provedor não lança: vem em <see cref="ResultadoCancelamento.Erro"/> para a transação gravar a reconsulta.
    /// </summary>
    public Task<ResultadoCancelamento> CancelarSobTravaAsync(
        Guid empresaId, Guid? viagemId, Guid corridaId, bool exigirEstadoLido, CancellationToken ct = default) =>
        corridas.ComTravaAsync(empresaId, corridaId, async token =>
        {
            var corrida = viagemId is { } viagem
                ? await CorridaDaApi.ObterAsync(corridas, empresaId, viagem, corridaId, token)
                : await corridas.ObterAsync(empresaId, corridaId, token) ?? throw new CorridaExternaNaoEncontradaException(corridaId);
            try
            {
                var (_, lido) = await sincronizar.ExecuteComLeituraAsync(empresaId, corridaId, token);
                if (!lido && exigirEstadoLido) return new ResultadoCancelamento(DesfechoCancelamento.EstadoNaoLido, corrida);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (exigirEstadoLido) return new ResultadoCancelamento(DesfechoCancelamento.EstadoNaoLido, corrida, ex);
            }

            if (!corrida.Ativa) return new ResultadoCancelamento(DesfechoCancelamento.JaEncerrada, corrida);
            if (!corrida.PodeCancelar(relogio.GetUtcNow().UtcDateTime))
                return new ResultadoCancelamento(DesfechoCancelamento.SemComoCancelar, corrida);

            Exception? falha = null;
            try { await gateway.CancelarAsync(empresaId, corrida.IdExterno!, token); }
            catch (Exception ex) when (ex is not OperationCanceledException) { falha = ex; }
            try
            {
                await sincronizar.ExecuteAsync(empresaId, corridaId, token);
                if (falha is null || corrida.Status == StatusCorrida.Cancelada)
                    return new ResultadoCancelamento(DesfechoCancelamento.Cancelada, corrida);
                if (!corrida.Ativa) return new ResultadoCancelamento(DesfechoCancelamento.JaEncerrada, corrida);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (falha is null) return new ResultadoCancelamento(DesfechoCancelamento.CanceladaSemReconsulta, corrida, ex);
            }
            return new ResultadoCancelamento(
                falha is LogisticaRecusadaException { Codigo: not ("408" or "429") } ? DesfechoCancelamento.SemComoCancelar : DesfechoCancelamento.FalhaNoCancelamento,
                corrida, Provedor.ParaOOperador(falha!));
        }, ct);

    /// <summary>Por que a Lalamove não cancela mais por aqui, na frase que vai para a operação.</summary>
    public string MotivoSemComoCancelar(CorridaExterna corrida)
    {
        var agora = relogio.GetUtcNow().UtcDateTime;
        return corrida.AguardaConferencia(agora)
            ? "A Lalamove não confirmou a corrida: confira no painel da Lalamove e cancele por lá, ou libere a viagem se ela não estiver lá."
            : corrida.Status == StatusCorrida.Solicitando
            ? "A corrida ainda está sendo confirmada pela Lalamove. Espere um instante."
            : "A Lalamove só cancela sem custo até 5 minutos depois de achar o motorista. Fale com o motorista ou com o suporte da Lalamove.";
    }
}

/// <summary>
/// Gorjeta (priority fee) para achar motorista mais rápido: só enquanto procura motorista. Na Lalamove a gorjeta
/// nova SUBSTITUI a anterior e precisa ser maior, então o valor pedido é o total (#2168).
/// </summary>
public sealed class AdicionarGorjetaCorridaUseCase(
    ICorridaExternaRepository corridas, ILogisticaGateway gateway, SincronizarCorridaUseCase sincronizar)
{
    public const int GorjetaMaximaCentavos = 10_000;
    private static readonly System.Globalization.CultureInfo Reais = System.Globalization.CultureInfo.GetCultureInfo("pt-BR");

    public async Task<CorridaApiResult> ExecuteAsync(Guid empresaId, Guid viagemId, Guid corridaId, int centavos, CancellationToken ct = default)
    {
        if (centavos is <= 0 or > GorjetaMaximaCentavos)
            throw new UseCaseValidationException("Gorjeta de R$ 0,01 a R$ 100,00.");
        var corrida = await CorridaDaApi.ObterAsync(corridas, empresaId, viagemId, corridaId, ct);
        if (corrida.Status != StatusCorrida.ProcurandoMotorista)
            throw new UseCaseValidationException("Gorjeta só enquanto a Lalamove procura motorista.");
        if (centavos <= corrida.GorjetaCentavos)
            throw new UseCaseValidationException(
                $"A gorjeta nova precisa ser maior que a atual ({(corrida.GorjetaCentavos / 100m).ToString("C", Reais)}).");
        await Provedor.ChamarAsync(() => gateway.AdicionarGorjetaAsync(empresaId, corrida.IdExterno!, centavos, ct));
        return await sincronizar.ExecuteAsync(empresaId, corrida.Id, ct);
    }
}

/// <summary>
/// Reconsulta o provedor e aplica o que ele diz na corrida, na viagem e nos pedidos (ADR-0064 D1 a D3). É o único
/// caminho que muda o estado de uma corrida da API: o webhook, a consulta de contingência e a tela chamam aqui.
/// </summary>
public sealed class SincronizarCorridaUseCase(
    ICorridaExternaRepository corridas, IViagemRepository viagens, IPedidoRepository pedidos, IPublicadorEventoIntegracao publicador,
    ILogisticaGateway gateway, IUnitOfWork unitOfWork, TimeProvider relogio, ILogger<SincronizarCorridaUseCase> logger)
{
    /// <summary>A tela reconsulta pela rota da viagem: corrida de outra viagem é 404 antes de falar com o provedor.</summary>
    public async Task<CorridaApiResult> ExecuteAsync(Guid empresaId, Guid viagemId, Guid corridaId, CancellationToken ct = default)
    {
        await CorridaDaApi.ObterAsync(corridas, empresaId, viagemId, corridaId, ct);
        return await ExecuteAsync(empresaId, corridaId, ct);
    }

    public async Task<CorridaApiResult> ExecuteAsync(Guid empresaId, Guid corridaId, CancellationToken ct = default) =>
        (await ExecuteComLeituraAsync(empresaId, corridaId, ct)).Resultado;

    /// <summary>Igual a <see cref="ExecuteAsync(Guid, Guid, CancellationToken)"/>, dizendo se o provedor respondeu (404 volta vazio).</summary>
    public async Task<(CorridaApiResult Resultado, bool Lido)> ExecuteComLeituraAsync(Guid empresaId, Guid corridaId, CancellationToken ct = default)
    {
        var corrida = await corridas.ObterAsync(empresaId, corridaId, ct) ?? throw new CorridaExternaNaoEncontradaException(corridaId);
        if (corrida.Origem != OrigemCorridaExterna.Api) throw new CorridaExternaNaoEncontradaException(corridaId);

        var lido = true;
        if (corrida.Ativa && corrida.IdExterno is { } idExterno)
        {
            var situacao = await Provedor.ChamarAsync(() => gateway.ConsultarAsync(empresaId, idExterno, ct));
            if (situacao is not null) await AplicarAsync(corrida, situacao, ct);
            else lido = false;
        }
        else if (corrida.AguardaConferencia(Agora))
        {
            // #2168: sem o número do pedido não há como perguntar à Lalamove. Dar como falha liberaria uma segunda
            // corrida paga por cima da primeira: a atendente confere no painel e libera (DescartarSolicitacao).
            logger.LogWarning("Corrida {CorridaId} sem confirmação da Lalamove; aguarda a conferência da atendente.", corrida.Id);
        }
        await unitOfWork.CommitAsync();
        return (CorridaApiResult.De(corrida, Agora), lido);
    }

    /// <summary>ORDER_REPLACED: o suporte da Lalamove trocou o pedido. A corrida segue com o id novo.</summary>
    public async Task<CorridaApiResult> SubstituirPedidoAsync(Guid empresaId, Guid corridaId, string idAnterior, string idNovo, CancellationToken ct = default)
    {
        var corrida = await corridas.ObterAsync(empresaId, corridaId, ct) ?? throw new CorridaExternaNaoEncontradaException(corridaId);
        if (corrida.IdExterno != idAnterior) return await ExecuteAsync(empresaId, corridaId, ct);

        // #2168: a corrida encerrada só reabre se a viagem ainda espera por ela. Viagem desfeita ou com outra corrida
        // em curso fica como está: a atendente resolve com o suporte da Lalamove, e o webhook não volta em 503.
        var viagem = await viagens.ObterAsync(empresaId, corrida.ViagemId, ct) ?? throw new ViagemNaoEncontradaException(corrida.ViagemId);
        var estavaEncerrada = !corrida.Ativa;
        if (estavaEncerrada && (viagem.Situacao is not (SituacaoViagem.Montando or SituacaoViagem.EmRota)
            || (await corridas.ListarDaViagemAsync(empresaId, viagem.Id, ct)).Any(c => c.Id != corrida.Id && c.Ativa)))
        {
            logger.LogWarning("Troca de pedido da Lalamove na corrida {CorridaId} encerrada, com a viagem {Situacao} ou outra corrida em curso; não reabre.",
                corrida.Id, viagem.Situacao);
            return CorridaApiResult.De(corrida, Agora);
        }
        corrida.SubstituirPedidoNoProvedor(idAnterior, idNovo, Agora);
        try
        {
            await unitOfWork.CommitAsync();
        }
        catch (Exception ex) when (estavaEncerrada && unitOfWork.EhViolacaoDeUnicidade(ex))
        {
            unitOfWork.DescartarAlteracoesPendentes();
            logger.LogWarning("Troca de pedido da Lalamove na corrida {CorridaId} com outra corrida em curso na viagem; não reabre.", corridaId);
            var relida = await corridas.ObterAsync(empresaId, corridaId, ct) ?? corrida;
            return CorridaApiResult.De(relida, Agora);
        }
        return await ExecuteAsync(empresaId, corridaId, ct);
    }

    private async Task AplicarAsync(CorridaExterna corrida, SituacaoCorridaProvedor situacao, CancellationToken ct)
    {
        var viagem = await viagens.ObterAsync(corrida.EmpresaId, corrida.ViagemId, ct) ?? throw new ViagemNaoEncontradaException(corrida.ViagemId);
        // Antes do status: se o motorista não carrega, a corrida fica como estava. Com o status já trocado, outro commit do
        // mesmo contexto gravaria a corrida encerrada sem o custo e sem a viagem (#3789).
        MotoristaCorrida? motorista = null;
        if (situacao.MotoristaIdExterno is { } motoristaId && corrida.MotoristaIdExterno != motoristaId && corrida.IdExterno is { } idExterno)
            motorista = await Provedor.ChamarAsync(() => gateway.ObterMotoristaAsync(corrida.EmpresaId, idExterno, motoristaId, ct));

        corrida.AplicarStatus(situacao.Status, Agora);
        // Sem os dados do motorista ainda, nada é gravado: a próxima reconsulta busca de novo (#2168).
        if (motorista is not null) corrida.AtribuirMotorista(situacao.MotoristaIdExterno, motorista.Nome, motorista.Telefone, motorista.Placa);

        // O preço do provedor já traz a gorjeta: entra no custo enquanto a corrida anda e no fim (#2168).
        if (situacao.ValorCentavos is { } valor && (corrida.Ativa || corrida.Status == StatusCorrida.Entregue))
            corrida.AtualizarCustoDoProvedor(valor);

        switch (corrida.Status)
        {
            case StatusCorrida.Coletada or StatusCorrida.Entregue:
                if (viagem.Situacao == SituacaoViagem.Montando)
                {
                    viagem.SairComCorrida(corrida, Agora);
                    foreach (var parada in viagem.Paradas)
                        await TransicaoSeguraAsync(corrida.EmpresaId, parada.PedidoId, StatusPedido.SaiuParaEntrega, ct);
                }
                if (corrida.Status == StatusCorrida.Entregue && viagem.Situacao == SituacaoViagem.EmRota)
                {
                    foreach (var parada in viagem.Paradas.Where(p => !p.Entregue).ToList())
                    {
                        viagem.MarcarParadaEntregue(parada.PedidoId, Agora);
                        await TransicaoSeguraAsync(corrida.EmpresaId, parada.PedidoId, StatusPedido.Entregue, ct);
                    }
                }
                break;
            case StatusCorrida.Cancelada or StatusCorrida.Rejeitada or StatusCorrida.Expirada:
                // Antes da coleta a viagem fica montando, para chamar de novo ou passar ao entregador próprio, e a
                // corrida não custa nada. Depois da coleta, o retorno que já existe devolve os pedidos (ADR-0064 D3).
                if (viagem.Situacao == SituacaoViagem.EmRota)
                    await RetornoViagem.AplicarAsync(pedidos, publicador, viagem, corrida.RegistradoPorUsuarioId, "corrida", Agora, ct);
                else
                    corrida.AtualizarCustoDoProvedor(0);
                break;
        }
    }

    /// <summary>R8: um pedido que não pode mudar não derruba a viagem inteira; fica registrado para a equipe.</summary>
    private async Task TransicaoSeguraAsync(Guid empresaId, Guid pedidoId, StatusPedido novo, CancellationToken ct)
    {
        try
        {
            await TransicaoPedidoViagem.AplicarAsync(pedidos, publicador, empresaId, pedidoId, novo, Agora, ct);
        }
        catch (UseCaseValidationException ex)
        {
            logger.LogWarning("Corrida mudou o status, mas o pedido {Pedido} ficou para trás: {Motivo}", CodigoCurto.De(pedidoId), ex.Message);
        }
    }

    private DateTime Agora => relogio.GetUtcNow().UtcDateTime;
}

internal static class CorridaDaApi
{
    public static async Task<CorridaExterna> ObterAsync(
        ICorridaExternaRepository corridas, Guid empresaId, Guid viagemId, Guid corridaId, CancellationToken ct)
    {
        var corrida = await corridas.ObterAsync(empresaId, corridaId, ct);
        if (corrida is null || corrida.ViagemId != viagemId || corrida.Origem != OrigemCorridaExterna.Api)
            throw new CorridaExternaNaoEncontradaException(corridaId);
        return corrida;
    }
}

/// <summary>Traduz a recusa e a indisponibilidade do provedor em mensagem para o operador.</summary>
internal static class Provedor
{
    public static async Task<T> ChamarAsync<T>(Func<Task<T>> chamada)
    {
        try { return await chamada(); }
        catch (Exception ex) when (ex is LogisticaRecusadaException or LogisticaIndisponivelException) { throw ParaOOperador(ex); }
    }

    public static Exception ParaOOperador(Exception ex) =>
        ex is LogisticaRecusadaException or LogisticaIndisponivelException ? new UseCaseValidationException(ex.Message) : ex;

    public static async Task ChamarAsync(Func<Task> chamada) =>
        await ChamarAsync(async () => { await chamada(); return true; });
}

/// <summary>
/// Retorno da viagem em rota à loja: os pedidos não entregues voltam a <c>Pronto</c> e a viagem se desfaz. É o
/// mesmo caminho da logística de demonstração e da corrida da API que terminou sem entrega depois da coleta.
/// </summary>
internal static class RetornoViagem
{
    public static async Task AplicarAsync(IPedidoRepository pedidos, IPublicadorEventoIntegracao publicador, Viagem viagem,
        Guid usuarioId, string origem, DateTime agora, CancellationToken ct)
    {
        foreach (var parada in viagem.Paradas.Where(p => !p.Entregue).ToList())
        {
            var pedido = await pedidos.GetByIdAsync(viagem.EmpresaId, parada.PedidoId)
                ?? throw new PedidoNaoEncontradoParaViagemException(parada.PedidoId);
            if (pedido.StatusEnum != StatusPedido.SaiuParaEntrega) continue;
            var antigo = pedido.Status;
            pedido.RegistrarRetornoEntrega();
            await pedidos.AddEventoAsync(new PedidoEvento { Id = Guid.NewGuid(), PedidoId = pedido.Id,
                Tipo = "status_changed", StatusAntigo = antigo, StatusNovo = pedido.Status,
                UsuarioId = usuarioId, Origem = origem, OcorridoEm = agora });
            await publicador.PublicarAsync(pedido.EmpresaId, "pedido.mudou_status", "pedido", pedido.Id,
                new PedidoMudouStatusEvent(pedido.Id, pedido.EmpresaId, pedido.LojaId, antigo, pedido.Status, origem, usuarioId, null, agora),
                correlationId: pedido.Id.ToString(), ct: ct);
            await pedidos.UpdateAsync(pedido);
        }
        viagem.RegistrarRetorno(agora);
    }
}
