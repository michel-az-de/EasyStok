using EasyStock.Domain.Enums.Financeiro;

namespace EasyStock.Domain.Entities.Financeiro;

/// <summary>
/// Parcela de uma <see cref="ContaReceber"/>. Suporta opcionalmente Pix QR Code
/// gerado via Efi (txid + copia-cola + qrcode base64). Reconciliacao por webhook
/// ou job horario consulta o gateway pelo <see cref="EfiTxid"/>.
/// </summary>
public class ParcelaReceber
{
    public Guid Id { get; set; }
    public Guid ContaReceberId { get; set; }

    public Guid EmpresaId { get; set; }

    public int Numero { get; set; }
    public decimal Valor { get; set; }
    public DateTime DataVencimento { get; set; }

    public decimal ValorPago { get; set; }
    public DateTime? DataPagamentoTotal { get; set; }

    public StatusParcela Status { get; set; } = StatusParcela.Pendente;
    public string? MetodoPlanejado { get; set; }

    // Pix opcional (so CR)
    public string? EfiTxid { get; set; }
    public string? PixCopiaCola { get; set; }
    public string? QrCodeBase64 { get; set; }
    public DateTime? PixExpiraEm { get; set; }

    public DateTime? NotificadaD3Em { get; set; }
    public DateTime? NotificadaD1Em { get; set; }
    public DateTime? NotificadaVencidaEm { get; set; }

    public DateTime CriadoEm { get; set; }
    public DateTime AlteradoEm { get; set; }

    public uint Versao { get; set; }

    public ContaReceber? ContaReceber { get; set; }
    public ICollection<PagamentoParcela> Pagamentos { get; set; } = new List<PagamentoParcela>();

    public static ParcelaReceber Criar(
        Guid contaReceberId,
        Guid empresaId,
        int numero,
        decimal valor,
        DateTime dataVencimento,
        string? metodoPlanejado = null)
    {
        if (numero < 1)
            throw new RegraDeDominioVioladaException("Numero da parcela deve ser >= 1.");
        if (valor <= 0m)
            throw new RegraDeDominioVioladaException("Valor da parcela deve ser positivo.");

        var agora = DateTime.UtcNow;
        return new ParcelaReceber
        {
            Id = Guid.NewGuid(),
            ContaReceberId = contaReceberId,
            EmpresaId = empresaId,
            Numero = numero,
            Valor = Math.Round(valor, 2, MidpointRounding.AwayFromZero),
            DataVencimento = dataVencimento,
            ValorPago = 0m,
            Status = StatusParcela.Pendente,
            MetodoPlanejado = string.IsNullOrWhiteSpace(metodoPlanejado) ? null : metodoPlanejado.Trim().ToLowerInvariant(),
            CriadoEm = agora,
            AlteradoEm = agora
        };
    }

    public void RegistrarPagamento(PagamentoParcela pagamento, DateTime hojeUtc)
    {
        if (pagamento is null) throw new ArgumentNullException(nameof(pagamento));
        if (Status == StatusParcela.Cancelada)
            throw new RegraDeDominioVioladaException("Nao e possivel registrar pagamento em parcela cancelada.");
        if (Status == StatusParcela.Paga)
            throw new RegraDeDominioVioladaException("Parcela ja paga — use estorno.");
        if (pagamento.EmpresaId != EmpresaId)
            throw new RegraDeDominioVioladaException("Pagamento pertence a outra empresa.");
        if (pagamento.Lado != TipoLadoFinanceiro.Receber)
            throw new RegraDeDominioVioladaException("Pagamento e do lado contrario (esperado Receber).");

        var totalConfirmadoApos = Pagamentos
            .Where(p => p.Status == StatusPagamentoParcela.Confirmado)
            .Sum(p => p.Valor)
            + (pagamento.Status == StatusPagamentoParcela.Confirmado ? pagamento.Valor : 0m);

        if (totalConfirmadoApos > Valor + 0.005m)
            throw new RegraDeDominioVioladaException("Soma dos pagamentos confirmados nao pode exceder o valor da parcela.");

        pagamento.ParcelaReceberId = Id;
        Pagamentos.Add(pagamento);
        AtualizarStatusPorPagamentos(hojeUtc);
        AlteradoEm = DateTime.UtcNow;
    }

    public void AtualizarStatusPorPagamentos(DateTime hojeUtc)
    {
        if (Status == StatusParcela.Cancelada) return;

        var confirmado = Pagamentos
            .Where(p => p.Status == StatusPagamentoParcela.Confirmado)
            .Sum(p => p.Valor);

        ValorPago = confirmado;

        if (confirmado >= Valor && Valor > 0m)
        {
            Status = StatusParcela.Paga;
            DataPagamentoTotal ??= DateTime.UtcNow;
        }
        else if (confirmado > 0m)
        {
            Status = StatusParcela.ParcialmentePaga;
            DataPagamentoTotal = null;
        }
        else if (DataVencimento.Date < hojeUtc.Date)
        {
            Status = StatusParcela.Vencida;
            DataPagamentoTotal = null;
        }
        else
        {
            Status = StatusParcela.Pendente;
            DataPagamentoTotal = null;
        }
    }

