using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.UseCases.AtualizarUsuario;
using Microsoft.Extensions.Logging;

namespace EasyStock.Application.Tests.UseCases;

/// <summary>
/// #3761 (seguranca-3): a guarda de tenant de PUT /api/usuarios/{id} exige vínculo ATIVO com a empresa do token.
/// Quem foi desativado na empresa A e segue ativo na B não tem o nome editado pelo admin da A.
/// </summary>
public class AtualizarUsuarioGuardaDeTenantTests
{
    private readonly IUsuarioRepository _usuarios = Substitute.For<IUsuarioRepository>();
    private readonly ICurrentUserAccessor _atual = Substitute.For<ICurrentUserAccessor>();
    private readonly Guid _empresaA = Guid.NewGuid();
    private readonly Usuario _pessoa = Usuario.Criar("Ana", "ana@casadababa.com", "hash");

    public AtualizarUsuarioGuardaDeTenantTests()
    {
        _atual.Nivel.Returns(NivelAcesso.Admin);
        _atual.EmpresaId.Returns(_empresaA);
        _usuarios.GetByIdAsync(_pessoa.Id).Returns(_pessoa);
    }

    [Fact]
    public async Task VinculoInativoComAEmpresaDoTokenNaoEditaOUsuario()
    {
        _pessoa.Empresas.Add(new UsuarioEmpresa { UsuarioId = _pessoa.Id, EmpresaId = _empresaA, Ativo = false });
        _pessoa.Empresas.Add(new UsuarioEmpresa { UsuarioId = _pessoa.Id, EmpresaId = Guid.NewGuid(), Ativo = true });

        var act = () => UseCase().ExecuteAsync(new AtualizarUsuarioCommand(_pessoa.Id, "Nome Trocado", null));

        (await act.Should().ThrowAsync<UseCaseValidationException>()).WithMessage("Usuario nao encontrado.");
        _pessoa.Nome.Should().Be("Ana");
    }

    // A guarda recusa antes de tocar a hierarquia e os serviços de contato: não entram neste cenário.
    private AtualizarUsuarioUseCase UseCase() => new(
        _usuarios, _atual, Substitute.For<IUnitOfWork>(), null!, null!, null!,
        Substitute.For<IAuditLogRepository>(), Substitute.For<ILogger<AtualizarUsuarioUseCase>>());
}
