namespace EasyStock.Application.UseCases.Integracoes;

/// <summary>Consulta a conexão da loja com o provedor (F1.1, #3857). Null se a loja nunca conectou.</summary>
public sealed class ConsultarConexaoIntegracaoUseCase(IConexaoIntegracaoRepository conexoes)
{
    public async Task<ConexaoIntegracaoDto?> ExecuteAsync(Guid empresaId, string provedor, CancellationToken ct = default)
    {
        var c = await conexoes.ObterAsync(empresaId, ConexaoIntegracaoValidacao.Provedor(provedor), ct);
        return c is null ? null : ConexaoIntegracaoDto.De(c);
    }
}