    public void MarcarVencidaSeAplicavel(DateTime hojeUtc)
    {
        if (Status != StatusParcela.Pendente && Status != StatusParcela.ParcialmentePaga) return;
        if (DataVencimento.Date >= hojeUtc.Date) return;
        Status = StatusParcela.Vencida;
        AlteradoEm = hojeUtc;
    }

    /// <summary>#3759: reduz (ou corrige) o valor da parcela aberta, como quando o pedido recebe pagamento parcial.</summary>
    public void AjustarValor(decimal novoValor)
    {
        if (Status is StatusParcela.Paga or StatusParcela.Cancelada)
            throw new RegraDeDominioVioladaException("So a parcela aberta pode ter o valor ajustado.");
        if (novoValor <= ValorPago)
            throw new RegraDeDominioVioladaException("Valor da parcela deve ser maior que o ja recebido.");
        Valor = Math.Round(novoValor, 2, MidpointRounding.AwayFromZero);
        AlteradoEm = DateTime.UtcNow;
    }

    /// <summary>#3783: nada mais a cobrar: a parcela com baixa parcial passa a valer o que recebeu e fica paga.</summary>
    public void FecharNoRecebido()
    {
        if (Status is StatusParcela.Paga or StatusParcela.Cancelada || ValorPago <= 0m)
            throw new RegraDeDominioVioladaException("So a parcela aberta com recebimento fecha no valor recebido.");
        Valor = ValorPago;
        Status = StatusParcela.Paga;
        DataPagamentoTotal = DateTime.UtcNow;
        AlteradoEm = DateTime.UtcNow;
    }

    /// <summary>
    /// #3783: o saldo do pedido voltou: a parcela paga cobra de novo, alem do que ja recebeu. O prazo nunca fica antes de
    /// <paramref name="vencimentoMinimo"/>; se muda, os lembretes valem de novo. O Pix antigo fica: quem ajusta a conta o
    /// tira aqui e na Efi (a baixa manual nao mexe nele e o QR pode seguir ativo).
    /// </summary>
    public void Reabrir(decimal aCobrar, DateTime vencimentoMinimo)
    {
        if (Status != StatusParcela.Paga || aCobrar <= 0m)
            throw new RegraDeDominioVioladaException("So a parcela paga volta a cobrar, e com valor positivo.");
        Valor = Math.Round(ValorPago + aCobrar, 2, MidpointRounding.AwayFromZero);
        Status = StatusParcela.ParcialmentePaga;
        DataPagamentoTotal = null;
        if (DataVencimento < vencimentoMinimo)
        {
            DataVencimento = vencimentoMinimo;
            NotificadaD3Em = NotificadaD1Em = NotificadaVencidaEm = null;
        }
        AlteradoEm = DateTime.UtcNow;
    }

    public void Cancelar()
    {
        if (Status == StatusParcela.Cancelada) return;
        // #1774: o cancelamento da conta le as parcelas SEM os pagamentos; so a lista deixava cancelar parcela
        // com dinheiro recebido, e o movimento ficava no caixa sem estorno. ValorPago vem sempre carregado.
        if (ValorPago > 0m || Pagamentos.Any(p => p.Status == StatusPagamentoParcela.Confirmado))
            throw new RegraDeDominioVioladaException("Nao e possivel cancelar parcela com pagamento confirmado — use estorno antes.");
        Status = StatusParcela.Cancelada;
        AlteradoEm = DateTime.UtcNow;
    }

    public void AssociarPix(string txid, string copiaCola, string qrCodeBase64, DateTime expiraEm)
    {
        if (Status == StatusParcela.Paga || Status == StatusParcela.Cancelada)
            throw new RegraDeDominioVioladaException("Nao e possivel associar Pix em parcela paga ou cancelada.");
        if (string.IsNullOrWhiteSpace(txid))
            throw new RegraDeDominioVioladaException("Txid do Pix nao pode ser vazio.");

        EfiTxid = txid.Trim();
        PixCopiaCola = copiaCola;
        QrCodeBase64 = qrCodeBase64;
        PixExpiraEm = expiraEm;
        AlteradoEm = DateTime.UtcNow;
    }

    public void LimparPix()
    {
        EfiTxid = null;
        PixCopiaCola = null;
        QrCodeBase64 = null;
        PixExpiraEm = null;
        AlteradoEm = DateTime.UtcNow;
    }

    public void CarimbarNotificacao(TipoEventoContaFinanceira evento, DateTime quandoUtc)
    {
        switch (evento)
        {
            case TipoEventoContaFinanceira.NotificadaD3:
                NotificadaD3Em = quandoUtc;
                break;
            case TipoEventoContaFinanceira.NotificadaD1:
                NotificadaD1Em = quandoUtc;
                break;
            case TipoEventoContaFinanceira.NotificadaVencida:
                NotificadaVencidaEm = quandoUtc;
                break;
        }
        AlteradoEm = quandoUtc;
    }

    public decimal Saldo
    {
        get
        {
            var s = Valor - ValorPago;
            return s < 0m ? 0m : s;
        }
    }
}
