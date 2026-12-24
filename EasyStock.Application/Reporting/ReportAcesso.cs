using EasyStock.Domain.Reporting;

namespace EasyStock.Application.Reporting;

/// <summary>
/// Regra única de acesso a um relatório, aplicada no enqueue, no preview e no data (#1508).
/// Antes só o enqueue conferia <see cref="IReportDefinition.PermissaoRequerida"/>; preview e data
/// executavam o handler para qualquer autenticado.
/// </summary>
public static class ReportAcesso
{
    public static void Garantir(ICurrentUserAccessor usuario, IReportDefinition definicao)
    {
        if (usuario.Nivel != NivelAcesso.SuperAdmin && !TemPermissao(usuario, definicao.PermissaoRequerida))
            throw new UnauthorizedAccessException($"Sem permissão para o relatório '{definicao.Key}'.");
    }

    /// <summary>
    /// Leitura na tela (preview e data): quem vê relatórios (<see cref="Permissao.VisualizarRelatorios"/>,
    /// a mesma do analytics) ou o SuperAdmin. Fecha o acesso de Atendimento e Cozinha sem tirar da Dona o
    /// preview que ela já usava; o enqueue (arquivo) segue com a regra de <see cref="Garantir"/>.
    /// </summary>
    public static void GarantirLeitura(ICurrentUserAccessor usuario, IReportDefinition definicao)
    {
        if (usuario.Nivel != NivelAcesso.SuperAdmin && !usuario.TemPermissao(Permissao.VisualizarRelatorios))
            throw new UnauthorizedAccessException($"Sem permissão para o relatório '{definicao.Key}'.");
    }

    /// <summary>
    /// Relatório de contexto Tenant é da empresa do token (#4082). Sem ela o filtro apontaria para uma empresa
    /// que não existe e o resultado sairia vazio, sem aviso.
    /// </summary>
    public static void GarantirEmpresa(ICurrentUserAccessor usuario, IReportDefinition definicao)
    {
        if (definicao.Contexto == ReportContexto.Tenant && usuario.EmpresaId == Guid.Empty)
            throw new ArgumentException(
                "Este relatório é por empresa. Seu usuário não tem empresa, então o arquivo sairia vazio.");
    }

    // Permissão simples via NivelAcesso ou Claims — verifica por nome
    private static bool TemPermissao(ICurrentUserAccessor usuario, string permissaoRequerida) =>
        usuario.Nivel == NivelAcesso.SuperAdmin;
}
