namespace EasyStock.Application.UseCases.Integracoes;

internal static class ConexaoIntegracaoAuditoria
{
    public static AuditLog Linha(ICurrentUserAccessor usuario, Guid empresaId, string acao, string provedor, string detalhes, bool sucesso = true)
    {
        var linha = AuditLog.Criar(usuario.UsuarioId, acao, sucesso, $"provedor={provedor};{detalhes}", usuario.Ip, usuario.UserAgent);
        linha.EmpresaId = empresaId;
        return linha;
    }
}
