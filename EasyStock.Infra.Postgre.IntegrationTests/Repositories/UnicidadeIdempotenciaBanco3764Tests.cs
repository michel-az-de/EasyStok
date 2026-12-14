using EasyStock.Domain.Entities;
using EasyStock.Domain.ValueObjects;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace EasyStock.Infra.Postgre.IntegrationTests.Repositories;

/// <summary>
/// #3764 (banco-modelo-1, 2 e 3): a idempotencia era leitura seguida de insercao. Duas gravacoes que leram
/// "nao existe" inseriam as duas linhas. O banco passa a barrar a segunda com 23505; o filtro de cada indice
/// preserva a repeticao legitima.
/// </summary>
[Collection("PostgreSqlTestCollection")]
public sealed class UnicidadeIdempotenciaBanco3764Tests(PostgreSqlDatabaseFixture fixture)
{
    private async Task<(Guid EmpresaId, Pedido Pedido)> PrepararAsync()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        await using var db = fixture.CreateDbContext();
        var empresaId = Guid.NewGuid();
        db.SetMobileTenantContext(empresaId);
        db.Empresas.Add(new Empresa { Id = empresaId, Nome = "Empresa 3764", Documento = empresaId.ToString("N")[..14], CriadoEm = DateTime.UtcNow, AlteradoEm = DateTime.UtcNow });
        var pedido = new Pedido { Id = Guid.NewGuid(), EmpresaId = empresaId, Status = "aguardando", Total = Dinheiro.Zero, CriadoEm = DateTime.UtcNow, AlteradoEm = DateTime.UtcNow };
        db.Pedidos.Add(pedido);
        await db.SaveChangesAsync();
        return (empresaId, pedido);
    }

    // Duas "sessoes" que ja leram "nao existe": cada uma grava no seu contexto.
    private async Task<int> GravarAsync(Guid empresaId, params object[] entidades)
    {
        var gravadas = 0;
        foreach (var e in entidades)
        {
            await using var db = fixture.CreateDbContext();
            db.SetMobileTenantContext(empresaId);
            db.Add(e);
            try { await db.SaveChangesAsync(); gravadas++; }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: "23505" }) { }
        }
        return gravadas;
    }

    private static MovimentoCaixa Mov(Guid empresaId, string? referencia, bool estornado = false)
    {
        var m = MovimentoCaixa.Criar(empresaId, "entrada", 10m);
        m.Referencia = referencia;
        if (estornado) m.EstornadoEm = DateTime.UtcNow;
        return m;
    }

    [SkippableFact]
    public async Task MovimentoCaixa_mesma_referencia_do_aparelho_na_empresa_grava_uma_vez()
    {
        var (empresaId, _) = await PrepararAsync();
        var gravadas = await GravarAsync(empresaId, Mov(empresaId, "mobile:c1"), Mov(empresaId, "mobile:c1"));
        gravadas.Should().Be(1);
    }

    [SkippableFact]
    public async Task MovimentoCaixa_preserva_repeticao_legitima_e_outra_empresa()
    {
        var (empresaId, _) = await PrepararAsync();
        var (outra, _) = await PrepararAsync();
        // digitada repete; vazia/nula repete; estornado libera a referencia; outra empresa pode usar a mesma
        var gravadas = await GravarAsync(empresaId, Mov(empresaId, "NF-1"), Mov(empresaId, "NF-1"), Mov(empresaId, null), Mov(empresaId, null),
            Mov(empresaId, "mobile:c2", estornado: true), Mov(empresaId, "mobile:c2"));
        gravadas += await GravarAsync(outra, Mov(outra, "mobile:c2"));
        gravadas.Should().Be(7);
    }

    [SkippableFact]
    public async Task PedidoPagamento_mesma_referencia_no_pedido_grava_uma_vez()
    {
        var (empresaId, pedido) = await PrepararAsync();
        PedidoPagamento Pag(string? r) => new() { Id = Guid.NewGuid(), PedidoId = pedido.Id, Metodo = "pix", Valor = 5m, PagoEm = DateTime.UtcNow, Referencia = r };
        (await GravarAsync(empresaId, Pag("123456"), Pag("123456"))).Should().Be(1);
        // sem referencia repete (dinheiro, parcial)
        (await GravarAsync(empresaId, Pag(null), Pag(""), Pag(""))).Should().Be(3);
        // a mesma referencia em outro pedido e permitida
        var (_, outroPedido) = await PrepararAsync();
        (await GravarAsync(outroPedido.EmpresaId, new PedidoPagamento { Id = Guid.NewGuid(), PedidoId = outroPedido.Id, Metodo = "pix", Valor = 5m, PagoEm = DateTime.UtcNow, Referencia = "123456" })).Should().Be(1);
    }

    [SkippableFact]
    public async Task EstornoOnline_so_uma_solicitacao_pendente_por_recebimento()
    {
        var (empresaId, pedido) = await PrepararAsync();
        var pagamento = new PedidoPagamento { Id = Guid.NewGuid(), PedidoId = pedido.Id, Metodo = "pix", Valor = 50m, PagoEm = DateTime.UtcNow, Referencia = "999" };
        await GravarAsync(empresaId, pagamento);
        PedidoEstornoOnline Est(string situacao, string? externo = null) => new()
        {
            Id = Guid.NewGuid(), EmpresaId = empresaId, PedidoId = pedido.Id, PagamentoId = pagamento.Id, PagamentoExternoId = "999",
            Valor = 5m, Motivo = "m", Situacao = situacao, EstornoExternoId = externo, CriadoEm = DateTime.UtcNow,
            // o check ck_estorno_online_confirmacao exige movimento so no confirmado; recusado/pendente seguem sem
        };
        (await GravarAsync(empresaId, Est("pendente"), Est("pendente"))).Should().Be(1);
        // recusados repetem (o unico antigo aceita NULL distinto)
        (await GravarAsync(empresaId, Est("recusado"), Est("recusado"))).Should().Be(2);
    }
}
