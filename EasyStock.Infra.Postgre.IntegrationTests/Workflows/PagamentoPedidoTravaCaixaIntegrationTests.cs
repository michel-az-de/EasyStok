using EasyStock.Application.Common;
using EasyStock.Application.DependencyInjection;
using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Lookup;
using EasyStock.Application.Ports.Output.Notifications;
using EasyStock.Application.Ports.Output.Pagamentos;
using EasyStock.Application.UseCases.Common;
using EasyStock.Application.UseCases.FinalizarVendaBalcao;
using EasyStock.Application.UseCases.Pedidos.Cobranca;
using EasyStock.Application.UseCases.RegistrarPagamentoPedido;
using EasyStock.Application.UseCases.RemoverPagamentoPedido;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Pagamentos;
using EasyStock.Infra.Notifications.Templating;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Infra.Postgre.DependencyInjection;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace EasyStock.Infra.Postgre.IntegrationTests.Workflows;

/// <summary>
/// #4149: o fechamento lê movimentos, vendas e pagamentos do dia em comandos separados, sob a trava do Caixa, e o
/// pagamento de pedido gravava sem ela. O valor que entrava (ou saía) no meio da leitura ficava com a hora de um dia
/// que o retrato já tinha somado sem ele. Aqui outra conexão faz o papel do fechamento e grava o retrato com a operação
/// na fila. A trava vem antes da linha do pedido e do estoque (#4032): quem espera o Caixa não pode segurar linha.
/// </summary>
[Collection("PostgreSqlTestCollection")]
public sealed class PagamentoPedidoTravaCaixaIntegrationTests(PostgreSqlDatabaseFixture fixture)
{
    private readonly Guid EmpresaId = Guid.NewGuid();
    private readonly DateTime Agora = DateTime.UtcNow;

    [SkippableFact]
    public async Task Registrar_DuranteOFechamento_EntraDepoisDoRetrato()
    {
        var pedido = await SemearPedidoAsync();

        await ConfereEntradaDepoisDoRetratoAsync<RegistrarPagamentoPedidoUseCase>(uc => uc.ExecuteAsync(
            new RegistrarPagamentoPedidoCommand(EmpresaId, pedido.Id, "dinheiro", 100m)));
    }

    [SkippableFact]
    public async Task ConfirmacaoDoProvedor_DuranteOFechamento_EntraDepoisDoRetrato()
    {
        var pedido = await SemearPedidoAsync((p, db) =>
        {
            p.Status = "aguardando_pagamento";
            db.Add(CobrancaPedido.CriarOnline(EmpresaId, p.Id, 200m, "pref-4149", "https://mp.test/4149", Agora.AddMinutes(30), 1, Agora));
        });

        await ConfereEntradaDepoisDoRetratoAsync<ConfirmarPagamentoPedidoUseCase>(uc => uc.ExecuteAsync(
            new ConfirmarPagamentoPedidoInput(pedido.Id, "pay-4149", "approved", 200m,
                MetodoPagamentoExterno: "pix", PagoEm: Agora, ReferenciaExterna: "pref-4149")));
    }

    [SkippableFact]
    public async Task VendaPagaNoBalcao_DuranteOFechamento_EntraDepoisDoRetrato()
    {
        var categoria = new Categoria { Id = Guid.NewGuid(), EmpresaId = EmpresaId, Nome = "Geral", CriadoEm = Agora, AlteradoEm = Agora };
        var pedido = await SemearPedidoAsync((_, db) => db.Add(categoria), gravarPedido: false);

        await ConfereEntradaDepoisDoRetratoAsync<FinalizarVendaBalcaoUseCase>(uc => uc.ExecuteAsync(new FinalizarVendaBalcaoCommand(
            EmpresaId, pedido.LojaId, NovoClienteNome: "Cliente da fila",
            Itens: [new FinalizarVendaBalcaoItemInput("Lasanha", 2, 30m, NovoProduto: true, CategoriaId: categoria.Id, CustoReferencia: 10m)],
            Pagou: true, FormaPagamento: "dinheiro")));
    }

    [SkippableFact]
    public async Task Remover_DuranteOFechamento_RecusaOQueORetratoJaSomou()
    {
        var pagamento = Recebido();
        var pedido = await SemearPedidoAsync((p, _) => p.Pagamentos.Add(pagamento));

        await ConfereRecebimentoMantidoAsync<RemoverPagamentoPedidoUseCase>(pagamento, uc => uc.ExecuteAsync(
            new RemoverPagamentoPedidoCommand(EmpresaId, pedido.Id, pagamento.Id)));
    }

    [SkippableFact]
    public async Task Desfazer_DuranteOFechamento_RecusaOQueORetratoJaSomou()
    {
        var pagamento = Recebido();
        var pedido = await SemearPedidoAsync((p, _) => p.Pagamentos.Add(pagamento));

        await ConfereRecebimentoMantidoAsync<DesfazerPagamentoManualUseCase>(pagamento, uc => uc.ExecuteAsync(
            new DesfazerPagamentoManualInput(EmpresaId, pedido.Id, "Registro corrigido")));
    }

