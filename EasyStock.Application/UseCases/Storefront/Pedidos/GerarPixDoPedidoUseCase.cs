using EasyStock.Application.Ports.Output.Pagamentos;
using EasyStock.Application.Ports.Output.Persistence.Pagamentos;
using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Application.Services.Pedidos;
using EasyStock.Application.UseCases.Pedidos.Cobranca;
using EasyStock.Domain.Exceptions.Storefront;
using EasyStock.Domain.Sales;
using EasyStock.Domain.ValueObjects;

namespace EasyStock.Application.UseCases.Storefront.Pedidos;

/// <summary>Pix dinâmico do pedido: copia-e-cola, imagem do QR (base64 PNG), validade e valor.</summary>
public sealed record PixDoPedidoResult(string CopiaECola, string QrCodeBase64, DateTime ExpiraEm, decimal Valor);

/// <summary>Resultado da transação: o Pix e a preferência a expirar, tocada só depois do commit real.</summary>
public sealed record GeracaoPix(PixDoPedidoResult Resultado, string? PreferenciaAExpirar);

/// <summary>
/// Gera o Pix dinâmico do Mercado Pago para o pedido do site, sobre a cobrança online pendente. A baixa é do webhook
/// <c>payment</c> (external_reference = PedidoId), que já confirma qualquer pagamento do pedido.
/// <para>
/// O MP exige validade do Pix de pelo menos 30 min e a cobrança nasce com 30. O prazo é determinístico:
/// <c>CriadaEm</c> (truncado a segundos) + <see cref="GerarCobrancaPedidoUseCase.Validade"/> + 31 min, sempre pelo
/// menos 30 min à frente na primeira chamada. Na primeira chamada a cobrança é prorrogada até ele (só depois do
/// sucesso no MP, no commit da transação) e a preferência do Checkout Pro é estendida junto, após o commit real (best
/// effort). O corpo ao MP e a chave de idempotência (<c>pix-{cobrancaId}</c>) são idênticos em toda chamada; depois da
/// prorrogação o reuso depende de o MP devolver a resposta guardada para essa chave. Se ele revalidar, a chamada vira
/// 503 e o site cai no link.
/// </para>
/// Sem Pix possível (pedido fora de AguardandoPagamento, sem cobrança online vigente): <see cref="CobrancaPedidoConflitoException"/>
/// com <see cref="CobrancaPedidoConflitoException.SemPix"/>. Falha ou timeout (5 s) do MP:
/// <see cref="MercadoPagoIndisponivelException"/>, sem nada gravado.
/// </summary>
public sealed class GerarPixDoPedidoUseCase(
    IStorefrontRepository storefrontRepository,
    IPedidoRepository pedidoRepository,
    ICobrancaPedidoRepository cobrancaRepository,
    IMercadoPagoClient mercadoPagoClient,
    IUnitOfWork unitOfWork,
    TimeProvider relogio,
    ILogger<GerarPixDoPedidoUseCase> logger)
{
    private static readonly TimeSpan MpTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan PrazoDoPix = TimeSpan.FromMinutes(31);

    public async Task<PixDoPedidoResult> ExecuteAsync(string slug, Guid pedidoId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(slug))
            throw new ArgumentException("Slug obrigatorio.", nameof(slug));
        if (pedidoId == Guid.Empty)
            throw new ArgumentException("PedidoId obrigatorio.", nameof(pedidoId));

        var storefront = await storefrontRepository.GetBySlugAsync(slug, ct);
        if (storefront is null || !storefront.Ativo)
            throw new StorefrontNaoEncontradoException(slug);

        var geracao = await unitOfWork.ExecuteInTransactionSemRetryAsync(async token =>
        {
            await pedidoRepository.TravarAsync(storefront.EmpresaId, pedidoId, token);
            return await GerarAsync(storefront.EmpresaId, storefront.TituloPublico, pedidoId, token);
        }, ct);

        // Depois do commit, sem o ct da requisição: fechar a aba não pode cancelar a extensão e deixar o link vencido.
        if (geracao.PreferenciaAExpirar is { } preferencia)
            await ExpiracaoPreferenciaMercadoPago.ExpirarAsync(
                () => mercadoPagoClient, preferencia, geracao.Resultado.ExpiraEm, logger, CancellationToken.None);
        return geracao.Resultado;
    }

    private async Task<GeracaoPix> GerarAsync(Guid empresaId, string titulo, Guid pedidoId, CancellationToken ct)
    {
        var agora = relogio.GetUtcNow().UtcDateTime;
        var pedido = await pedidoRepository.GetByIdAsync(empresaId, pedidoId);
        var cobranca = pedido is { StatusEnum: StatusPedido.AguardandoPagamento }
            ? (await cobrancaRepository.ListarDoPedidoAsync(empresaId, pedidoId, ct))
                .Where(c => c.EstaPendente && c.EhOnline && !c.Venceu(agora))
                .OrderByDescending(c => c.CriadaEm)
                .FirstOrDefault()
            : null;
        if (cobranca is null || cobranca.ExpiraEm is not { } expiraAtual)
            throw new CobrancaPedidoConflitoException(CobrancaPedidoConflitoException.SemPix,
                "O pedido não tem cobrança online vigente para gerar o Pix.");

        var criada = cobranca.CriadaEm;
        var prazo = new DateTime(criada.Ticks - criada.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc)
            + GerarCobrancaPedidoUseCase.Validade + PrazoDoPix;

        var descricao = $"Pedido {CodigoCurto.De(pedidoId)}"
            + (string.IsNullOrWhiteSpace(titulo) ? string.Empty : $" · {titulo}");
        var pix = await CriarPixAsync(new CriarPixCommand(
            pedidoId, cobranca.Valor, descricao, null, prazo, $"pix-{cobranca.Id:N}"), ct);

        string? preferencia = null;
        if (expiraAtual < prazo)
        {
            cobranca.ProrrogarParaPix(prazo, agora);
            await unitOfWork.CommitAsync();
            preferencia = string.IsNullOrWhiteSpace(cobranca.ReferenciaExterna) ? null : cobranca.ReferenciaExterna;
        }
        return new GeracaoPix(new PixDoPedidoResult(pix.CopiaECola, pix.QrCodeBase64, prazo, cobranca.Valor), preferencia);
    }

    private async Task<PixCriadoResult> CriarPixAsync(CriarPixCommand command, CancellationToken ct)
    {
        try
        {
            using var mpCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            mpCts.CancelAfter(MpTimeout);
            return await mercadoPagoClient.CriarPagamentoPixAsync(command, mpCts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            logger.LogError("Pix timeout-mp pedidoId={PedidoId} timeout={Timeout}s", command.PedidoId, MpTimeout.TotalSeconds);
            throw new MercadoPagoIndisponivelException("MercadoPago não respondeu no tempo limite. Tente novamente em instantes.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Não configurado, HTTP, resposta sem QR: para o cliente é tudo "Pix indisponível agora" (o site cai no link).
            logger.LogError(ex, "Pix erro-mp pedidoId={PedidoId}", command.PedidoId);
            throw new MercadoPagoIndisponivelException("MercadoPago indisponível. Tente novamente em instantes.", ex);
        }
    }
}
