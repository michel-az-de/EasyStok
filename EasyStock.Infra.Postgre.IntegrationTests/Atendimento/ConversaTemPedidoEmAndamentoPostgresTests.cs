using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Sales;
using EasyStock.Infra.Postgre.Repositories.Atendimento;
using FluentAssertions;

namespace EasyStock.Infra.Postgre.IntegrationTests.Atendimento;

/// <summary>#3765: TemPedidoEmAndamentoAsync traduz e respeita status e empresa contra o PostgreSQL real.</summary>
[Collection("PostgreSqlTestCollection")]
public sealed class ConversaTemPedidoEmAndamentoPostgresTests(PostgreSqlDatabaseFixture fixture)
{
    [SkippableFact]
    public async Task SoPedidoEmAndamentoDaMesmaEmpresaConta()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponível");
        var empresa = Empresa.Criar("Conversa casa", null);
        var externa = Empresa.Criar("Conversa externa", null);
        var emAndamento = Pedido(empresa.Id, StatusPedidoMapper.Preparando);
        var entregue = Pedido(empresa.Id, StatusPedidoMapper.Entregue);
        var cancelado = Pedido(empresa.Id, StatusPedidoMapper.Cancelado);
        var deOutraEmpresa = Pedido(externa.Id, StatusPedidoMapper.Preparando);
        var cEmAndamento = Conversa(empresa.Id, "5511990000001", emAndamento.Id);
        var cEntregue = Conversa(empresa.Id, "5511990000002", entregue.Id);
        var cCancelado = Conversa(empresa.Id, "5511990000003", cancelado.Id);
        var cSemPedido = Conversa(empresa.Id, "5511990000004", null);
        var cAlheio = Conversa(empresa.Id, "5511990000005", deOutraEmpresa.Id);
        var cAnteriorEmPreparo = Conversa(empresa.Id, "5511990000006", emAndamento.Id);
        cAnteriorEmPreparo.DefinirPedidoEmAndamento(cancelado.Id);
        await using (var db = fixture.CreateDbContext())
        {
            db.Empresas.AddRange(empresa, externa);
            db.Pedidos.AddRange(emAndamento, entregue, cancelado, deOutraEmpresa);
            db.AtendimentoConversas.AddRange(cEmAndamento, cEntregue, cCancelado, cSemPedido, cAlheio, cAnteriorEmPreparo);
            await db.SaveChangesAsync();
        }

        await using var leitura = fixture.CreateDbContext();
        leitura.SetMobileTenantContext(empresa.Id); // o chamador real fixa o tenant da empresa do item
        var repo = new ConversaRepository(leitura);

        (await repo.TemPedidoEmAndamentoAsync(empresa.Id, cEmAndamento.Id)).Should().BeTrue();
        (await repo.TemPedidoEmAndamentoAsync(empresa.Id, cEntregue.Id)).Should().BeFalse();
        (await repo.TemPedidoEmAndamentoAsync(empresa.Id, cCancelado.Id)).Should().BeFalse();
        (await repo.TemPedidoEmAndamentoAsync(empresa.Id, cAnteriorEmPreparo.Id)).Should().BeTrue("o pedido anterior segue em preparo (#4072)");
        (await repo.TemPedidoEmAndamentoAsync(empresa.Id, cSemPedido.Id)).Should().BeFalse();
        (await repo.TemPedidoEmAndamentoAsync(empresa.Id, cAlheio.Id)).Should().BeFalse("o pedido é de outra empresa");
        (await repo.TemPedidoEmAndamentoAsync(externa.Id, cEmAndamento.Id)).Should().BeFalse("a conversa é de outra empresa");
    }

    private static Conversa Conversa(Guid empresaId, string contato, Guid? pedidoId)
    {
        var conversa = Domain.Entities.Atendimento.Conversa.Abrir(empresaId, contato, DateTime.UtcNow, "Cliente");
        if (pedidoId is { } id) conversa.DefinirPedidoEmAndamento(id);
        return conversa;
    }

    private static Pedido Pedido(Guid empresaId, string status) => new()
    {
        Id = Guid.NewGuid(), EmpresaId = empresaId, Status = status,
        ClienteNome = "Cliente", CriadoEm = DateTime.UtcNow, AlteradoEm = DateTime.UtcNow
    };
}
