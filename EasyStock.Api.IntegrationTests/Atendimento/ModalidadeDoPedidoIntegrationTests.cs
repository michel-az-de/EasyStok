using EasyStock.Domain.Entities;
using EasyStock.Domain.Sales;
using EasyStock.Infra.Postgre.Data;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EasyStock.Api.IntegrationTests.Atendimento;

// Classe parcial de PedidoConversaConcorrenciaTests: reaproveita a fábrica, o Postgres e o semeador dela.
public sealed partial class PedidoConversaConcorrenciaTests
{
    /// <summary>
    /// #3466 (S88): a migração sobe do zero com a coluna não nula e default 0 NO BANCO (a linha antiga lê Entrega e a
    /// imagem antiga, que não conhece a coluna, continua inserindo); Retirada grava e lê.
    /// </summary>
    [SkippableFact]
    public async Task Modalidade_ColunaComDefaultNoBanco_RetiradaGravaELe()
    {
        Skip.If(!_isAvailable, "Docker/PostgreSQL unavailable");
        await using var factory = CriarFactory();
        using var client = factory.CreateClient();
        await SemearAsync(factory);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
        db.SetMobileTenantContext(EmpresaId);

        var coluna = await db.Database.SqlQuery<string>(
            $"SELECT is_nullable || '|' || column_default AS \"Value\" FROM information_schema.columns WHERE table_name = 'pedidos' AND column_name = 'Modalidade'")
            .SingleAsync();
        coluna.Should().Be("NO|0");

        var antigo = Pedido.Criar(EmpresaId);
        var retirada = Pedido.Criar(EmpresaId);
        retirada.Modalidade = ModalidadeDoPedido.Retirada;
        db.Pedidos.AddRange(antigo, retirada);
        await db.SaveChangesAsync();

        // Imagem antiga depois de um rollback: INSERT sem a coluna Modalidade lê Entrega (default do banco).
        var cru = Guid.NewGuid();
        await db.Database.ExecuteSqlRawAsync($$"""
            DO $do$ DECLARE c text; BEGIN
              SELECT string_agg(quote_ident(column_name), ',') INTO c FROM information_schema.columns
               WHERE table_schema = current_schema() AND table_name = 'pedidos' AND column_name NOT IN ('Id', 'Modalidade');
              EXECUTE format('INSERT INTO pedidos ("Id", %s) SELECT %L::uuid, %s FROM pedidos WHERE "Id" = %L', c, '{{cru}}', c, '{{antigo.Id}}');
            END $do$;
            """);
        (await db.Pedidos.IgnoreQueryFilters().AsNoTracking().SingleAsync(p => p.Id == cru)).Modalidade
            .Should().Be(ModalidadeDoPedido.Entrega);

        var lidos = await db.Pedidos.IgnoreQueryFilters().AsNoTracking()
            .Where(p => p.Id == antigo.Id || p.Id == retirada.Id).ToDictionaryAsync(p => p.Id, p => p.Modalidade);
        lidos[antigo.Id].Should().Be(ModalidadeDoPedido.Entrega);
        lidos[retirada.Id].Should().Be(ModalidadeDoPedido.Retirada);
    }
}
