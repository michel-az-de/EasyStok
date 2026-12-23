using EasyStock.Domain.Integration;

namespace EasyStock.Application.UseCases.Integracoes;

public sealed record DesconectarConexaoIntegracaoCommand(Guid EmpresaId, string Provedor);

/// <summary>
/// Desconecta a loja (F1.1, #3857). Com pedido aberto do canal vira <see cref="ModoConexaoIntegracao.SomenteConsulta"/>
/// e só conclui, liberando o identificador, quando chamada de novo sem pedido aberto. Repetir sem mudança de estado
/// responde como sucesso, sem nova auditoria.
/// </summary>
public sealed class DesconectarConexaoIntegracaoUseCase(
    IConexaoIntegracaoRepository conexoes,
    IAuditLogRepository auditoria,
    ICurrentUserAccessor usuario,
    IUnitOfWork unitOfWork,
    TimeProvider relogio)
{
    public async Task<ConexaoIntegracaoDto> ExecuteAsync(DesconectarConexaoIntegracaoCommand command, CancellationToken ct = default)
    {
        var provedor = ConexaoIntegracaoValidacao.Provedor(command.Provedor);
        var conexao = await conexoes.ObterAsync(command.EmpresaId, provedor, ct)
            ?? throw new UseCaseValidationException(ConexaoIntegracaoErros.NaoEncontrada, "Conexão não encontrada.");

        return await unitOfWork.ExecuteInTransactionSemRetryAsync(async token =>
        {
            // Trava a linha antes de olhar os pedidos (V-1): o pedido importado depois da checagem espera o commit.
            await conexoes.TravarAsync(conexao, token);
            var temPedidoAberto = await conexoes.ExistePedidoAbertoDoCanalAsync(command.EmpresaId, provedor, token);
            var agora = relogio.GetUtcNow().UtcDateTime;
            var anteriorModo = conexao.Modo;
            var anteriorId = conexao.IdentificadorExterno;
            if (!conexao.Desconectar(temPedidoAberto, agora)) return ConexaoIntegracaoDto.De(conexao);

            await auditoria.AddAsync(Linha(conexao));
            try
            {
                await unitOfWork.CommitAsync();
            }
            catch (Exception ex) when (unitOfWork.EhConflitoDeConcorrencia(ex))
            {
                var relida = await ConexaoIntegracaoConflito.ResolverAsync(conexoes, unitOfWork, conexao, anteriorModo, anteriorId,
                    async linha =>
                    {
                        if (!linha.Desconectar(temPedidoAberto, agora)) return false;
                        await auditoria.AddAsync(Linha(linha));
                        return true;
                    }, command.EmpresaId, provedor, token);
                return ConexaoIntegracaoDto.De(relida);
            }

            return ConexaoIntegracaoDto.De(conexao);
        }, ct);

        AuditLog Linha(ConexaoIntegracao c) => ConexaoIntegracaoAuditoria.Linha(usuario, command.EmpresaId, "integracao.desconectada", provedor,
            $"identificador={c.IdentificadorExterno};modo={ConexaoIntegracaoDto.Camel(c.Modo)}");
    }
}
