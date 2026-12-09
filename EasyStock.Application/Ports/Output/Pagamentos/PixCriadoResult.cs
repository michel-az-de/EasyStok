namespace EasyStock.Application.Ports.Output.Pagamentos;

/// <summary>Pix criado: copia-e-cola e imagem do QR (base64 PNG).</summary>
public sealed record PixCriadoResult(
    string PagamentoId,
    string CopiaECola,
    string QrCodeBase64,
    DateTime ExpiraEm);
