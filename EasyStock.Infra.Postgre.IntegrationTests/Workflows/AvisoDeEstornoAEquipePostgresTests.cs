using System.Text.Json;
using EasyStock.Application.DependencyInjection;
using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Atendimento;
using EasyStock.Application.Ports.Output.Lookup;
using EasyStock.Application.Ports.Output.Notifications;
using EasyStock.Application.Ports.Output.Pagamentos;
using EasyStock.Application.Ports.Output.Persistence.Pagamentos;
using EasyStock.Application.UseCases.Pedidos.Cobranca;
using EasyStock.Application.UseCases.Storefront.Aprovacao;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Entities.Pagamentos;
using EasyStock.Domain.Enums;
using EasyStock.Domain.Enums.Notifications;
using EasyStock.Domain.Sales;
using EasyStock.Domain.ValueObjects;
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
/// #4106: com a mensagem ao cliente barrada no banco, o alerta de valor devolvido ou de pedido cancelado continua
/// gravado em notif_eventos, com uma chave que cabe em CorrelationId (64).
/// </summary>
[Collection("PostgreSqlTestCollection")]
public sealed class AvisoDeEstornoAEquipePostgresTests(PostgreSqlDatabaseFixture fixture) : IAsyncLifetime
{
    public Task InitializeAsync() => Task.CompletedTask;

    // O banco é da coleção inteira: com o gatilho lá, o teste seguinte não grava mensagem.
    public async Task DisposeAsync()
    {
        if (fixture.IsAvailable)
        {
            await using var db = fixture.CreateDbContext();
            await db.Database.ExecuteSqlRawAsync("DROP FUNCTION IF EXISTS barrar_mensagem() CASCADE");
        }
    }

    [SkippableFact]
    public async Task EstornoAutomatico_MensagemBarrada_GravaOAlerta()
    {
        var c = await SemearAsync(StatusPedidoMapper.Cancelado);
        await using var provider = CriarProvider();
        await using var scope = Escopo(provider, c.EmpresaId);

        var r = await scope.ServiceProvider.GetRequiredService<ConfirmarPagamentoPedidoUseCase>().ExecuteAsync(
            new ConfirmarPagamentoPedidoInput(c.PedidoId, "pay-4106", "approved", 25m, "pix", ReferenciaExterna: "pref-4106"));

        r.Situacao.Should().Be(SituacaoConfirmacaoPagamento.PedidoCancelado);
        await DeveTerUmAlertaAsync(c.EmpresaId, "aviso-equipe-pagamento:estorno-sem-aviso:pay-4106");
    }

    [SkippableFact]
    public async Task RecusaDePedidoPago_MensagemBarrada_GravaOAlerta()
    {
        var c = await SemearAsync(StatusPedidoMapper.AguardandoAprovacaoBaba, paga: true);
        await using var provider = CriarProvider();
        await using var scope = Escopo(provider, c.EmpresaId);

        await scope.ServiceProvider.GetRequiredService<RecusarPedidoStorefrontUseCase>().ExecuteAsync(
            new RecusarPedidoStorefrontInput(c.PedidoId, c.EmpresaId, Guid.NewGuid(), MotivoRecusa.EstoqueInsuficiente,
                "Item esgotou.", NivelSolicitante: NivelAcesso.Gerente));

        await DeveTerUmAlertaAsync(c.EmpresaId, $"aviso-equipe-pagamento:recusa:{c.PedidoId:N}");
    }

    [SkippableFact]
    public async Task RecusaDePedidoPagoSemConversa_GravaOAlertaNaTransacaoDaRecusa()
    {
        // Aqui não há commit próprio: quem grava o alerta é a trilha, que precisa vir depois dele.
        var c = await SemearAsync(StatusPedidoMapper.AguardandoAprovacaoBaba, paga: true, comConversa: false);
        await using var provider = CriarProvider();
        await using var scope = Escopo(provider, c.EmpresaId);

        await scope.ServiceProvider.GetRequiredService<RecusarPedidoStorefrontUseCase>().ExecuteAsync(
            new RecusarPedidoStorefrontInput(c.PedidoId, c.EmpresaId, Guid.NewGuid(), MotivoRecusa.EstoqueInsuficiente,
                "Item esgotou.", NivelSolicitante: NivelAcesso.Gerente));

        await DeveTerUmAlertaAsync(c.EmpresaId, $"aviso-equipe-pagamento:recusa:{c.PedidoId:N}");
    }

    [SkippableFact]
    public async Task CancelamentoPorFaltaDePagamento_MensagemBarrada_GravaOAlerta()
    {
        var c = await SemearAsync(StatusPedidoMapper.AguardandoPagamento, tentativa: 2, expiraEmMinutos: -1);
        await using var provider = CriarProvider();
        await using var scope = Escopo(provider, c.EmpresaId);

        var r = await scope.ServiceProvider.GetRequiredService<ProcessarCobrancaVencidaUseCase>()
            .ExecuteAsync(new CobrancaPedidoVencida(c.CobrancaId, c.EmpresaId, c.PedidoId));

        r.Should().Be(ResultadoExpiracaoCobranca.PedidoCancelado);
        await DeveTerUmAlertaAsync(c.EmpresaId, $"aviso-equipe-pagamento:cancel:{c.CobrancaId:N}");
    }

