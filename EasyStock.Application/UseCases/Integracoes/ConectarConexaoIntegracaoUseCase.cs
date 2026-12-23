using EasyStock.Application.Ports.Output.Integration.Conexao;
using EasyStock.Domain.Integration;

namespace EasyStock.Application.UseCases.Integracoes;

public sealed record ConectarConexaoIntegracaoCommand(Guid EmpresaId, string Provedor, string IdentificadorExterno);

/// <summary>
/// Conecta a loja a um provedor (F1.1, #3857). Antes de gravar confere no provedor que o identificador está entre as lojas
/// autorizadas das credenciais do integrador (B-2): fora da lista é recusado e auditado; conferido, a conexão nasce verificada
/// e saudável. Sem como conferir (cliente desligado) grava Producao e sem teste, fora do índice global: não prende o merchant.
/// Religar a mesma loja em somente consulta mantém a saúde. O merchant que já é de outra empresa é detectado pela violação do
/// índice único global (o RLS esconde a linha alheia) e vira um erro neutro, sem dizer de quem é; a recusa fica na auditoria da
/// empresa que tentou. Trocar de loja com pedido aberto é recusado. A auditoria entra no mesmo commit: se ela falhar, a ação
/// falha (fail-closed). O merchant não é segredo (ADR-0075 D1), então a auditoria guarda o identificador.
/// </summary>
public sealed class ConectarConexaoIntegracaoUseCase(
    IConexaoIntegracaoRepository conexoes,
    ILojasDoMarketplace lojas,
    IAuditLogRepository auditoria,
    ICurrentUserAccessor usuario,
    IUnitOfWork unitOfWork,
    TimeProvider relogio)
{
    public async Task<ConexaoIntegracaoDto> ExecuteAsync(ConectarConexaoIntegracaoCommand command, CancellationToken ct = default)
    {
        var provedor = ConexaoIntegracaoValidacao.Provedor(command.Provedor);
        var identificador = ConexaoIntegracaoValidacao.Identificador(command.IdentificadorExterno);
        var agora = relogio.GetUtcNow().UtcDateTime;

        var detalhes = $"identificador={identificador}";
        var conexao = await conexoes.ObterAsync(command.EmpresaId, provedor, ct);
        var existia = conexao is not null;
        var anteriorModo = conexao?.Modo ?? ModoConexaoIntegracao.Producao;
        var anteriorId = conexao?.IdentificadorExterno ?? identificador;
        var jaConferida = conexao is { Modo: ModoConexaoIntegracao.SomenteConsulta, VerificadaEm: not null } && anteriorId == identificador;
        if (conexao is { Modo: ModoConexaoIntegracao.Producao } && anteriorId == identificador) return ConexaoIntegracaoDto.De(conexao);

        var troca = conexao is { Modo: not ModoConexaoIntegracao.Desconectado } && anteriorId != identificador;
        if (troca && await conexoes.ExistePedidoAbertoDoCanalAsync(command.EmpresaId, provedor, ct))
            throw new UseCaseValidationException(ConexaoIntegracaoErros.PedidoAberto,
                "Feche os pedidos abertos desta integração antes de trocar a loja.");
        if (troca) detalhes = $"identificador_anterior={anteriorId};{detalhes}";

        var conferida = jaConferida || await ConferirAsync(command, provedor, identificador, detalhes, ct);

        if (conexao is null)
        {
            conexao = ConexaoIntegracao.Criar(command.EmpresaId, provedor, identificador, agora);
            await conexoes.AdicionarAsync(conexao, ct);
        }
        else
        {
            conexao.Reconectar(identificador, agora);
        }

        if (conferida && !jaConferida) conexao.RegistrarTeste(true, agora);

        await auditoria.AddAsync(ConexaoIntegracaoAuditoria.Linha(usuario, command.EmpresaId, "integracao.conectada", provedor, detalhes));
        try
        {
            await unitOfWork.CommitAsync();
        }
        catch (Exception ex) when (unitOfWork.EhViolacaoDeUnicidade(ex, ConexaoIntegracao.IndiceIdentificadorAtivo)
                                   || (!existia && unitOfWork.EhViolacaoDeUnicidade(ex, ConexaoIntegracao.IndiceEmpresaProvedor)))
        {
            unitOfWork.DescartarAlteracoesPendentes();
            // Sem linha da empresa no início, achar uma agora é corrida da própria empresa (duas abas no primeiro
            // Conectar, índice empresa e provedor). Com linha, o UPDATE só viola o índice global: merchant alheio.
            var atual = existia ? null : await conexoes.ObterAsync(command.EmpresaId, provedor, ct);
            if (atual is not null)
            {
                if (atual.Modo == conexao.Modo && atual.IdentificadorExterno == conexao.IdentificadorExterno) return ConexaoIntegracaoDto.De(atual);
                throw ConexaoIntegracaoErros.Alterada();
            }

            await auditoria.AddAsync(ConexaoIntegracaoAuditoria.Linha(usuario, command.EmpresaId, "integracao.vinculo_recusado", provedor, detalhes, sucesso: false));
            await unitOfWork.CommitAsync();
            throw new UseCaseValidationException(ConexaoIntegracaoErros.Indisponivel, "Não foi possível vincular esta conexão a esta loja.");
        }
        catch (Exception ex) when (unitOfWork.EhConflitoDeConcorrencia(ex))
        {
            var relida = await ConexaoIntegracaoConflito.ResolverAsync(conexoes, unitOfWork, conexao, anteriorModo, anteriorId,
                async linha =>
                {
                    linha.Reconectar(identificador, agora);
                    if (conferida && !jaConferida) linha.RegistrarTeste(true, agora);
                    await auditoria.AddAsync(ConexaoIntegracaoAuditoria.Linha(usuario, command.EmpresaId, "integracao.conectada", provedor, detalhes));
                    return true;
                }, command.EmpresaId, provedor, ct);
            return ConexaoIntegracaoDto.De(relida);
        }

        return ConexaoIntegracaoDto.De(conexao);
    }

    /// <summary>
    /// Falso quando não há como conferir (grava sem teste). Verdadeiro se o identificador está entre as lojas autorizadas.
    /// Fora da lista recusa e audita; consulta que falha recusa sem gravar.
    /// </summary>
    private async Task<bool> ConferirAsync(ConectarConexaoIntegracaoCommand command, string provedor, string identificador, string detalhes, CancellationToken ct)
    {
        IReadOnlyList<LojaDoMarketplace>? autorizadas;
        try
        {
            autorizadas = await lojas.ListarAsync(provedor, ct);
        }
        catch (LojasIndisponiveisException)
        {
            throw new UseCaseValidationException(ConexaoIntegracaoErros.ConferenciaIndisponivel,
                "Não foi possível conferir a loja agora. Tente de novo em instantes.");
        }

        if (autorizadas is null) return false;
        if (autorizadas.Any(l => string.Equals(l.Id, identificador, StringComparison.OrdinalIgnoreCase))) return true;

        await auditoria.AddAsync(ConexaoIntegracaoAuditoria.Linha(usuario, command.EmpresaId, "integracao.vinculo_recusado", provedor, detalhes, sucesso: false));
        await unitOfWork.CommitAsync();
        throw new UseCaseValidationException(ConexaoIntegracaoErros.MerchantNaoAutorizado,
            "Esta loja não está entre as autorizadas para a conta de integração.");
    }
}
