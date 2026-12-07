using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Storefront;
using EasyStock.Infra.Postgre.Repositories.Storefront;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace EasyStock.Infra.Postgre.IntegrationTests.Repositories;

/// <summary>
/// #3651: na conferência do chat do site o pedido nasce sem cliente, e o bloqueio (S24) é conferido só pela flag
/// dos cadastros do telefone digitado. A consulta precisa traduzir no banco e achar o telefone nas formas gravadas.
/// </summary>
public sealed class BloqueioPorTelefoneIntegrationTests(PostgreSqlDatabaseFixture fixture) : IClassFixture<PostgreSqlDatabaseFixture>
{
    [SkippableFact]
    public async Task ExisteBloqueadoPorTelefone_AchaPorTelefoneEPorHash_SoDaEmpresaESoBloqueado()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "PostgreSQL indisponível");
        var empresa = Empresa.Criar("Bloqueio 3651", "36510000000191");
        var outra = Empresa.Criar("Bloqueio 3651 alheia", "36510000000272");
        const string porTelefone = "+5511987653651", semDdi = "+5511987653652", porHash = "+5511987653653",
            livre = "+5511987653654", alheio = "+5511987653655";

        var bloqueadaPorTelefone = Cliente.Criar(empresa.Id, "Bloqueada 3651 Telefone");
        bloqueadaPorTelefone.Telefone = porTelefone;
        bloqueadaPorTelefone.Bloquear("teste", DateTime.UtcNow);
        var bloqueadaSemDdi = Cliente.Criar(empresa.Id, "Bloqueada 3651 Sem DDI");
        bloqueadaSemDdi.Telefone = semDdi[3..];
        bloqueadaSemDdi.Bloquear("teste", DateTime.UtcNow);
        var bloqueadaPorHash = Cliente.Criar(empresa.Id, "Bloqueada 3651 Hash");
        bloqueadaPorHash.TelefoneHash = ClienteOtp.CalcularTelefoneHash(porHash);
        bloqueadaPorHash.Bloquear("teste", DateTime.UtcNow);
        var naoBloqueada = Cliente.Criar(empresa.Id, "Livre 3651");
        naoBloqueada.Telefone = livre;
        var bloqueadaDeOutraEmpresa = Cliente.Criar(outra.Id, "Bloqueada 3651 Alheia");
        bloqueadaDeOutraEmpresa.Telefone = alheio;
        bloqueadaDeOutraEmpresa.Bloquear("teste", DateTime.UtcNow);

        await using (var gravar = fixture.CreateDbContext())
        {
            using var bypass = gravar.UseRowLevelSecurityBypass();
            await gravar.Database.MigrateAsync();
            gravar.Empresas.AddRange(empresa, outra);
            gravar.Clientes.AddRange(bloqueadaPorTelefone, bloqueadaSemDdi, bloqueadaPorHash, naoBloqueada, bloqueadaDeOutraEmpresa);
            await gravar.SaveChangesAsync();
        }

        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(empresa.Id);
        var clientes = new ClienteStorefrontRepository(db);
        Task<bool> Existe(string telefone) =>
            clientes.ExisteBloqueadoPorTelefoneAsync(empresa.Id, telefone, ClienteOtp.CalcularTelefoneHash(telefone));

        (await Existe(porTelefone)).Should().BeTrue("o telefone principal do cadastro bloqueado é o digitado");
        (await Existe(semDdi)).Should().BeTrue("cadastro antigo guarda o telefone sem o 55");
        (await Existe(porHash)).Should().BeTrue("cadastro do site guarda só o hash do telefone");
        (await Existe(livre)).Should().BeFalse("cadastro não bloqueado não barra");
        (await Existe(alheio)).Should().BeFalse("bloqueio de outra empresa não vale aqui");
    }
}
