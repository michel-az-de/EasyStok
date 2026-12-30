using EasyStock.Application.DependencyInjection;
using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.UseCases.Pedido;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Enums;
using EasyStock.Domain.Exceptions;
using EasyStock.Domain.ValueObjects;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Infra.Postgre.DependencyInjection;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace EasyStock.Infra.Postgre.IntegrationTests.Workflows;

/// <summary>
/// Recebimento de compra (PedidoFornecedor) ponta a ponta contra Postgres real:
/// pedido com itens -> processar recebimento parcial -> entrada de estoque +
/// movimentacao Compra -> processar recebimento restante -> pedido Recebido.
///
/// Construido via DI de PRODUCAO (AddEasyStockApplication + AddEasyStockPostgreInfrastructure)
/// para validar atomicidade da transacao (#1019): se a 2a entrada falhar, a 1a
/// NAO fica orfa no banco (rollback reverte tudo).
/// </summary>
public class RecebimentoPedidoFornecedorIntegrationTests(PostgreSqlDatabaseFixture fixture)
    : IClassFixture<PostgreSqlDatabaseFixture>
{
    [SkippableFact]
    public async Task Recebimento_parcial_e_total_persiste_estoque_e_movimentacoes_atomicamente()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        await fixture.ResetDatabaseAsync();

        var (empresaId, produtoId1, produtoId2, pedidoId, itemId1, itemId2) = await SemearPedidoDeDoisItensAsync();
        var dataRecebimento1 = new DateTime(2026, 8, 5, 14, 0, 0, DateTimeKind.Utc);
        var dataRecebimento2 = new DateTime(2026, 8, 10, 9, 0, 0, DateTimeKind.Utc);

        // ── 2. Orquestrador via DI de producao ─────────────────────────────
        await using var provider = BuildProductionProvider();

        // ── 3. Recebimento PARCIAL: so item 1 (10 unidades) ────────────────
        await using (var scope = provider.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
            db.SetMobileTenantContext(empresaId);

            var useCase = scope.ServiceProvider.GetRequiredService<ProcessarRecebimentoPedidoFornecedorUseCase>();

            var result = await useCase.ExecuteAsync(new ProcessarRecebimentoPedidoFornecedorCommand(
                PedidoId: pedidoId,
                EmpresaId: empresaId,
                DataRecebimento: dataRecebimento1,
                ItensRecebidos: new Dictionary<Guid, decimal> { { itemId1, 10m } }));

            result.ItensProcessados.Should().Be(1);
            result.Mensagem.Should().Contain("1 itens processados");
        }

        // ── 4. Asserts pos-recebimento parcial ─────────────────────────────
        await using (var assert = fixture.CreateDbContext())
        {
            assert.SetMobileTenantContext(empresaId);

            var pedido = await assert.PedidosFornecedor
                .Include(p => p.Itens)
                .SingleAsync(p => p.Id == pedidoId);

            pedido.Status.Should().Be(StatusPedidoFornecedor.RecebidoParcial);
            pedido.DataRecebimento.Should().Be(dataRecebimento1);
            pedido.Itens.Single(i => i.Id == itemId1).QuantidadeRecebida.Should().Be(10m);
            pedido.Itens.Single(i => i.Id == itemId2).QuantidadeRecebida.Should().Be(0m);

            // 1 item de estoque criado (produto A)
            var itensEstoque = await assert.ItensEstoque.ToListAsync();
            itensEstoque.Should().HaveCount(1);
            itensEstoque[0].ProdutoId.Should().Be(produtoId1);
            itensEstoque[0].QuantidadeAtual.Value.Should().Be(10m);
            itensEstoque[0].CustoUnitario.Valor.Should().Be(50m);

            // 1 movimentacao de entrada (Compra)
            var movs = await assert.MovimentacoesEstoque.ToListAsync();
            movs.Should().HaveCount(1);
            movs[0].Tipo.Should().Be(TipoMovimentacaoEstoque.Entrada);
            movs[0].Natureza.Should().Be(NaturezaMovimentacaoEstoque.Compra);
            movs[0].Quantidade.Value.Should().Be(10m);
            movs[0].ProdutoId.Should().Be(produtoId1);
            movs[0].DocumentoReferencia.Should().Be($"{pedidoId}:{itemId1}:r10");
        }

        // ── 5. Recebimento TOTAL: item 2 (5 unidades) ──────────────────────
        await using (var scope = provider.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
            db.SetMobileTenantContext(empresaId);

            var useCase = scope.ServiceProvider.GetRequiredService<ProcessarRecebimentoPedidoFornecedorUseCase>();

            var result = await useCase.ExecuteAsync(new ProcessarRecebimentoPedidoFornecedorCommand(
                PedidoId: pedidoId,
                EmpresaId: empresaId,
                DataRecebimento: dataRecebimento2,
                ItensRecebidos: new Dictionary<Guid, decimal> { { itemId2, 5m } }));

            result.ItensProcessados.Should().Be(1);
        }

        // ── 6. Asserts pos-recebimento total ───────────────────────────────
        await using (var assert = fixture.CreateDbContext())
        {
            assert.SetMobileTenantContext(empresaId);

            var pedido = await assert.PedidosFornecedor
                .Include(p => p.Itens)
                .SingleAsync(p => p.Id == pedidoId);

            pedido.Status.Should().Be(StatusPedidoFornecedor.Recebido);
            pedido.DataRecebimento.Should().Be(dataRecebimento2);
            pedido.Itens.Single(i => i.Id == itemId1).QuantidadeRecebida.Should().Be(10m);
            pedido.Itens.Single(i => i.Id == itemId2).QuantidadeRecebida.Should().Be(5m);

            // 2 itens de estoque (A e B) — nao depende de ordem de Guid
            var itensEstoque = await assert.ItensEstoque.ToListAsync();
            itensEstoque.Should().HaveCount(2);
            itensEstoque.Should().ContainSingle(i => i.ProdutoId == produtoId1 && i.QuantidadeAtual!.Value == 10m);
            itensEstoque.Should().ContainSingle(i => i.ProdutoId == produtoId2 && i.QuantidadeAtual!.Value == 5m && i.CustoUnitario.Valor == 80m);

            // 2 movimentacoes de entrada (Compra) — nao depende de ordem de Guid
            var movs = await assert.MovimentacoesEstoque.ToListAsync();
            movs.Should().HaveCount(2);
            movs.Should().OnlyContain(m => m.Tipo == TipoMovimentacaoEstoque.Entrada);
            movs.Should().OnlyContain(m => m.Natureza == NaturezaMovimentacaoEstoque.Compra);
            movs.Should().ContainSingle(m => m.ProdutoId == produtoId1 && m.Quantidade.Value == 10m);
            movs.Should().ContainSingle(m => m.ProdutoId == produtoId2 && m.Quantidade.Value == 5m);
        }
    }

    [SkippableFact]
    public async Task Recebimento_idempotente_nao_dobra_estoque_em_retry()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        await fixture.ResetDatabaseAsync();

        var empresaId = Guid.NewGuid();
        var categoriaId = Guid.NewGuid();
        var produtoId = Guid.NewGuid();
        var fornecedorId = Guid.NewGuid();
        var pedidoId = Guid.NewGuid();
        var itemId = Guid.NewGuid();
        var dataPedido = new DateTime(2026, 8, 1, 10, 0, 0, DateTimeKind.Utc);
        var dataRecebimento = new DateTime(2026, 8, 5, 14, 0, 0, DateTimeKind.Utc);

        // ── Seed ───────────────────────────────────────────────────────────
        await using (var seed = fixture.CreateDbContext())
        {
            seed.Set<Empresa>().Add(new Empresa
            {
                Id = empresaId, Nome = "Empresa E2E",
                Documento = $"{Random.Shared.Next(100000, 999999)}",
                CriadoEm = DateTime.UtcNow, AlteradoEm = DateTime.UtcNow
            });
            seed.Set<Categoria>().Add(new Categoria
            {
                Id = categoriaId, EmpresaId = empresaId, Nome = "Geral",
                CriadoEm = DateTime.UtcNow, AlteradoEm = DateTime.UtcNow
            });
            seed.Set<Produto>().Add(new Produto
            {
                Id = produtoId, EmpresaId = empresaId, CategoriaId = categoriaId,
                Nome = "Produto Unico", Tipo = TipoProduto.Fisico, Status = StatusProduto.Ativo,
                PrecoReferencia = Dinheiro.FromDecimal(100m),
                CriadoEm = DateTime.UtcNow, AlteradoEm = DateTime.UtcNow
            });
            seed.Set<Fornecedor>().Add(new Fornecedor
            {
                Id = fornecedorId, EmpresaId = empresaId, Nome = "Fornecedor E2E",
                CriadoEm = DateTime.UtcNow, AlteradoEm = DateTime.UtcNow
            });
            seed.Set<PedidoFornecedor>().Add(new PedidoFornecedor
            {
                Id = pedidoId, EmpresaId = empresaId, FornecedorId = fornecedorId,
                DataPedido = dataPedido, Status = StatusPedidoFornecedor.Aberto,
                CriadoEm = dataPedido, AlteradoEm = dataPedido,
                Itens =
                {
                    new PedidoFornecedorItem
                    {
                        Id = itemId, PedidoFornecedorId = pedidoId, ProdutoId = produtoId,
                        Nome = "Produto Unico", Quantidade = 10, QuantidadeRecebida = 0,
                        CustoUnitario = 50m, CriadoEm = dataPedido
                    }
                }
            });
            await seed.SaveChangesAsync();
        }

        await using var provider = BuildProductionProvider();

        // ── 1o recebimento ─────────────────────────────────────────────────
        await using (var scope = provider.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
            db.SetMobileTenantContext(empresaId);
            var useCase = scope.ServiceProvider.GetRequiredService<ProcessarRecebimentoPedidoFornecedorUseCase>();
            await useCase.ExecuteAsync(new ProcessarRecebimentoPedidoFornecedorCommand(
                pedidoId, empresaId, dataRecebimento, new Dictionary<Guid, decimal> { { itemId, 10m } }));
        }

        // ── 2o recebimento (mesma chave) = idempotente ─────────────────────
        await using (var scope = provider.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
            db.SetMobileTenantContext(empresaId);
            var useCase = scope.ServiceProvider.GetRequiredService<ProcessarRecebimentoPedidoFornecedorUseCase>();
            var result = await useCase.ExecuteAsync(new ProcessarRecebimentoPedidoFornecedorCommand(
                pedidoId, empresaId, dataRecebimento, new Dictionary<Guid, decimal> { { itemId, 10m } }));

            // Ja estava recebido — retorna 0 itens processados
            result.ItensProcessados.Should().Be(0);
            result.Mensagem.Should().Contain("já recebido");
        }

        // ── Asserts: estoque NAO dobrou ────────────────────────────────────
        await using (var assert = fixture.CreateDbContext())
        {
            assert.SetMobileTenantContext(empresaId);

            var itensEstoque = await assert.ItensEstoque.ToListAsync();
            itensEstoque.Should().HaveCount(1);
            itensEstoque[0].QuantidadeAtual.Value.Should().Be(10m, "idempotencia deve evitar duplicacao de estoque");

            var movs = await assert.MovimentacoesEstoque.ToListAsync();
            movs.Should().HaveCount(1, "idempotencia deve evitar movimentacao duplicada");
        }
    }

    // #4145: recebimentos e cancelamento do mesmo pedido entram em fila na linha do pedido.
    [SkippableFact]
    public async Task Dois_recebimentos_ao_mesmo_tempo_de_itens_diferentes_mantem_as_duas_quantidades()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        await fixture.ResetDatabaseAsync();
        var (empresaId, produtoId1, produtoId2, pedidoId, itemId1, itemId2) = await SemearPedidoDeDoisItensAsync();
        await using var provider = BuildProductionProvider();
        Task Receber(Guid itemId, decimal quantidade) => NoEscopoAsync(provider, empresaId, sp =>
            sp.GetRequiredService<ProcessarRecebimentoPedidoFornecedorUseCase>().ExecuteAsync(
                new ProcessarRecebimentoPedidoFornecedorCommand(
                    pedidoId, empresaId, null, new Dictionary<Guid, decimal> { { itemId, quantidade } })));

        await ComOPedidoPresoAsync(pedidoId, () => Receber(itemId1, 10m), () => Receber(itemId2, 5m));

        var (status, recebidas, estoque) = await LerAsync(empresaId, pedidoId);
        recebidas.Should().BeEquivalentTo(new Dictionary<Guid, decimal> { { itemId1, 10m }, { itemId2, 5m } });
        status.Should().Be(StatusPedidoFornecedor.Recebido);
        estoque.Should().BeEquivalentTo(new Dictionary<Guid, decimal> { { produtoId1, 10m }, { produtoId2, 5m } });
    }

    [SkippableTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Cancelar_e_receber_ao_mesmo_tempo_so_um_vale(bool comItens)
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        await fixture.ResetDatabaseAsync();
        var (empresaId, _, _, pedidoId, _, _) = await SemearPedidoDeDoisItensAsync();
        if (!comItens)
        {
            await using var db = fixture.CreateDbContext();
            await db.Set<PedidoFornecedorItem>().Where(i => i.PedidoFornecedorId == pedidoId).ExecuteDeleteAsync();
        }
        await using var provider = BuildProductionProvider();
        Task? cancelamento = null, recebimento = null;

        await FluentActions.Invoking(() => ComOPedidoPresoAsync(pedidoId,
            () => cancelamento = NoEscopoAsync(provider, empresaId, async sp =>
            {
                await sp.GetRequiredService<CancelarPedidoFornecedorUseCase>()
                    .ExecuteAsync(new CancelarPedidoFornecedorCommand(pedidoId, empresaId));
                return true;
            }),
            () => recebimento = NoEscopoAsync(provider, empresaId, async sp =>
            {
                // Sem itens, quem recebe é o caminho simples; o completo recusa pedido vazio.
                if (comItens)
                    await sp.GetRequiredService<ReceberPedidoCompletoUseCase>()
                        .ExecuteAsync(new ReceberPedidoCompletoCommand(pedidoId, empresaId, null));
                else
                    await sp.GetRequiredService<ReceberPedidoFornecedorUseCase>()
                        .ExecuteAsync(new ReceberPedidoFornecedorCommand(pedidoId, empresaId, null, null));
                return true;
            })))
            .Should().ThrowAsync<RegraDeDominioVioladaException>("um dos dois tem que ser recusado");

        var (status, _, estoque) = await LerAsync(empresaId, pedidoId);
        if (cancelamento!.IsCompletedSuccessfully)
        {
            recebimento!.Exception!.InnerException!.Message.Should().Be("Pedido cancelado não pode ser recebido.");
            status.Should().Be(StatusPedidoFornecedor.Cancelado);
            estoque.Should().BeEmpty();
        }
        else
        {
            cancelamento.Exception!.InnerException!.Message.Should().Be("Pedido já recebido não pode ser cancelado.");
            recebimento!.IsCompletedSuccessfully.Should().BeTrue();
            status.Should().Be(StatusPedidoFornecedor.Recebido);
            estoque.Should().HaveCount(comItens ? 2 : 0);
        }
    }

    [SkippableTheory]
    [InlineData(10, 5, "Pedido já foi recebido.")]
    [InlineData(3, 0, "*recebimento parcial*")]
    public async Task Receber_pelo_caminho_simples_e_recusado_quando_outro_recebeu_na_frente(
        int quantidade1, int quantidade2, string recusa)
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        await fixture.ResetDatabaseAsync();
        var (empresaId, _, _, pedidoId, itemId1, itemId2) = await SemearPedidoDeDoisItensAsync();
        await using var provider = BuildProductionProvider();

        var simples = await ReceberSimplesAtrasDeAsync(provider, empresaId, pedidoId, "BR2", sp =>
            sp.GetRequiredService<ProcessarRecebimentoPedidoFornecedorUseCase>().ExecuteAsync(
                new ProcessarRecebimentoPedidoFornecedorCommand(pedidoId, empresaId, null,
                    new Dictionary<Guid, decimal> { { itemId1, quantidade1 }, { itemId2, quantidade2 } })));

        await simples.Should().ThrowAsync<RegraDeDominioVioladaException>().WithMessage(recusa);
        var (_, recebidas, estoque) = await LerAsync(empresaId, pedidoId);
        recebidas.Should().BeEquivalentTo(
            new Dictionary<Guid, decimal> { { itemId1, quantidade1 }, { itemId2, quantidade2 } });
        estoque.Values.Sum().Should().Be(quantidade1 + quantidade2, "só o primeiro deu entrada");
        (await RastreioAsync(empresaId, pedidoId)).Should().BeNull("quem foi recusado não grava o rastreio");
    }

    [SkippableFact]
    public async Task Dois_recebimentos_simples_ao_mesmo_tempo_guardam_o_rastreio_de_quem_recebeu()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        await fixture.ResetDatabaseAsync();
        var (empresaId, _, _, pedidoId, _, _) = await SemearPedidoDeDoisItensAsync();
        await using var provider = BuildProductionProvider();

        var segundo = await ReceberSimplesAtrasDeAsync(provider, empresaId, pedidoId, null, sp =>
            sp.GetRequiredService<ReceberPedidoFornecedorUseCase>()
                .ExecuteAsync(new ReceberPedidoFornecedorCommand(pedidoId, empresaId, null, "BR1")));

        await segundo.Should().ThrowAsync<RegraDeDominioVioladaException>().WithMessage("Pedido já foi recebido.");
        (await LerAsync(empresaId, pedidoId)).Estoque.Values.Sum().Should().Be(15m, "o estoque entra uma vez só");
        (await RastreioAsync(empresaId, pedidoId)).Should().Be("BR1");
    }

    /// <summary>O primeiro grava e segura o commit (e a trava) até o caminho simples entrar na fila.</summary>
    private async Task<Func<Task>> ReceberSimplesAtrasDeAsync(
        ServiceProvider provider, Guid empresaId, Guid pedidoId, string? rastreio, Func<IServiceProvider, Task> primeiro)
    {
        var gravou = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var liberarCommit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var naFrente = Task.Run(() => NoEscopoAsync(provider, empresaId, sp =>
            sp.GetRequiredService<IUnitOfWork>().ExecuteInTransactionSemRetryAsync(async _ =>
            {
                await primeiro(sp);
                gravou.SetResult();
                await liberarCommit.Task.WaitAsync(TimeSpan.FromSeconds(30));
                return true;
            })));
        await await Task.WhenAny(gravou.Task, naFrente);
        var simples = Task.Run(() => NoEscopoAsync(provider, empresaId, async sp =>
        {
            await sp.GetRequiredService<ReceberPedidoFornecedorUseCase>()
                .ExecuteAsync(new ReceberPedidoFornecedorCommand(pedidoId, empresaId, null, rastreio));
            return true;
        }));
        bool naFila;
        try { naFila = await EsperamNaFilaAsync(1, simples); }
        finally { liberarCommit.TrySetResult(); }
        await naFrente;
        naFila.Should().BeTrue("o caminho simples leu o pedido em aberto e esperou o primeiro");
        return () => simples;
    }

    private async Task<string?> RastreioAsync(Guid empresaId, Guid pedidoId)
    {
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(empresaId);
        return await db.PedidosFornecedor.Where(p => p.Id == pedidoId).Select(p => p.Tracking).SingleAsync();
    }

    /// <summary>Segura a linha do pedido por outra conexão até as duas operações entrarem na fila.</summary>
    private async Task ComOPedidoPresoAsync(Guid pedidoId, Func<Task> primeira, Func<Task> segunda)
    {
        await using var dono = fixture.CreateDbContext();
        await using var trava = await dono.Database.BeginTransactionAsync();
        await dono.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT 1 FROM pedidos_fornecedor WHERE \"Id\" = {pedidoId} FOR UPDATE");
        var operacoes = new[] { Task.Run(primeira), Task.Run(segunda) };
        bool naFila;
        try { naFila = await EsperamNaFilaAsync(2, operacoes); }
        finally { await trava.RollbackAsync(); }
        await Task.WhenAll(operacoes).ContinueWith(_ => { });
        naFila.Should().BeTrue("as duas operações esperaram a linha do pedido");
        await Task.WhenAll(operacoes);
    }

    private async Task<bool> EsperamNaFilaAsync(int quantas, params Task[] vigiadas)
    {
        await using var db = fixture.CreateDbContext();
        var limite = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < limite)
        {
            var esperando = await db.Database.SqlQuery<int>($@"SELECT count(*)::int AS ""Value"" FROM pg_stat_activity
                WHERE datname = current_database() AND wait_event_type = 'Lock'").SingleAsync();
            if (esperando >= quantas) return true;
            if (vigiadas.Any(t => t.IsCompleted)) return false;
            await Task.Delay(50); // respiro da sonda, não é a sincronização
        }
        return false;
    }

    private async Task<(StatusPedidoFornecedor Status, Dictionary<Guid, decimal> Recebidas, Dictionary<Guid, decimal> Estoque)>
        LerAsync(Guid empresaId, Guid pedidoId)
    {
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(empresaId);
        var pedido = await db.PedidosFornecedor.Include(p => p.Itens).SingleAsync(p => p.Id == pedidoId);
        var estoque = await db.ItensEstoque.ToListAsync();
        return (pedido.Status, pedido.Itens.ToDictionary(i => i.Id, i => i.QuantidadeRecebida),
            estoque.GroupBy(i => i.ProdutoId).ToDictionary(g => g.Key, g => g.Sum(i => i.QuantidadeAtual!.Value)));
    }

    private static async Task<T> NoEscopoAsync<T>(ServiceProvider provider, Guid empresaId, Func<IServiceProvider, Task<T>> acao)
    {
        await using var scope = provider.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<EasyStockDbContext>().SetMobileTenantContext(empresaId);
        return await acao(scope.ServiceProvider);
    }

    private async Task<(Guid EmpresaId, Guid ProdutoId1, Guid ProdutoId2, Guid PedidoId, Guid ItemId1, Guid ItemId2)>
        SemearPedidoDeDoisItensAsync()
    {
        var empresaId = Guid.NewGuid();
        var lojaId = Guid.NewGuid();
        var categoriaId = Guid.NewGuid();
        var produtoId1 = Guid.NewGuid();
        var produtoId2 = Guid.NewGuid();
        var fornecedorId = Guid.NewGuid();
        var pedidoId = Guid.NewGuid();
        var itemId1 = Guid.NewGuid();
        var itemId2 = Guid.NewGuid();
        var dataPedido = new DateTime(2026, 8, 1, 10, 0, 0, DateTimeKind.Utc);

        await using (var seed = fixture.CreateDbContext())
        {
            seed.Set<Empresa>().Add(new Empresa
            {
                Id = empresaId, Nome = "Empresa E2E",
                Documento = $"{Random.Shared.Next(100000, 999999)}",
                CriadoEm = DateTime.UtcNow, AlteradoEm = DateTime.UtcNow
            });
            seed.Set<Loja>().Add(new Loja
            {
                Id = lojaId, EmpresaId = empresaId, Nome = "Loja E2E", Ativa = true,
                CriadoEm = DateTime.UtcNow, AlteradoEm = DateTime.UtcNow
            });
            seed.Set<Categoria>().Add(new Categoria
            {
                Id = categoriaId, EmpresaId = empresaId, Nome = "Geral",
                CriadoEm = DateTime.UtcNow, AlteradoEm = DateTime.UtcNow
            });
            seed.Set<Produto>().AddRange(
                new Produto
                {
                    Id = produtoId1, EmpresaId = empresaId, CategoriaId = categoriaId,
                    Nome = "Produto A", Tipo = TipoProduto.Fisico, Status = StatusProduto.Ativo,
                    PrecoReferencia = Dinheiro.FromDecimal(100m),
                    CriadoEm = DateTime.UtcNow, AlteradoEm = DateTime.UtcNow
                },
                new Produto
                {
                    Id = produtoId2, EmpresaId = empresaId, CategoriaId = categoriaId,
                    Nome = "Produto B", Tipo = TipoProduto.Fisico, Status = StatusProduto.Ativo,
                    PrecoReferencia = Dinheiro.FromDecimal(200m),
                    CriadoEm = DateTime.UtcNow, AlteradoEm = DateTime.UtcNow
                });
            seed.Set<Fornecedor>().Add(new Fornecedor
            {
                Id = fornecedorId, EmpresaId = empresaId, Nome = "Fornecedor E2E",
                CriadoEm = DateTime.UtcNow, AlteradoEm = DateTime.UtcNow
            });

            // Pedido de compra com 2 itens (10 unidades do produto A a R$50, 5 unidades do produto B a R$80)
            seed.Set<PedidoFornecedor>().Add(new PedidoFornecedor
            {
                Id = pedidoId, EmpresaId = empresaId, FornecedorId = fornecedorId,
                LojaId = lojaId, DataPedido = dataPedido, Status = StatusPedidoFornecedor.Aberto,
                ValorEstimado = 900m, CriadoEm = dataPedido, AlteradoEm = dataPedido,
                Itens =
                {
                    new PedidoFornecedorItem
                    {
                        Id = itemId1, PedidoFornecedorId = pedidoId, ProdutoId = produtoId1,
                        Nome = "Produto A", Quantidade = 10, QuantidadeRecebida = 0,
                        CustoUnitario = 50m, CriadoEm = dataPedido
                    },
                    new PedidoFornecedorItem
                    {
                        Id = itemId2, PedidoFornecedorId = pedidoId, ProdutoId = produtoId2,
                        Nome = "Produto B", Quantidade = 5, QuantidadeRecebida = 0,
                        CustoUnitario = 80m, CriadoEm = dataPedido
                    }
                }
            });

            await seed.SaveChangesAsync();
        }

        return (empresaId, produtoId1, produtoId2, pedidoId, itemId1, itemId2);
    }

    private ServiceProvider BuildProductionProvider()
    {
        var config = new ConfigurationBuilder().Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(config);
        services.AddLogging();
        services.AddMemoryCache();
        services.AddHttpContextAccessor();
        services.AddSingleton(Substitute.For<ICurrentUserAccessor>());
        services.AddSingleton(Substitute.For<EasyStock.Application.Ports.Output.ICacheService>());
        services.AddEasyStockPostgreInfrastructure(fixture.ConnectionString, config);
        services.AddEasyStockApplication();
        return services.BuildServiceProvider();
    }
}
