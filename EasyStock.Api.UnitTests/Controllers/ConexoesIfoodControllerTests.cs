using EasyStock.Api.Controllers;
using EasyStock.Api.Http;
using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.UseCases.Integracoes;
using EasyStock.Domain.Integration;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using NSubstitute;

namespace EasyStock.Api.UnitTests.Controllers;

/// <summary>F1.1 (#3857): o 409 da conexão leva o código estável do use case, não o CONFLICT genérico.</summary>
public class ConexoesIfoodControllerTests
{
    private const string Merchant = "6f1d1f0e-3c1b-4c55-9a7e-0b8f3f6a1111";
    private const string Outro = "7a2e2a1f-4d2c-4d66-8b8f-1c9a4a7b2222";
    private readonly Guid _empresa = Guid.NewGuid();
    private readonly IConexaoIntegracaoRepository _conexoes = Substitute.For<IConexaoIntegracaoRepository>();
    private readonly IUnitOfWork _uow = Substitute.For<IUnitOfWork>();
    private readonly ICurrentUserAccessor _usuario = Substitute.For<ICurrentUserAccessor>();

    private ConexoesIfoodController Controller()
    {
        _usuario.EmpresaId.Returns(_empresa);
        var auditoria = Substitute.For<IAuditLogRepository>();
        return new ConexoesIfoodController(
            new ConsultarConexaoIntegracaoUseCase(_conexoes),
            new ConectarConexaoIntegracaoUseCase(_conexoes, auditoria, _usuario, _uow, TimeProvider.System),
            new DesconectarConexaoIntegracaoUseCase(_conexoes, auditoria, _usuario, _uow, TimeProvider.System),
            _usuario);
    }

    private static string? Codigo(IActionResult r) =>
        ((ApiErrorResponse)((ConflictObjectResult)r).Value!).Error.Code;

    [Fact]
    public async Task Corrida_da_propria_empresa_responde_409_com_o_codigo_conexao_alterada()
    {
        var violacao = new InvalidOperationException("23505");
        var chamadas = 0;
        _uow.CommitAsync().Returns<int>(_ => ++chamadas == 1 ? throw violacao : 1);
        _uow.EhViolacaoDeUnicidade(violacao).Returns(true);
        var daOutraAba = ConexaoIntegracao.Criar(_empresa, "ifood", Merchant, DateTime.UtcNow);
        _conexoes.ObterAsync(_empresa, "ifood", Arg.Any<CancellationToken>()).Returns((ConexaoIntegracao?)null, daOutraAba);

        var r = await Controller().Conectar(new ConectarIfoodBody(Outro), default);

        r.Should().BeOfType<ConflictObjectResult>();
        Codigo(r).Should().Be("CONEXAO_ALTERADA");
    }
}
