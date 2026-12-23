using EasyStock.Application.Ports.Output.Integration.Conexao;
using EasyStock.Domain.Integration;

namespace EasyStock.Application.UseCases.Integracoes;

public sealed record TestarConexaoIntegracaoCommand(Guid EmpresaId, string Provedor);

/// <summary>
/// Testa a conexão da loja (B-1): confere no provedor que o identificador segue entre as lojas autorizadas e grava a saúde
/// (Saudavel zera as falhas e marca a verificação; Falhando soma uma falha). O teste que verifica pela primeira vez entra
/// no índice global: se outra empresa já é dona do merchant, recusa de forma neutra. Sem como conferir (cliente desligado)
/// ou com a consulta fora do ar, não grava nada.
/// </summary>
public sealed class TestarConexaoIntegracaoUseCase(
    IConexaoIntegracaoRepository conexoes,
    ILojasDoMarketplace lojas,
    IAuditLogRepository auditoria,
    ICurrentUserAccessor usuario,
    IUnitOfWork unitOfWork,
    TimeProvider relogio)
{
    public async Task<ConexaoIntegracaoDto> ExecuteAsync(TestarConexaoIntegracaoCommand command, CancellationToken ct = default)
    {
        var provedor = ConexaoIntegracaoValidacao.Provedor(command.Provedor);
        var conexao = await conexoes.ObterAsync(command.EmpresaId, provedor, ct);
        if (conexao is null or { Modo: ModoConexaoIntegracao.Desconectado })
            throw new UseCaseValidationException(ConexaoIntegracaoErros.NaoEncontrada, "Conexão não encontrada.");

        IReadOnlyList<LojaDoMarketplace>? autorizadas;
        try
        {
            autorizadas = await lojas.ListarAsync(provedor, ct);
        }
        catch (LojasIndisponiveisException)
        {
            throw Indisponivel();
        }

        if (autorizadas is null) throw Indisponivel();

        var ok = autorizadas.Any(l => string.Equals(l.Id, conexao.IdentificadorExterno, StringComparison.OrdinalIgnoreCase));
        var agora = relogio.GetUtcNow().UtcDateTime;
        var modo = conexao.Modo;
        var identificador = conexao.IdentificadorExterno;
        conexao.RegistrarTeste(ok, agora);
        await auditoria.AddAsync(Linha(conexao, ok));
        try
        {
            await unitOfWork.CommitAsync();
        }
        catch (Exception ex) when (unitOfWork.EhViolacaoDeUnicidade(ex, ConexaoIntegracao.IndiceIdentificadorAtivo))
        {
            unitOfWork.DescartarAlteracoesPendentes();
            await auditoria.AddAsync(ConexaoIntegracaoAuditoria.Linha(usuario, command.EmpresaId, "integracao.vinculo_recusado", provedor,
                $"identificador={identificador}", sucesso: false));
            await unitOfWork.CommitAsync();
            throw new UseCaseValidationException(ConexaoIntegracaoErros.Indisponivel, "Não foi possível vincular esta conexão a esta loja.");
        }
        catch (Exception ex) when (unitOfWork.EhConflitoDeConcorrencia(ex))
        {
            var relida = await ConexaoIntegracaoConflito.ResolverAsync(conexoes, unitOfWork, conexao, modo, identificador,
                async linha =>
                {
                    linha.RegistrarTeste(ok, agora);
                    await auditoria.AddAsync(Linha(linha, ok));
                    return true;
                }, command.EmpresaId, provedor, ct);
            return ConexaoIntegracaoDto.De(relida);
        }

        return ConexaoIntegracaoDto.De(conexao);

        AuditLog Linha(ConexaoIntegracao c, bool sucesso) => ConexaoIntegracaoAuditoria.Linha(usuario, command.EmpresaId, "integracao.testada", provedor,
            $"identificador={c.IdentificadorExterno};saude={ConexaoIntegracaoDto.Camel(c.Saude)}", sucesso);
    }

    private static UseCaseValidationException Indisponivel() =>
        new(ConexaoIntegracaoErros.ConferenciaIndisponivel, "Não foi possível conferir a loja agora. Tente de novo em instantes.");
}
