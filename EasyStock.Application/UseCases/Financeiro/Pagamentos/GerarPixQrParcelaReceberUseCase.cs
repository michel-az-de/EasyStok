using EasyStock.Domain.Entities.Financeiro;
using EasyStock.Domain.Enums.Financeiro;

namespace EasyStock.Application.UseCases.Financeiro.Pagamentos;

public sealed record GerarPixQrParcelaReceberCommand(
    Guid EmpresaId,
    Guid ParcelaId);

public sealed record PixQrParcelaResult(
    string Txid,
    string PixCopiaCola,
    string QrCodeBase64,
    DateTime ExpiraEm,
    decimal Valor);

public class GerarPixQrParcelaReceberUseCase(
    IContaReceberRepository contaRepo,
    IEfiPixService pix,
    IUnitOfWork uow,
    ILogger<GerarPixQrParcelaReceberUseCase> logger)
{
    public async Task<PixQrParcelaResult?> ExecuteAsync(GerarPixQrParcelaReceberCommand cmd, CancellationToken ct = default)
    {
        UseCaseGuards.EnsureEmpresaId(cmd.EmpresaId);
        var parcela = await contaRepo.GetParcelaWithContaAsync(cmd.EmpresaId, cmd.ParcelaId, ct);
        if (parcela is null) return null;
        var conta = parcela.ContaReceber
                    ?? throw new UseCaseValidationException("Parcela orfa.");

        if (parcela.Status == StatusParcela.Paga || parcela.Status == StatusParcela.Cancelada)
            throw new UseCaseValidationException("Parcela ja paga ou cancelada — Pix nao pode ser gerado.");

        // #3759 (checkout-pedido-2): o txid carrega o saldo cobrado. QR de saldo diferente do atual (baixa manual depois
        // do QR) nao e reaproveitado: o cliente pagaria o valor antigo e o excedente ficaria sem dono.
        var prefixoTxid = PrefixoTxid(conta.EmpresaId, parcela);

        // Idempotencia: se ja tem txid do saldo atual e ainda nao expirou, retorna existente
        if (!string.IsNullOrWhiteSpace(parcela.EfiTxid) &&
            parcela.EfiTxid.StartsWith(prefixoTxid, StringComparison.Ordinal) &&
            parcela.PixExpiraEm.HasValue &&
            parcela.PixExpiraEm.Value > DateTime.UtcNow.AddMinutes(5))
        {
            return new PixQrParcelaResult(
                parcela.EfiTxid!,
                parcela.PixCopiaCola ?? "",
                parcela.QrCodeBase64 ?? "",
                parcela.PixExpiraEm.Value,
                parcela.Saldo);
        }

        try
        {
            // Sufixo de minutos: cada geracao tem txid proprio, senao o novo QR apos expirar bate numa cobranca que a Efi ja tem.
            var txid = prefixoTxid + Base36(DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 60, 5);

            var descricao = $"Conta {conta.Descricao} parcela {parcela.Numero}/{conta.Parcelas.Count}";
            if (descricao.Length > 100) descricao = descricao[..100];

            var resultado = await pix.CriarCobrancaAsync(txid, parcela.Saldo, descricao, ct);

            parcela.AssociarPix(resultado.Txid, resultado.PixCopiaCola, resultado.QrCodeBase64, resultado.ExpiracaoEm);

            await contaRepo.AddEventoAsync(ContaFinanceiraEvento.ParaContaReceber(
                conta.EmpresaId, conta.Id, TipoEventoContaFinanceira.PixGerado,
                descricao: $"Pix QR gerado pra parcela {parcela.Numero} (R$ {parcela.Saldo:F2}).",
                origem: "api"), ct);

            await contaRepo.UpdateAsync(conta, ct);
            await uow.CommitAsync();

            logger.LogInformation("Pix QR gerado: parcela={ParcId} txid={Txid}", parcela.Id, resultado.Txid);
            return new PixQrParcelaResult(
                resultado.Txid, resultado.PixCopiaCola, resultado.QrCodeBase64,
                resultado.ExpiracaoEm, parcela.Saldo);
        }
        catch (RegraDeDominioVioladaException ex)
        {
            throw new UseCaseValidationException(ex.Message);
        }
    }

    /// <summary>"cr" (o webhook roteia por ele) + empresa + parcela + saldo em centavos: 22 + 6 + 5 de minutos = 33, dentro dos 35 da Efi.</summary>
    private static string PrefixoTxid(Guid empresaId, ParcelaReceber parcela)
        => $"cr{empresaId:N}"[..8] + parcela.Id.ToString("N")[..12] + Base36((long)decimal.Round(parcela.Saldo * 100m), 6);

    private static string Base36(long valor, int largura)
    {
        const string alfabeto = "0123456789abcdefghijklmnopqrstuvwxyz";
        var chars = new char[largura];
        for (var i = largura - 1; i >= 0; i--) { chars[i] = alfabeto[(int)(valor % 36)]; valor /= 36; }
        return new string(chars);
    }
}

public sealed record LimparPixParcelaReceberCommand(Guid EmpresaId, Guid ParcelaId);

public class LimparPixParcelaReceberUseCase(
    IContaReceberRepository contaRepo,
    IUnitOfWork uow)
{
    public async Task<bool> ExecuteAsync(LimparPixParcelaReceberCommand cmd, CancellationToken ct = default)
    {
        UseCaseGuards.EnsureEmpresaId(cmd.EmpresaId);
        var parcela = await contaRepo.GetParcelaWithContaAsync(cmd.EmpresaId, cmd.ParcelaId, ct);
        if (parcela is null) return false;
        if (string.IsNullOrWhiteSpace(parcela.EfiTxid)) return true;

        parcela.LimparPix();

        await contaRepo.AddEventoAsync(ContaFinanceiraEvento.ParaContaReceber(
            parcela.EmpresaId, parcela.ContaReceberId, TipoEventoContaFinanceira.PixLimpado,
            descricao: $"Pix da parcela {parcela.Numero} limpo.",
            origem: "api"), ct);

        if (parcela.ContaReceber is not null)
            await contaRepo.UpdateAsync(parcela.ContaReceber, ct);
        await uow.CommitAsync();
        return true;
    }
}
