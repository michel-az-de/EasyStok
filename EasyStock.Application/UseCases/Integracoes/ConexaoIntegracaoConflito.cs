using EasyStock.Domain.Integration;

namespace EasyStock.Application.UseCases.Integracoes;

/// <summary>Resolve o conflito de xmin no commit da conexão (#3876, B-3).</summary>
internal static class ConexaoIntegracaoConflito
{
    /// <summary>
    /// Descarta o que ficou pendente (sem limpar, o EF devolve a instância rastreada sem atualizar) e relê. A mesma
    /// intenção já gravada responde o estado relido. Se Modo e identificador seguem como eram antes da ação, o que mudou
    /// foi outra coluna (ex.: saúde gravada pelo Worker): reaplica a ação sobre a linha relida e comita mais uma vez.
    /// Só CONEXAO_ALTERADA se Modo ou identificador mudaram, ou se o segundo commit também conflitar.
    /// </summary>
    public static async Task<ConexaoIntegracao> ResolverAsync(
        IConexaoIntegracaoRepository conexoes, IUnitOfWork unitOfWork, ConexaoIntegracao desejada,
        ModoConexaoIntegracao modoAnterior, string identificadorAnterior,
        Func<ConexaoIntegracao, Task<bool>> reaplicar, Guid empresaId, string provedor, CancellationToken ct)
    {
        unitOfWork.DescartarAlteracoesPendentes();
        var relida = await conexoes.ObterAsync(empresaId, provedor, ct);
        var mudaEstado = desejada.Modo != modoAnterior || desejada.IdentificadorExterno != identificadorAnterior;
        if (mudaEstado && relida is not null && relida.Modo == desejada.Modo && relida.IdentificadorExterno == desejada.IdentificadorExterno)
            return relida;
        if (relida is null || relida.Modo != modoAnterior || relida.IdentificadorExterno != identificadorAnterior)
            throw ConexaoIntegracaoErros.Alterada();

        if (!await reaplicar(relida)) return relida;
        try
        {
            await unitOfWork.CommitAsync();
        }
        catch (Exception ex) when (unitOfWork.EhConflitoDeConcorrencia(ex))
        {
            unitOfWork.DescartarAlteracoesPendentes();
            throw ConexaoIntegracaoErros.Alterada();
        }

        return relida;
    }
}
