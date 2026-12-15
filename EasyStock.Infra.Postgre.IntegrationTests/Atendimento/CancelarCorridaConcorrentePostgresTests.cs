using EasyStock.Application.Ports.Output.Integration;
using EasyStock.Application.Ports.Output.Integration.Logistica;
using EasyStock.Application.Ports.Output.Notifications;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Services.Notifications;
using EasyStock.Application.UseCases.Atendimento.Entregas;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Domain.Sales;
using EasyStock.Infra.Postgre.Repositories.Atendimento;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace EasyStock.Infra.Postgre.IntegrationTests.Atendimento;

/// <summary>
/// #3789 em Postgres real: o botão manual e a nova tentativa do job disputam a mesma corrida, cada um com o próprio
/// DbContext. A trava da corrida faz o segundo ver a corrida já cancelada: um só <c>CancelarAsync</c> no provedor.
/// </summary>
[Collection("PostgreSqlTestCollection")]
public sealed class CancelarCorridaConcorrentePostgresTests(PostgreSqlDatabaseFixture fixture)
{
    private static readonly DateTime Agora = new(2026, 12, 14, 15, 0, 0, DateTimeKind.Utc);

    [SkippableFact]
    public async Task Botao_e_job_ao_mesmo_tempo_cancelam_a_corrida_uma_vez_so()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var empresaId = Guid.NewGuid();
        var (viagemId, corridaId, pedido) = await SemearAsync(empresaId);

        var cancelamentos = 0;
        var cancelada = false;
        var gateway = Substitute.For<ILogisticaGateway>();
        gateway.Provedor.Returns(EmpresaEntregador.Lalamove);
        gateway.ConsultarAsync(empresaId, NoProvedor(empresaId), Arg.Any<CancellationToken>()).Returns(_ =>
            new SituacaoCorridaProvedor(NoProvedor(empresaId), cancelada ? StatusCorrida.Cancelada : StatusCorrida.ProcurandoMotorista, null, null, null, null));
        gateway.CancelarAsync(empresaId, NoProvedor(empresaId), Arg.Any<CancellationToken>()).Returns(async _ =>
        {
            Interlocked.Increment(ref cancelamentos);
            await Task.Delay(500); // a disputa existe de verdade: o outro caminho chega enquanto este cancela
            cancelada = true;
        });
        var pedidos = Substitute.For<IPedidoRepository>();
        pedidos.GetByIdAsync(empresaId, pedido.Id).Returns(pedido);
        pedidos.ListarPorIdsAsync(empresaId, Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>()).Returns(new[] { pedido });

        await using var dbBotao = Contexto(empresaId);
        await using var dbJob = Contexto(empresaId);
        CancelarCorridaUseCase Cancelar(EasyStock.Infra.Postgre.Data.EasyStockDbContext db) => new(new CorridaExternaRepository(db), gateway,
            new SincronizarCorridaUseCase(new CorridaExternaRepository(db), new ViagemRepository(db), pedidos,
                Substitute.For<IPublicadorEventoIntegracao>(), gateway, db, TimeProvider.System, NullLogger<SincronizarCorridaUseCase>.Instance),
            TimeProvider.System);
        var job = new ReconciliarCorridaDePedidoCanceladoUseCase(new ViagemRepository(dbJob), new CorridaExternaRepository(dbJob), pedidos,
            Cancelar(dbJob), dbJob, Substitute.For<INotificadorService>(), Substitute.For<IEventoNotificacaoRepository>(),
            Options.Create(new PrazosOptions()), TimeProvider.System, NullLogger<ReconciliarCorridaDePedidoCanceladoUseCase>.Instance);

        await Task.WhenAll(
            Cancelar(dbBotao).ExecuteAsync(empresaId, viagemId, corridaId),
            job.ExecuteAsync(empresaId, corridaId));

        cancelamentos.Should().Be(1);
        await using var leitura = Contexto(empresaId);
        (await leitura.CorridasExternas.AsNoTracking().SingleAsync(c => c.Id == corridaId)).Status.Should().Be(StatusCorrida.Cancelada);
    }

    // Quem cancela o pedido já tem a corrida em mãos; sem reler, cancelaria de novo a que o outro caminho acabou de encerrar.
    [SkippableFact]
    public async Task Dentro_da_trava_a_corrida_ja_lida_volta_com_o_que_esta_no_banco()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var empresaId = Guid.NewGuid();
        var (_, corridaId, _) = await SemearAsync(empresaId);
        await using var db = Contexto(empresaId);
        var repositorio = new CorridaExternaRepository(db);
        (await repositorio.ObterAsync(empresaId, corridaId))!.Ativa.Should().BeTrue();
        await using (var outro = Contexto(empresaId))
            await outro.CorridasExternas.Where(c => c.Id == corridaId).ExecuteUpdateAsync(s => s.SetProperty(c => c.Status, StatusCorrida.Cancelada));

        var ativa = await repositorio.ComTravaAsync(empresaId, corridaId, async ct => (await repositorio.ObterAsync(empresaId, corridaId, ct))!.Ativa);

        ativa.Should().BeFalse();
    }

    private static string NoProvedor(Guid empresaId) => $"ord-{empresaId:N}"; // o id externo é único na tabela inteira

    private Data.EasyStockDbContext Contexto(Guid empresaId)
    {
        var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(empresaId);
        return db;
    }

    private async Task<(Guid ViagemId, Guid CorridaId, Pedido Pedido)> SemearAsync(Guid empresaId)
    {
        await using var db = Contexto(empresaId);
        db.Empresas.Add(new Empresa
        {
            Id = empresaId, Nome = "Empresa Corrida", Documento = empresaId.ToString("N")[..14], CriadoEm = Agora, AlteradoEm = Agora,
        });
        var pedido = Pedido.Criar(empresaId);
        pedido.Status = StatusPedidoMapper.Cancelado;
        db.Pedidos.Add(pedido);
        var viagem = Viagem.Criar(empresaId, Agora);
        viagem.IncluirParada(pedido.Id, clienteBloqueado: false);
        db.Viagens.Add(viagem);
        var corrida = CorridaExterna.SolicitarPorApi(viagem, EmpresaEntregador.Lalamove, VeiculoCorrida.Moto, "cot", 1000, Guid.NewGuid(), Agora);
        corrida.ConfirmarNoProvedor(NoProvedor(empresaId), null);
        db.CorridasExternas.Add(corrida);
        await db.SaveChangesAsync();
        return (viagem.Id, corrida.Id, pedido);
    }
}
