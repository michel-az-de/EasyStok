using EasyStock.Domain.Integration;

namespace EasyStock.Application.UseCases.Integracoes;

public sealed record ConectarConexaoIntegracaoCommand(Guid EmpresaId, string Provedor, string IdentificadorExterno);

public sealed record DesconectarConexaoIntegracaoCommand(Guid EmpresaId, string Provedor);

/// <summary>
/// Conecta a loja a um provedor (F1.1, #3857). Grava Ativa e sem teste: fica fora do polling até a F1.2 conferir o
/// identificador. O merchant que já é de outra empresa é detectado pela violação do índice único global (o RLS
/// esconde a linha alheia) e vira um erro neutro, sem dizer de quem é nem repetir o valor. A auditoria entra no mesmo
/// commit: se ela falhar, a ação falha (fail-closed). A auditoria não leva o identificador.
/// </summary>
public sealed class ConectarConexaoIntegracaoUseCase(
    IConexaoIntegracaoRepository conexoes,
    IAuditLogRepository auditoria,
    ICurrentUserAccessor usuario,
    IUnitOfWork unitOfWork,
    TimeProvider relogio)
{
    public async Task<ModoConexaoIntegracao> ExecuteAsync(ConectarConexaoIntegracaoCommand command, CancellationToken ct = default)
    {
        var provedor = ConexaoIntegracaoEntrada.Provedor(command.Provedor);
        var identificador = ConexaoIntegracaoEntrada.Identificador(command.IdentificadorExterno);
        var agora = relogio.GetUtcNow().UtcDateTime;

        var conexao = await conexoes.ObterAsync(command.EmpresaId, provedor, ct);
        if (conexao is null)
        {
            conexao = ConexaoIntegracao.Criar(command.EmpresaId, provedor, identificador, agora);
            await conexoes.AdicionarAsync(conexao, ct);
        }
        else
        {
            conexao.Reconectar(identificador, agora);
        }

        await auditoria.AddAsync(ConexaoIntegracaoEntrada.Linha(usuario, command.EmpresaId, "integracao.conectada", provedor));
        try
        {
            await unitOfWork.CommitAsync();
        }
        catch (Exception ex) when (unitOfWork.EhViolacaoDeUnicidade(ex))
        {
            unitOfWork.DescartarAlteracoesPendentes();
            throw new UseCaseValidationException("conexao_indisponivel", "Não foi possível vincular esta conexão a esta loja.");
        }

        return conexao.Modo;
    }
}

/// <summary>
/// Desconecta a loja (F1.1, #3857). Com pedido aberto do canal vira <see cref="ModoConexaoIntegracao.SomenteConsulta"/>
/// e só desliga, liberando o identificador, quando chamada de novo sem pedido aberto.
/// </summary>
public sealed class DesconectarConexaoIntegracaoUseCase(
    IConexaoIntegracaoRepository conexoes,
    IAuditLogRepository auditoria,
    ICurrentUserAccessor usuario,
    IUnitOfWork unitOfWork,
    TimeProvider relogio)
{
    public async Task<ModoConexaoIntegracao> ExecuteAsync(DesconectarConexaoIntegracaoCommand command, CancellationToken ct = default)
    {
        var provedor = ConexaoIntegracaoEntrada.Provedor(command.Provedor);
        var conexao = await conexoes.ObterAsync(command.EmpresaId, provedor, ct)
            ?? throw new UseCaseValidationException("Conexão não encontrada.");

        var temPedidoAberto = await conexoes.ExistePedidoAbertoDoCanalAsync(command.EmpresaId, provedor, ct);
        conexao.Desconectar(temPedidoAberto, relogio.GetUtcNow().UtcDateTime);

        await auditoria.AddAsync(ConexaoIntegracaoEntrada.Linha(usuario, command.EmpresaId, "integracao.desconectada", provedor));
        await unitOfWork.CommitAsync();
        return conexao.Modo;
    }
}

internal static class ConexaoIntegracaoEntrada
{
    public static string Provedor(string? valor)
    {
        var p = (valor ?? "").Trim().ToLowerInvariant();
        if (p.Length is 0 or > ConexaoIntegracao.ProvedorMaximo)
            throw new UseCaseValidationException($"Provedor é obrigatório, até {ConexaoIntegracao.ProvedorMaximo} caracteres.");
        return p;
    }

    public static string Identificador(string? valor)
    {
        var i = (valor ?? "").Trim();
        if (i.Length is 0 or > ConexaoIntegracao.IdentificadorMaximo)
            throw new UseCaseValidationException($"Identificador é obrigatório, até {ConexaoIntegracao.IdentificadorMaximo} caracteres.");
        return i;
    }

    public static AuditLog Linha(ICurrentUserAccessor usuario, Guid empresaId, string acao, string provedor)
    {
        var linha = AuditLog.Criar(usuario.UsuarioId, acao, true, $"provedor={provedor}", usuario.Ip, usuario.UserAgent);
        linha.EmpresaId = empresaId;
        return linha;
    }
}