    private sealed record Cenario(Guid EmpresaId, Guid PedidoId, Guid CobrancaId);

    /// <summary>Pedido do site com conversa aberta e cobrança online; depois da semeadura, o banco recusa mensagem nova.</summary>
    private async Task<Cenario> SemearAsync(
        string status, bool paga = false, int tentativa = 1, int expiraEmMinutos = 30, bool comConversa = true)
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        await fixture.ResetDatabaseAsync();
        var empresaId = Guid.NewGuid();
        var agora = DateTime.UtcNow;
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(empresaId);
        db.Empresas.Add(new Empresa { Id = empresaId, Nome = "Aviso de estorno", Documento = empresaId.ToString("N")[..14], CriadoEm = agora, AlteradoEm = agora });
        var conversa = Conversa.Abrir(empresaId, "5511999990001", agora.AddHours(-1));
        conversa.RegistrarEntrada(agora.AddHours(-1));
        db.AtendimentoConversas.Add(conversa);
        var pedido = Pedido.Criar(empresaId, origem: "storefront");
        pedido.Status = status;
        pedido.ClienteNome = "Marina Souza";
        pedido.Total = Dinheiro.FromDecimal(25m);
        db.Pedidos.Add(pedido);
        var cobranca = CobrancaPedido.CriarOnline(empresaId, pedido.Id, 25m, "pref-4106", "https://mp.test/pref-4106",
            agora.AddMinutes(expiraEmMinutos), tentativa, agora.AddMinutes(-31), comConversa ? conversa.Id : null);
        if (paga) cobranca.MarcarPaga("pay-recusa", 25m, "pix", agora);
        db.CobrancasPedido.Add(cobranca);
        await db.SaveChangesAsync();
        await db.Database.ExecuteSqlRawAsync("""
            CREATE FUNCTION barrar_mensagem() RETURNS trigger LANGUAGE plpgsql
            AS $$ BEGIN RAISE EXCEPTION 'mensagem barrada pelo teste'; END $$;
            CREATE TRIGGER barrar_mensagem BEFORE INSERT ON atendimento_mensagens
            FOR EACH ROW EXECUTE FUNCTION barrar_mensagem();
            """);
        return new Cenario(empresaId, pedido.Id, cobranca.Id);
    }

    private async Task DeveTerUmAlertaAsync(Guid empresaId, string chave)
    {
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(empresaId);
        var alerta = await db.NotifEventos.SingleAsync(e => e.Tipo == TipoEventoNotificacao.AvisoEquipeProblemaPagamento);
        alerta.CorrelationId.Should().Be(chave);
        using var payload = JsonDocument.Parse(alerta.PayloadJson);
        payload.RootElement.GetProperty("cliente").GetString().Should().Be("Marina");
        (await db.AtendimentoMensagens.AnyAsync()).Should().BeFalse("a mensagem ao cliente foi barrada");
    }

    private static AsyncServiceScope Escopo(ServiceProvider provider, Guid empresaId)
    {
        var scope = provider.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<EasyStockDbContext>().SetMobileTenantContext(empresaId);
        return scope;
    }

    /// <summary>Injeção de produção; só o provedor de pagamento e o canal de mensagem são dublês.</summary>
    private ServiceProvider CriarProvider()
    {
        var config = new ConfigurationBuilder().Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(config);
        services.AddLogging();
        services.AddHttpContextAccessor();
        services.AddMemoryCache();
        services.AddSingleton(Substitute.For<ICurrentUserAccessor>());
        services.AddSingleton(Substitute.For<ICacheService>());
        services.AddEasyStockPostgreInfrastructure(fixture.ConnectionString, config);
        services.AddEasyStockApplication();
        services.AddSingleton(Substitute.For<IEfiPixService>());
        services.AddSingleton<IRendererTemplate, ScribanRenderer>();
        services.AddSingleton(Substitute.For<IOperacaoEventPublisher>());
        services.AddSingleton(Substitute.For<ICepLookupClient>());
        services.AddSingleton(Substitute.For<IGeocodingClient>());
        services.AddSingleton(Substitute.For<IRotaClient>());

        var estorno = Substitute.For<IEstornoPedidoGateway>();
        estorno.EstornarAsync(Arg.Any<string>(), Arg.Any<decimal>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(EstornoPedidoResult.Ok("estorno-4106"));
        services.AddSingleton(estorno);

        var mercadoPago = Substitute.For<IMercadoPagoClient>();
        mercadoPago.BuscarPagamentosPorReferenciaAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns([]);
        services.AddSingleton(mercadoPago);

        var canal = Substitute.For<ICanalMensageria>();
        canal.Canal.Returns(Conversa.Abrir(Guid.NewGuid(), "5511999990001", DateTime.UtcNow).Canal);
        canal.EnviarTextoAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns("wamid.4106");
        services.AddSingleton(canal);

        return services.BuildServiceProvider();
    }
}
