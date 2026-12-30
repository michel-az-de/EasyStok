using EasyStock.Application.Common;
using EasyStock.Application.DependencyInjection;
using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Notifications;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.UseCases.Common;
using EasyStock.Application.UseCases.Financeiro.Pagamentos;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Financeiro;
using EasyStock.Domain.Enums.Financeiro;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Infra.Postgre.DependencyInjection;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace EasyStock.Infra.Postgre.IntegrationTests.Workflows;

/// <summary>
/// #2763: duas baixas da mesma parcela ao mesmo tempo. A segunda lê a parcela ainda em aberto, antes da trava do
/// Caixa, e só grava depois do commit da primeira. O token de concorrência da parcela (xmin) tem de barrar a segunda:
/// um só pagamento, um só movimento no Caixa e um só evento.
/// </summary>
[Collection("PostgreSqlTestCollection")]
public sealed class BaixasSimultaneasParcelaIntegrationTests(PostgreSqlDatabaseFixture fixture)
{
    [SkippableTheory]
    [InlineData(TipoLadoFinanceiro.Pagar)]
    [InlineData(TipoLadoFinanceiro.Receber)]
    public async Task Segunda_baixa_simultanea_da_mesma_parcela_nao_duplica(TipoLadoFinanceiro lado)
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var (empresaId, contaId, parcelaId) = await SemearAsync(lado);
        await using var provider = BuildProductionProvider();

        var vencedorGravou = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var liberarCommit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task Baixar(bool vencedor)
        {
            await using var scope = provider.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<EasyStockDbContext>().SetMobileTenantContext(empresaId);
            Task Executar() => lado == TipoLadoFinanceiro.Pagar
                ? scope.ServiceProvider.GetRequiredService<RegistrarPagamentoParcelaPagarUseCase>()
                    .ExecuteAsync(new RegistrarPagamentoParcelaPagarCommand(empresaId, parcelaId, 100m, "pix"))
                : scope.ServiceProvider.GetRequiredService<RegistrarPagamentoParcelaReceberUseCase>()
                    .ExecuteAsync(new RegistrarPagamentoParcelaReceberCommand(empresaId, parcelaId, 100m, "pix"));
            if (!vencedor)
            {
                await Executar();
                return;
            }
            // O vencedor grava dentro de uma transação externa e segura o commit (e a trava) até o concorrente esperar.
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().ExecuteInTransactionSemRetryAsync(async _ =>
            {
                await Executar();
                vencedorGravou.SetResult();
                await liberarCommit.Task.WaitAsync(TimeSpan.FromSeconds(30));
                return true;
            });
        }

        var vencedor = Baixar(vencedor: true);
        await vencedorGravou.Task.WaitAsync(TimeSpan.FromSeconds(30));
        var concorrente = Task.Run(() => Baixar(vencedor: false));
        bool concorrenteNaFila;
        try { concorrenteNaFila = await TravaDoCaixaTeste.EsperamATravaAsync(fixture, empresaId, 1, concorrente); }
        finally { liberarCommit.TrySetResult(); }

        concorrenteNaFila.Should().BeTrue("a segunda baixa leu a parcela em aberto e esperou a trava do Caixa");
        await vencedor;
        // #3759: a segunda baixa relê a parcela atrás da trava do Caixa e recusa com "conta paga" (400), nos dois lados.
        // O token de concorrência segue de reserva: Token_de_concorrencia_barra_gravacao_com_leitura_velha.
        (await FluentActions.Invoking(() => concorrente).Should().ThrowAsync<UseCaseValidationException>())
            .Which.Message.Should().Contain("Paga");