    // ---------- apoio ----------

    private async Task ConfereEntradaDepoisDoRetratoAsync<T>(Func<T, Task> operacao) where T : notnull
    {
        var (espera, fechadoEm) = await FecharODiaDuranteAsync(operacao);
        await espera.Operacao;

        (await RecebimentosAsync()).Should().ContainSingle()
            .Which.PagoEm.Should().BeOnOrAfter(fechadoEm, "o retrato do dia foi gravado sem este recebimento");
        ConfereAEspera(espera);
    }

    private async Task ConfereRecebimentoMantidoAsync<T>(PedidoPagamento pagamento, Func<T, Task> operacao) where T : notnull
    {
        var (espera, _) = await FecharODiaDuranteAsync(operacao);
        var recusa = await Record.ExceptionAsync(() => espera.Operacao);

        (await RecebimentosAsync()).Should().ContainSingle("o retrato do dia já somou este recebimento")
            .Which.Id.Should().Be(pagamento.Id);
        recusa.Should().BeOfType<UseCaseValidationException>().Which.Message.Should().Contain("já foi fechado");
        ConfereAEspera(espera);
    }

    private static void ConfereAEspera(TravaDoCaixaTeste.Espera espera)
    {
        espera.Esperou.Should().BeTrue("a operação espera quem segura o Caixa do dia");
        espera.SeguravaLinha.Should().BeFalse("a trava do Caixa vem antes da linha do pedido e do estoque (#4032)");
    }

    private async Task<(TravaDoCaixaTeste.Espera Espera, DateTime FechadoEm)> FecharODiaDuranteAsync<T>(Func<T, Task> operacao) where T : notnull
    {
        FechamentoCaixa retrato = null!;
        var espera = await TravaDoCaixaTeste.SegurarDuranteAsync(fixture, EmpresaId, () => ExecutarAsync(operacao),
            db => db.Add(retrato = FechamentoCaixa.Criar(EmpresaId, HorarioBrasil.DataOperacional(Agora), 0m, 0m, 0m, 0m, 0m)));
        return (espera, retrato.FechadoEm);
    }

    private async Task ExecutarAsync<T>(Func<T, Task> operacao) where T : notnull
    {
        await using var provider = BuildProductionProvider();
        await using var scope = provider.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<EasyStockDbContext>().SetMobileTenantContext(EmpresaId);
        await operacao(scope.ServiceProvider.GetRequiredService<T>());
    }

    private async Task<List<PedidoPagamento>> RecebimentosAsync()
    {
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(EmpresaId);
        return await db.Pedidos.AsNoTracking().Where(p => p.EmpresaId == EmpresaId).SelectMany(p => p.Pagamentos).ToListAsync();
    }

    private PedidoPagamento Recebido() => new() { Id = Guid.NewGuid(), Metodo = "dinheiro", Valor = 200m, PagoEm = Agora };

    /// <summary>Pedido de 200 na fila (status que aceita receber e desfazer), na loja da empresa do teste.</summary>
    private async Task<Pedido> SemearPedidoAsync(Action<Pedido, EasyStockDbContext>? ajustar = null, bool gravarPedido = true)
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var loja = Loja.Criar(EmpresaId, "Loja da fila");
        var pedido = Pedido.Criar(EmpresaId, lojaId: loja.Id);
        pedido.Itens.Add(new PedidoItem
        {
            Id = Guid.NewGuid(), PedidoId = pedido.Id, Nome = "Item", Quantidade = 1, PrecoUnitario = 200m, Subtotal = 200m, CriadoEm = Agora
        });
        pedido.RecalcularTotal();
        await using var db = fixture.CreateDbContext();
        db.Add(new Empresa
        {
            Id = EmpresaId, Nome = "Pagamento e trava", Documento = Guid.NewGuid().ToString("N")[..14], CriadoEm = Agora, AlteradoEm = Agora
        });
        db.Add(loja);
        ajustar?.Invoke(pedido, db);
        if (gravarPedido) db.Add(pedido);
        await db.SaveChangesAsync();
        return pedido;
    }

    private ServiceProvider BuildProductionProvider()
    {
        var config = new ConfigurationBuilder().Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(config);
        services.AddLogging();
        services.AddHttpContextAccessor();
        services.AddMemoryCache();
        services.AddSingleton(Substitute.For<ICurrentUserAccessor>());
        services.AddSingleton(Substitute.For<ICacheService>());
        services.AddSingleton(Substitute.For<IEstornoPedidoGateway>());
        services.AddSingleton(Substitute.For<IEfiPixService>());
        services.AddSingleton(Substitute.For<ICepLookupClient>());
        services.AddSingleton(Substitute.For<IGeocodingClient>());
        services.AddSingleton<IRendererTemplate, ScribanRenderer>();
        services.AddEasyStockPostgreInfrastructure(fixture.ConnectionString, config);
        services.AddEasyStockApplication();
        return services.BuildServiceProvider();
    }
}
