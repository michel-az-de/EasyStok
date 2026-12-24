using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Reporting;
using EasyStock.Application.Reporting;
using EasyStock.Application.UseCases.Reports;
using EasyStock.Domain.Reporting;

namespace EasyStock.Application.Tests.UseCases.Reports;

/// <summary>
/// #4082: relatorio de contexto Tenant e da empresa do token de quem pede. Antes o SuperAdmin gravava
/// <c>Guid.Empty</c> mesmo tendo empresa, e quem nao tinha empresa recebia um arquivo vazio sem aviso.
/// </summary>
public sealed class RelatorioPorEmpresaTests
{
    private const string Chave = "vendas.teste";
    private const string Mensagem =
        "Este relatório é por empresa. Seu usuário não tem empresa, então o arquivo sairia vazio.";

    private readonly IReportRunRepository _repo = Substitute.For<IReportRunRepository>();
    private readonly IServiceProvider _servicos = Substitute.For<IServiceProvider>();

    private static ReportRegistry Registry(ReportContexto contexto = ReportContexto.Tenant)
    {
        var definicao = Substitute.For<IReportDefinition>();
        definicao.Key.Returns(Chave);
        definicao.Contexto.Returns(contexto);
        definicao.FormatosSuportados.Returns([ReportFormat.Csv]);
        definicao.Retencao.Returns(TimeSpan.FromDays(7));
        definicao.MaxTentativas.Returns(3);
        definicao.SemanticVersion.Returns("1.0.0");
        return new ReportRegistry([definicao]);
    }

    private static ICurrentUserAccessor SuperAdmin(Guid empresa)
    {
        var usuario = Substitute.For<ICurrentUserAccessor>();
        usuario.Nivel.Returns(NivelAcesso.SuperAdmin);
        usuario.UsuarioId.Returns(Guid.NewGuid());
        usuario.EmpresaId.Returns(empresa);
        return usuario;
    }

    private Task<EnqueueReportRunResult> Enfileirar(
        ICurrentUserAccessor usuario, ReportContexto contexto = ReportContexto.Tenant, string? chave = "chave-1") =>
        new EnqueueReportRunUseCase(_repo, Registry(contexto), usuario)
            .ExecuteAsync(new EnqueueReportRunCommand(Chave, "{}", ReportFormat.Csv, chave, "conferencia"));

    [Fact]
    public async Task Enfileirar_SemEmpresa_RecusaSemGravar()
    {
        var act = () => Enfileirar(SuperAdmin(Guid.Empty));

        (await act.Should().ThrowAsync<ArgumentException>()).Which.Message.Should().Be(Mensagem);
        _repo.ReceivedCalls().Should().BeEmpty();
    }

    [Fact]
    public async Task Enfileirar_ComEmpresa_GravaEDeduplicaPelaEmpresaDoToken()
    {
        var empresa = Guid.NewGuid();
        var usuario = SuperAdmin(empresa);

        await Enfileirar(usuario);

        await _repo.Received(1).AddAsync(Arg.Is<ReportRun>(r => r.EmpresaId == empresa), Arg.Any<CancellationToken>());
        await _repo.Received(1).FindByIdempotencyKeyAsync(
            empresa, usuario.UsuarioId, "chave-1", Arg.Any<CancellationToken>());
        await _repo.Received(1).FindRecentByParamsHashAsync(
            empresa, usuario.UsuarioId, Arg.Any<string>(), Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Enfileirar_AdminSaaSSemEmpresa_SegueSemEmpresa()
    {
        await Enfileirar(SuperAdmin(Guid.Empty), ReportContexto.AdminSaaS);

        await _repo.Received(1).AddAsync(Arg.Is<ReportRun>(r => r.EmpresaId == null), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Preview_SemEmpresa_RecusaAntesDeExecutar()
    {
        var useCase = new PreviewReportUseCase(Registry(), _servicos, SuperAdmin(Guid.Empty));

        var act = () => useCase.ExecuteAsync(new PreviewReportQuery(Chave, "{}"), CancellationToken.None);

        (await act.Should().ThrowAsync<ArgumentException>()).Which.Message.Should().Be(Mensagem);
        _servicos.ReceivedCalls().Should().BeEmpty();
    }

    [Fact]
    public async Task Data_SemEmpresa_RecusaAntesDeExecutar()
    {
        var useCase = new GetReportDataUseCase(Registry(), _servicos, SuperAdmin(Guid.Empty));

        var act = () => useCase.ExecuteAsync(new GetReportDataQuery(Chave, "{}"), CancellationToken.None);

        (await act.Should().ThrowAsync<ArgumentException>()).Which.Message.Should().Be(Mensagem);
        _servicos.ReceivedCalls().Should().BeEmpty();
    }
}
