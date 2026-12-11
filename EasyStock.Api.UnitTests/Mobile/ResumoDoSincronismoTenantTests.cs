using EasyStock.Api.Mobile.Services;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Mobile;
using EasyStock.Infra.Postgre.Data;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace EasyStock.Api.UnitTests.Mobile;

/// <summary>
/// #3734: sem RLS (InMemory) o filtro de tenant da subconsulta de espelhos e a unica barreira. No E2E o RLS de
/// mobile_clients esconde a linha alheia e a mutacao nao ficaria vermelha.
/// </summary>
public class ResumoDoSincronismoTenantTests
{
    [Fact]
    public async Task Espelho_de_outra_empresa_nao_tira_o_cliente_ativo_do_tenant_da_contagem()
    {
        var options = new DbContextOptionsBuilder<EasyStockDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        var empresa = Guid.NewGuid();
        var outraEmpresa = Guid.NewGuid();
        var ativo = Cliente.Criar(empresa, "Ativo");
        using var db = new EasyStockDbContext(options);
        db.Set<Cliente>().Add(ativo);
        db.Set<Client>().Add(new Client { Id = "c-alheio", Name = "Alheio", EmpresaId = outraEmpresa, LojaId = Guid.NewGuid(), ErpClienteId = ativo.Id });
        await db.SaveChangesAsync();

        var tipos = await new ResumoDoSincronismo(db, TimeProvider.System)
            .CalcularAsync(empresa, Guid.NewGuid(), DateTime.UtcNow.AddDays(-30), CancellationToken.None);

        tipos.Single(t => t.Tipo == ResumoDoSincronismo.TipoCliente).Contagem.Should().Be(1, "o espelho alheio nao e deste tenant");
    }
}
