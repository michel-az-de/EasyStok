using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using EasyStock.Api.Mobile.DTOs;
using EasyStock.Application.Common;
using EasyStock.Application.UseCases.Caixa;
using EasyStock.Application.UseCases.FecharCaixa;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Mobile;
using EasyStock.Infra.Postgre.Data;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace EasyStock.Api.IntegrationTests.Mobile;

/// <summary>
/// #2765: a exclusão de lançamento no aparelho estorna o movimento pelo caso de uso do Caixa, que toma a trava do
/// caixa, a mesma do fechamento (#2613), e só depois lê a guarda de dia fechado (#2736). Os testes do aparelho com
/// InMemory dispensam a trava (<c>DispatcherDeTeste</c>); aqui ela roda no Postgres real, pelo /api/mobile/sync.
/// Sem a trava, o estorno que passou pela guarda antes do retrato era gravado depois dele, num dia já fechado.
/// #4149: a edição do lançamento e a entrega do pedido gravavam sem ela; agora o envio que mexe no caixa espera no começo.
/// </summary>
[Collection("MobileE2E")]
public sealed class SyncEstornoTravaE2ETests(MobileE2EFixture fixture)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [SkippableTheory]
    [InlineData(true)]
    [InlineData(false)] // #2629: o fechamento da empresa (loja nula) retrata também o lançamento da loja.
    public async Task ExclusaoNoAparelho_DuranteOFechamento_EsperaATravaERecusaODiaFechado(bool fechamentoDaLoja)
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresaId, lojaId) = await fixture.SeedEmpresaELojaAsync();
        var credencial = await fixture.SeedMobileDeviceAsync(empresaId, lojaId);
        using var aparelho = fixture.CreateMobileClient(credencial.ApiKey);
        var (lancamento, movimentoId, dia) = await LancarNoAparelhoAsync(aparelho, credencial.DeviceId);
        var exclusao = Mutacao(credencial.DeviceId, "cashEntry.delete", new { id = lancamento });

        var (resultado, _, esperouATrava) = await EnviarDuranteOFechamentoAsync(
            aparelho, empresaId, fechamentoDaLoja ? lojaId : null, dia, exclusao);

        await using var conferir = NovoContexto();
        (await conferir.Set<MovimentoCaixa>().IgnoreQueryFilters().AsNoTracking().SingleAsync(m => m.Id == movimentoId))
            .EstornadoEm.Should().BeNull("o estorno do aparelho não pode entrar num dia que o fechamento já retratou");
        (await conferir.Set<CashEntry>().IgnoreQueryFilters().AsNoTracking().SingleAsync(c => c.Id == lancamento))
            .DeletedAt.Should().BeNull("a exclusão recusada não some com o lançamento do aparelho");
        resultado.Rejected.Should().ContainSingle(r => r.MutationId == exclusao.Id, "a guarda de dia fechado é lida atrás da trava")
            .Which.Reason.Should().Contain("já foi fechado: a exclusão do lançamento 'Gás' não foi aplicada");
        resultado.AcceptedIds.Should().NotContain(exclusao.Id);
        esperouATrava.Should().BeTrue("o estorno do aparelho espera quem segura o caixa, como o lançamento manual");
    }

    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)] // cadastro no mesmo envio: a trava dele (#2343) e a do caixa ficam na mesma transação
    public async Task EdicaoNoAparelho_DuranteOFechamento_EsperaATravaERecusaODiaFechado(bool comCadastro)
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresaId, lojaId) = await fixture.SeedEmpresaELojaAsync();
        var credencial = await fixture.SeedMobileDeviceAsync(empresaId, lojaId);
        using var aparelho = fixture.CreateMobileClient(credencial.ApiKey);
        var (lancamento, movimentoId, dia) = await LancarNoAparelhoAsync(aparelho, credencial.DeviceId);
        var edicao = Mutacao(credencial.DeviceId, "cashEntry.upsert", new
        {
            id = lancamento, type = "expense", amount = 99m, description = "Gás", metodo = "pix", createdAt = Ms(DateTime.UtcNow),
        });
        var cadastro = Produto(credencial.DeviceId, NovoId("p"));

        var (resultado, _, esperouATrava) = await EnviarDuranteOFechamentoAsync(
            aparelho, empresaId, null, dia, comCadastro ? [cadastro, edicao] : [edicao]);

        await using var conferir = NovoContexto();
        (await conferir.Set<MovimentoCaixa>().IgnoreQueryFilters().AsNoTracking().SingleAsync(m => m.Id == movimentoId))
            .Valor.Should().Be(15m, "a edição do aparelho não muda o movimento de um dia que o fechamento já retratou");
        (await conferir.Set<CashEntry>().IgnoreQueryFilters().AsNoTracking().SingleAsync(c => c.Id == lancamento))
            .Amount.Should().Be(15m, "a edição recusada não fica no lançamento do aparelho");
        resultado.Rejected.Should().ContainSingle(r => r.MutationId == edicao.Id)
            .Which.Reason.Should().Contain("já foi fechado: a alteração do lançamento 'Gás' não foi aplicada");
        resultado.AcceptedIds.Should().BeEquivalentTo(comCadastro ? new[] { cadastro.Id } : [], "só a edição é recusada");
        esperouATrava.Should().BeTrue("a edição do aparelho espera quem segura o caixa");
    }

    /// <summary>A Venda da entrega nasce no envio, com a hora do aparelho: sem a trava ela ficava num dia já retratado sem ela.</summary>
    [SkippableFact]
    public async Task EntregaNoAparelho_DuranteOFechamento_VendaERecebimentoEntramDepoisDoRetrato()
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresaId, lojaId) = await fixture.SeedEmpresaELojaAsync();
        var credencial = await fixture.SeedMobileDeviceAsync(empresaId, lojaId);
        using var aparelho = fixture.CreateMobileClient(credencial.ApiKey);
        var (produto, pedido) = (NovoId("p"), NovoId("o"));
        await EnviarAsync(aparelho, Produto(credencial.DeviceId, produto), Pedido(credencial.DeviceId, pedido, produto, "aguardando"));

        var (resultado, fechadoEm, esperouATrava) = await EnviarDuranteOFechamentoAsync(
            aparelho, empresaId, null, HorarioBrasil.Hoje(), Pedido(credencial.DeviceId, pedido, produto, "entregue"));

        resultado.Rejected.Should().BeNullOrEmpty();
        await using var conferir = NovoContexto();
        var venda = await conferir.Set<Venda>().IgnoreQueryFilters().AsNoTracking().SingleAsync(v => v.EmpresaId == empresaId);
        venda.DataVenda.Should().BeOnOrAfter(fechadoEm, "o retrato do dia foi gravado sem esta Venda");
        var noErp = await conferir.Set<Pedido>().IgnoreQueryFilters().AsNoTracking().Include(p => p.Pagamentos).SingleAsync(p => p.MobileOrderId == pedido);
        noErp.VendaId.Should().Be(venda.Id);
        noErp.Pagamentos.Should().ContainSingle().Which.PagoEm.Should().Be(venda.DataVenda, "a Venda soma no lugar do recebimento, no mesmo dia");
        esperouATrava.Should().BeTrue("a entrega no aparelho espera quem segura o caixa");
    }

    /// <summary>
    /// O fechamento que entra na fila atrás do envio passa na frente do vínculo. Com a Venda ainda solta do pedido, ele
    /// somava de novo o que o pedido já tinha recebido, e o retrato ficava errado para sempre.
    /// </summary>
    [SkippableTheory]
    [InlineData(30, 0, 30)]  // quitado hoje: a Venda entra no lugar do recebimento
    [InlineData(10, 1, 20)] // sinal de ontem: hoje entra só o restante
    public async Task FechamentoNaFilaAtrasDaEntrega_SomaOPedidoUmaVezSo(int recebido, int diasAtras, int retratado)
    {
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresaId, lojaId) = await fixture.SeedEmpresaELojaAsync();
        var credencial = await fixture.SeedMobileDeviceAsync(empresaId, lojaId);
        using var aparelho = fixture.CreateMobileClient(credencial.ApiKey);
        var (produto, pedido) = (NovoId("p"), NovoId("o"));
        await EnviarAsync(aparelho, Produto(credencial.DeviceId, produto), Pedido(credencial.DeviceId, pedido, produto, "aguardando"));
        await using (var db = NovoContexto())
        {
            var agora = DateTime.UtcNow;
            var pedidoId = await db.Set<Pedido>().IgnoreQueryFilters().Where(p => p.MobileOrderId == pedido).Select(p => p.Id).SingleAsync();
            db.Add(new PedidoPagamento
            {
                Id = Guid.NewGuid(), PedidoId = pedidoId, Metodo = "dinheiro", Valor = recebido, PagoEm = agora.AddDays(-diasAtras),
            });
            db.Add(MovimentoCaixa.Criar(empresaId, "abertura", 0m, agora));
            await db.SaveChangesAsync();
        }

        Task<SyncPushResponse> envio;
        Task<FechamentoCaixaResult> fechamento;
        await using (var segura = NovoContexto())
        await using (var tx = await segura.Database.BeginTransactionAsync())
        {
            await TravarAsync(segura, empresaId, null);
            envio = Task.Run(() => EnviarAsync(aparelho, Pedido(credencial.DeviceId, pedido, produto, "entregue")));
            (await AlguemEsperaATravaAsync(envio, empresaId)).Should().BeTrue();
            fechamento = Task.Run(() => FecharAsync(empresaId));
            (await AlguemEsperaATravaAsync(fechamento, empresaId, quantos: 2)).Should().BeTrue();
            await tx.CommitAsync();
        }

        var retrato = await fechamento;
        (await envio).Rejected.Should().BeNullOrEmpty();
        (retrato.TotalVendas + retrato.TotalPagamentosPedidos).Should().Be(retratado);
    }

    [SkippableFact]
    public async Task ExclusaoNoAparelho_ComOCaixaAberto_EstornaComATravaNoPostgres()
    {
        // Controle: a trava exige transação real; sem fechamento em curso, a exclusão estorna normalmente.
        Skip.If(!fixture.IsAvailable, "Docker/PostgreSQL unavailable");
        var (empresaId, lojaId) = await fixture.SeedEmpresaELojaAsync();
        var credencial = await fixture.SeedMobileDeviceAsync(empresaId, lojaId);
        using var aparelho = fixture.CreateMobileClient(credencial.ApiKey);
        var (lancamento, movimentoId, _) = await LancarNoAparelhoAsync(aparelho, credencial.DeviceId);

        var exclusao = Mutacao(credencial.DeviceId, "cashEntry.delete", new { id = lancamento });
        var resultado = await EnviarAsync(aparelho, exclusao);

        resultado.Rejected.Should().BeNullOrEmpty();
        resultado.AcceptedIds.Should().Contain(exclusao.Id);
        await using var conferir = NovoContexto();
        (await conferir.Set<MovimentoCaixa>().IgnoreQueryFilters().AsNoTracking().SingleAsync(m => m.Id == movimentoId))
            .EstornadoEm.Should().NotBeNull();
        (await conferir.Set<CashEntry>().IgnoreQueryFilters().AsNoTracking().SingleAsync(c => c.Id == lancamento))
            .DeletedAt.Should().NotBeNull();
    }

    // ---------- apoio ----------

    /// <summary>Outra conexão faz o papel do fechamento em curso: segura a trava do caixa e grava o retrato do dia.</summary>
    private async Task<(SyncPushResponse Resultado, DateTime FechadoEm, bool EsperouATrava)> EnviarDuranteOFechamentoAsync(
        HttpClient aparelho, Guid empresaId, Guid? lojaDoFechamento, DateOnly dia, params MutationDto[] mutacoes)
    {
        await using var fechamento = NovoContexto();
        await using var tx = await fechamento.Database.BeginTransactionAsync();
        await TravarAsync(fechamento, empresaId, null);
        if (lojaDoFechamento is not null) await TravarAsync(fechamento, empresaId, lojaDoFechamento);

        var envio = Task.Run(() => EnviarAsync(aparelho, mutacoes));
        var esperouATrava = await AlguemEsperaATravaAsync(envio, empresaId);

        var retrato = FechamentoCaixa.Criar(empresaId, dia, 100m, 0m, 0m, 0m, 0m, lojaDoFechamento);
        fechamento.FechamentosCaixa.Add(retrato);
        await fechamento.SaveChangesAsync();
        await tx.CommitAsync();
        return (await envio, retrato.FechadoEm, esperouATrava);
    }

    private async Task<FechamentoCaixaResult> FecharAsync(Guid empresaId)
    {
        await using var escopo = fixture.Factory!.Services.CreateAsyncScope();
        escopo.ServiceProvider.GetRequiredService<EasyStockDbContext>().SetMobileTenantContext(empresaId);
        return await escopo.ServiceProvider.GetRequiredService<FecharCaixaUseCase>().ExecuteAsync(new FecharCaixaCommand(empresaId));
    }

    private static async Task<SyncPushResponse> EnviarAsync(HttpClient aparelho, params MutationDto[] mutacoes)
    {
        using var resposta = await aparelho.PostAsJsonAsync("/api/mobile/sync", new SyncPushRequest(mutacoes[0].DeviceId, [.. mutacoes], "Thati"), Json);
        resposta.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await resposta.Content.ReadFromJsonAsync<SyncPushResponse>(Json))!;
    }

    private static MutationDto Produto(string deviceId, string id) => Mutacao(deviceId, "product.upsert", new
    {
        id, name = "Talharim " + id, category = "massa", unit = "300g", price = 30m, stock = 0, custom = true,
    });

    private static MutationDto Pedido(string deviceId, string id, string produto, string status) => Mutacao(deviceId, "order.upsert", new
    {
        id, clientId = (string?)null, clientSnapshot = new { name = "Thatiane", @ref = (string?)null },
        items = new[] { new { productId = produto, name = "Talharim", emoji = (string?)null, unit = "300g", qty = 1, unitPrice = 30m } },
        notes = (string?)null, total = 30m, status, createdAt = Ms(DateTime.UtcNow), updatedAt = Ms(DateTime.UtcNow), metodo = "dinheiro",
    });

    private static string NovoId(string prefixo) => $"{prefixo}-{Guid.NewGuid():N}"[..24];

    /// <summary>O aparelho lança a saída; o vínculo cria o MovimentoCaixa "mobile:&lt;id&gt;" dentro do push.</summary>
    private async Task<(string Lancamento, Guid MovimentoId, DateOnly Dia)> LancarNoAparelhoAsync(HttpClient aparelho, string deviceId)
    {
        var lancamento = "ce-" + Guid.NewGuid().ToString("N")[..20];
        await EnviarAsync(aparelho, Mutacao(deviceId, "cashEntry.upsert", new
        {
            id = lancamento, type = "expense", amount = 15m, description = "Gás", metodo = "pix", createdAt = Ms(DateTime.UtcNow),
        }));
        await using var db = NovoContexto();
        var movimento = await db.Set<MovimentoCaixa>().IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(m => m.Referencia == "mobile:" + lancamento);
        // O dia do retrato sai do próprio movimento: a prova não depende da hora em que roda (#2770).
        return (lancamento, movimento.Id, HorarioBrasil.DataOperacional(movimento.DataMovimento));
    }

    private static MutationDto Mutacao(string deviceId, string tipo, object payload) =>
        new("mut_" + Guid.NewGuid(), deviceId, tipo, JsonSerializer.SerializeToElement(payload, Json), Ms(DateTime.UtcNow));

    /// <summary>Contexto próprio, sem a estratégia de retry da API, que recusa transação aberta pelo chamador.</summary>
    private EasyStockDbContext NovoContexto()
    {
        var conexao = fixture.Factory!.Services.GetRequiredService<IConfiguration>().GetConnectionString("DefaultConnection");
        var db = new EasyStockDbContext(new DbContextOptionsBuilder<EasyStockDbContext>().UseNpgsql(conexao)
            .AddInterceptors(new EasyStock.Infra.Postgre.Data.Interceptors.SetTenantOnConnectionInterceptor()).Options);
        db.UseRowLevelSecurityBypass(); // a API roda sem BYPASSRLS (#2180); o teste confere entre empresas
        return db;
    }

    private static Task TravarAsync(EasyStockDbContext db, Guid empresaId, Guid? lojaId)
    {
        var chave = $"caixa-saida:{empresaId:N}:{lojaId:N}";
        return db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtext({chave}))");
    }

    // Determinístico, sem cronômetro: o envio terminou sem esperar (sem trava) ou outras conexões ficaram na fila da
    // trava deste caixa. pg_locks guarda a chave de 64 bits partida em classid (alta) e objid (baixa).
    private async Task<bool> AlguemEsperaATravaAsync(Task envio, Guid empresaId, int quantos = 1)
    {
        var chave = $"caixa-saida:{empresaId:N}:";
        await using var db = NovoContexto();
        var limite = DateTime.UtcNow.AddSeconds(30);
        while (!envio.IsCompleted && DateTime.UtcNow < limite)
        {
            var esperando = await db.Database.SqlQuery<int>($@"SELECT count(*)::int AS ""Value"" FROM pg_locks
                WHERE locktype = 'advisory' AND NOT granted
                  AND objid::bigint = (hashtext({chave})::bigint & 4294967295)").SingleAsync();
            if (esperando >= quantos) return true;
            await Task.Delay(50);
        }
        return false;
    }

    private static long Ms(DateTime utc) => new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToUnixTimeMilliseconds();
}
