using EasyStock.Api.Controllers;
using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Reporting;
using EasyStock.Application.Reporting;
using EasyStock.Application.UseCases.Reports;
using EasyStock.Domain.Enums;
using EasyStock.Domain.Reporting;
using FluentAssertions;
using NSubstitute;

namespace EasyStock.Api.UnitTests.Controllers;

/// <summary>#4082: repetir reenfileira com a empresa de quem pede, nao com a da execucao antiga.</summary>
public class ReportsControllerRepeatTests
{
    [Fact]
    public async Task Repetir_run_por_empresa_sem_empresa_no_token_recusa_sem_gravar()
    {
        var repo = Substitute.For<IReportRunRepository>();
        var usuario = Substitute.For<ICurrentUserAccessor>();
        usuario.Nivel.Returns(NivelAcesso.SuperAdmin);
        usuario.UsuarioId.Returns(Guid.NewGuid());
        var definicao = Substitute.For<IReportDefinition>();
        definicao.Key.Returns("vendas.teste");
        definicao.Contexto.Returns(ReportContexto.Tenant);
        definicao.FormatosSuportados.Returns([ReportFormat.Csv]);
        var registry = new ReportRegistry([definicao]);
        var antiga = ReportRun.Enqueue(Guid.Empty, usuario.UsuarioId, "vendas.teste", ReportCategoria.Vendas,
            ReportContexto.Tenant, "{}", "hash", ReportFormat.Csv, "1.0.0", TimeSpan.FromDays(7));
        repo.GetByIdAsync(antiga.Id, Arg.Any<CancellationToken>()).Returns(antiga);

        var controller = new ReportsController(
            new EnqueueReportRunUseCase(repo, registry, usuario),
            new GetReportRunUseCase(repo, registry, Substitute.For<IRelatorioDownloadLink>(), usuario),
            null!, null!, null!, null!, null!, null!, null!, usuario, null!);

        var act = () => controller.RepeatRun(antiga.Id);

        await act.Should().ThrowAsync<ArgumentException>().WithMessage("Este relatório é por empresa.*");
        await repo.DidNotReceiveWithAnyArgs().AddAsync(default!, default);
    }
}