        await using var conferir = fixture.CreateDbContext();
        conferir.SetMobileTenantContext(empresaId);
        var pagamentos = await conferir.PagamentosParcela.AsNoTracking()
            .Where(p => lado == TipoLadoFinanceiro.Pagar ? p.ParcelaPagarId == parcelaId : p.ParcelaReceberId == parcelaId)
            .ToListAsync();
        pagamentos.Should().ContainSingle(p => p.Status == StatusPagamentoParcela.Confirmado)
            .Which.Valor.Should().Be(100m);
        pagamentos.Should().HaveCount(1);
        if (lado == TipoLadoFinanceiro.Pagar)
        {
            var parcela = await conferir.ParcelasPagar.AsNoTracking().SingleAsync(p => p.Id == parcelaId);
            (parcela.ValorPago, parcela.Status).Should().Be((100m, StatusParcela.Paga));
        }
        else
        {
            var parcela = await conferir.ParcelasReceber.AsNoTracking().SingleAsync(p => p.Id == parcelaId);
            (parcela.ValorPago, parcela.Status).Should().Be((100m, StatusParcela.Paga));
        }
        var tipoMov = lado == TipoLadoFinanceiro.Pagar ? "saida" : "entrada";
        (await conferir.MovimentosCaixa.AsNoTracking().CountAsync(m => m.EmpresaId == empresaId && m.Tipo == tipoMov))
            .Should().Be(1, "o Caixa recebe um só movimento da parcela");
        (await conferir.ContasFinanceirasEventos.AsNoTracking().CountAsync(e =>
                (e.ContaPagarId == contaId || e.ContaReceberId == contaId)
                && e.TipoEvento == TipoEventoContaFinanceira.PagamentoConfirmado))
            .Should().Be(1);
    }

    /// <summary>Reserva da releitura: gravação feita com a parcela lida antes do commit do outro é barrada pelo xmin.</summary>
    [SkippableTheory]
    [InlineData(TipoLadoFinanceiro.Pagar)]
    [InlineData(TipoLadoFinanceiro.Receber)]
    public async Task Token_de_concorrencia_barra_gravacao_com_leitura_velha(TipoLadoFinanceiro lado)
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var (empresaId, _, parcelaId) = await SemearAsync(lado);
        await using var velho = fixture.CreateDbContext();
        velho.SetMobileTenantContext(empresaId);
        await using var outro = fixture.CreateDbContext();
        outro.SetMobileTenantContext(empresaId);
        if (lado == TipoLadoFinanceiro.Pagar)
        {
            var lida = await velho.ParcelasPagar.SingleAsync(p => p.Id == parcelaId);
            (await outro.ParcelasPagar.SingleAsync(p => p.Id == parcelaId)).ValorPago = 100m;
            await outro.SaveChangesAsync();
            lida.ValorPago = 100m;
        }
        else
        {
            var lida = await velho.ParcelasReceber.SingleAsync(p => p.Id == parcelaId);
            (await outro.ParcelasReceber.SingleAsync(p => p.Id == parcelaId)).ValorPago = 100m;
            await outro.SaveChangesAsync();
            lida.ValorPago = 100m;
        }

        await FluentActions.Invoking(() => velho.SaveChangesAsync()).Should().ThrowAsync<DbUpdateConcurrencyException>();
    }

    /// <summary>
    /// #378: o estorno espera o fechamento em curso. Sem a trava ele marcava o movimento como estornado depois de o
    /// retrato do dia já o ter somado, e o total fechado deixava de bater com os lançamentos.
    /// </summary>
    [SkippableTheory]
    [InlineData(TipoLadoFinanceiro.Pagar)]
    [InlineData(TipoLadoFinanceiro.Receber)]
    public async Task Estorno_que_esperou_o_fechamento_nao_toca_o_movimento_retratado(TipoLadoFinanceiro lado)
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var (empresaId, _, parcelaId) = await SemearAsync(lado);
        await using var provider = BuildProductionProvider();
        var pagamentoId = await NoEscopoAsync(provider, empresaId, sp => BaixarAsync(sp, lado, empresaId, parcelaId, 100m));

        await using var fechamento = fixture.CreateDbContext();
        fechamento.SetMobileTenantContext(empresaId);
        await using var tx = await fechamento.Database.BeginTransactionAsync();
        await TravaDoCaixaTeste.TomarComoOFechamentoAsync(fechamento, empresaId, null);
        var estorno = Task.Run(() => NoEscopoAsync(provider, empresaId,
            sp => EstornarAsync(sp, lado, empresaId, parcelaId, pagamentoId)));
        var estornoNaFila = await TravaDoCaixaTeste.EsperamATravaAsync(fixture, empresaId, 1, estorno);
        fechamento.FechamentosCaixa.Add(FechamentoCaixa.Criar(empresaId, HorarioBrasil.Hoje(), 100m, 0m, 0m, 0m, 0m));
        await fechamento.SaveChangesAsync();
        await tx.CommitAsync();

        (await estorno).Should().BeTrue();
        estornoNaFila.Should().BeTrue("o estorno só decide sobre o movimento depois do retrato do dia");
        await using var conferir = fixture.CreateDbContext();
        conferir.SetMobileTenantContext(empresaId);
        var pagamento = await conferir.PagamentosParcela.AsNoTracking().SingleAsync(p => p.Id == pagamentoId);
        pagamento.Status.Should().Be(StatusPagamentoParcela.Estornado, "a reversão fica no razão");
        (await conferir.MovimentosCaixa.AsNoTracking().SingleAsync(m => m.Id == pagamento.MovimentoCaixaId))
            .EstornadoEm.Should().BeNull("o fechamento já somou este movimento");
    }

    /// <summary>#378: a baixa que esperou um estorno relê os pagamentos: o estornado não entra mais na soma da parcela.</summary>
    [SkippableTheory]
    [InlineData(TipoLadoFinanceiro.Pagar)]
    [InlineData(TipoLadoFinanceiro.Receber)]
    public async Task Baixa_que_esperou_um_estorno_nao_soma_o_pagamento_estornado(TipoLadoFinanceiro lado)
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var (empresaId, _, parcelaId) = await SemearAsync(lado);
        await using var provider = BuildProductionProvider();
        var pagamentoId = await NoEscopoAsync(provider, empresaId, sp => BaixarAsync(sp, lado, empresaId, parcelaId, 60m));

        await BaixarDepoisDeEsperarAsync(provider, lado, empresaId, parcelaId, 40m,
            sp => EstornarAsync(sp, lado, empresaId, parcelaId, pagamentoId));

        (await ParcelaAsync(lado, empresaId, parcelaId)).Should().Be((40m, StatusParcela.ParcialmentePaga));
    }

    /// <summary>#378: a baixa parcial que esperou outra soma as duas. Relida pela metade, a parcela ficava só com o valor da segunda.</summary>
    [SkippableTheory]
    [InlineData(TipoLadoFinanceiro.Pagar)]
    [InlineData(TipoLadoFinanceiro.Receber)]
    public async Task Baixa_parcial_que_esperou_outra_soma_as_duas(TipoLadoFinanceiro lado)
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var (empresaId, _, parcelaId) = await SemearAsync(lado);
        await using var provider = BuildProductionProvider();

        await BaixarDepoisDeEsperarAsync(provider, lado, empresaId, parcelaId, 30m,
            sp => BaixarAsync(sp, lado, empresaId, parcelaId, 60m));

        (await ParcelaAsync(lado, empresaId, parcelaId)).Should().Be((90m, StatusParcela.ParcialmentePaga));
    }

    /// <summary>
    /// #917 (http-1): a mesma referência enviada de novo enquanto a primeira grava devolve aquela baixa. Antes a repetição
    /// só era procurada antes da trava, e a que esperava virava erro de índice único.
    /// </summary>
    [SkippableTheory]
    [InlineData(TipoLadoFinanceiro.Pagar)]
    [InlineData(TipoLadoFinanceiro.Receber)]
    public async Task Baixa_repetida_que_esperou_a_primeira_devolve_a_mesma(TipoLadoFinanceiro lado)
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var (empresaId, _, parcelaId) = await SemearAsync(lado);
        await using var provider = BuildProductionProvider();
        var referencia = Guid.NewGuid().ToString();
        var primeira = Guid.Empty;

        var repetida = await BaixarDepoisDeEsperarAsync(provider, lado, empresaId, parcelaId, 50m,
            async sp => primeira = await BaixarAsync(sp, lado, empresaId, parcelaId, 50m, referencia), referencia);

        repetida.Should().Be(primeira);
        (await ParcelaAsync(lado, empresaId, parcelaId)).Should().Be((50m, StatusParcela.ParcialmentePaga));
        await using var conferir = fixture.CreateDbContext();
        conferir.SetMobileTenantContext(empresaId);
        (await conferir.MovimentosCaixa.CountAsync(m => m.EmpresaId == empresaId && m.Tipo != "abertura"))
            .Should().Be(1, "a repetição não lança de novo no Caixa");
    }

    // O primeiro grava e segura o commit (e a trava do Caixa) até a baixa, que já leu a parcela, entrar na fila.
    private async Task<Guid> BaixarDepoisDeEsperarAsync<T>(ServiceProvider provider, TipoLadoFinanceiro lado, Guid empresaId,
        Guid parcelaId, decimal valor, Func<IServiceProvider, Task<T>> primeiro, string? referencia = null)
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
        var baixa = Task.Run(() => NoEscopoAsync(provider, empresaId, sp => BaixarAsync(sp, lado, empresaId, parcelaId, valor, referencia)));
        bool baixaNaFila;
        try { baixaNaFila = await TravaDoCaixaTeste.EsperamATravaAsync(fixture, empresaId, 1, baixa); }
        finally { liberarCommit.TrySetResult(); }
        await naFrente;
        var pagamentoId = await baixa;
        baixaNaFila.Should().BeTrue("a baixa leu a parcela antes do commit do primeiro e esperou a trava do Caixa");
        return pagamentoId;
    }

    private async Task<(decimal ValorPago, StatusParcela Status)> ParcelaAsync(TipoLadoFinanceiro lado, Guid empresaId, Guid parcelaId)
    {
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(empresaId);
        if (lado == TipoLadoFinanceiro.Pagar)
        {
            var pagar = await db.ParcelasPagar.AsNoTracking().SingleAsync(p => p.Id == parcelaId);
            return (pagar.ValorPago, pagar.Status);
        }
        var receber = await db.ParcelasReceber.AsNoTracking().SingleAsync(p => p.Id == parcelaId);
        return (receber.ValorPago, receber.Status);
    }

    private static async Task<T> NoEscopoAsync<T>(ServiceProvider provider, Guid empresaId, Func<IServiceProvider, Task<T>> acao)
    {
        await using var scope = provider.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<EasyStockDbContext>().SetMobileTenantContext(empresaId);
        return await acao(scope.ServiceProvider);
    }

    private static async Task<Guid> BaixarAsync(IServiceProvider sp, TipoLadoFinanceiro lado, Guid empresaId, Guid parcelaId,
        decimal valor, string? referencia = null) =>
        (lado == TipoLadoFinanceiro.Pagar
            ? await sp.GetRequiredService<RegistrarPagamentoParcelaPagarUseCase>().ExecuteAsync(
                new RegistrarPagamentoParcelaPagarCommand(empresaId, parcelaId, valor, "pix", GatewayTransactionId: referencia))
            : await sp.GetRequiredService<RegistrarPagamentoParcelaReceberUseCase>().ExecuteAsync(
                new RegistrarPagamentoParcelaReceberCommand(empresaId, parcelaId, valor, "pix", GatewayTransactionId: referencia)))!.PagamentoId;

    private static Task<bool> EstornarAsync(IServiceProvider sp, TipoLadoFinanceiro lado, Guid empresaId, Guid parcelaId, Guid pagamentoId) =>
        lado == TipoLadoFinanceiro.Pagar
            ? sp.GetRequiredService<EstornarPagamentoParcelaPagarUseCase>()
                .ExecuteAsync(new EstornarPagamentoParcelaPagarCommand(empresaId, parcelaId, pagamentoId, "Engano"))
            : sp.GetRequiredService<EstornarPagamentoParcelaReceberUseCase>()
                .ExecuteAsync(new EstornarPagamentoParcelaReceberCommand(empresaId, parcelaId, pagamentoId, "Engano"));

    private async Task<(Guid EmpresaId, Guid ContaId, Guid ParcelaId)> SemearAsync(TipoLadoFinanceiro lado)
    {
        var empresaId = Guid.NewGuid();
        var loja = Loja.Criar(empresaId, "Loja baixas");
        await using var seed = fixture.CreateDbContext();
        seed.Empresas.Add(new Empresa { Id = empresaId, Nome = "Baixas simultaneas", Documento = Guid.NewGuid().ToString("N")[..14],
            CriadoEm = DateTime.UtcNow, AlteradoEm = DateTime.UtcNow });
        seed.Lojas.Add(loja);
        seed.SetMobileTenantContext(empresaId);
        seed.MovimentosCaixa.Add(MovimentoCaixa.Criar(empresaId, "abertura", 100m, DateTime.UtcNow.AddMinutes(-5), loja.Id));
        Guid contaId, parcelaId;
        if (lado == TipoLadoFinanceiro.Pagar)
        {
            var categoria = CategoriaFinanceira.Criar(empresaId, "Desp", TipoCategoriaFinanceira.Despesa);
            seed.CategoriasFinanceiras.Add(categoria);
            var conta = ContaPagar.Criar(empresaId, null, categoria.Id, "Fornecedor", DateTime.UtcNow.Date, lojaId: loja.Id);
            parcelaId = conta.AdicionarParcela(1, 100m, DateTime.UtcNow.Date.AddDays(5)).Id;
            conta.Emitir();
            seed.ContasPagar.Add(conta);
            contaId = conta.Id;
        }
        else
        {
            var categoria = CategoriaFinanceira.Criar(empresaId, "Rec", TipoCategoriaFinanceira.Receita);
            seed.CategoriasFinanceiras.Add(categoria);
            var conta = ContaReceber.Criar(empresaId, null, categoria.Id, "Encomenda", DateTime.UtcNow.Date, lojaId: loja.Id);
            parcelaId = conta.AdicionarParcela(1, 100m, DateTime.UtcNow.Date.AddDays(5)).Id;
            conta.Emitir();
            seed.ContasReceber.Add(conta);
            contaId = conta.Id;
        }
        await seed.SaveChangesAsync();
        return (empresaId, contaId, parcelaId);
    }

    private ServiceProvider BuildProductionProvider()
    {
        var config = new ConfigurationBuilder().Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(config);
        services.AddLogging();
        services.AddHttpContextAccessor();
        services.AddSingleton(Substitute.For<ICurrentUserAccessor>());
        services.AddMemoryCache();
        services.AddSingleton(Substitute.For<ICacheService>());
        // A remoção de Pix do estorno pede serviços que só a API registra (Infra.Async e Infra.Notifications).
        services.AddSingleton(Substitute.For<IEfiPixService>());
        services.AddSingleton(Substitute.For<IRendererTemplate>());
        services.AddEasyStockPostgreInfrastructure(fixture.ConnectionString, config);
        services.AddEasyStockApplication();
        return services.BuildServiceProvider();
    }
}
