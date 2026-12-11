using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Services.Atendimento;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Domain.Enums.Notifications;
using EasyStock.Infra.Postgre.IntegrationTests.Notifications;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EasyStock.Infra.Postgre.IntegrationTests.Atendimento;

/// <summary>
/// #3682: o aviso da equipe sem parar o Assistente, com o <c>EscalarConversaUseCase</c> e o <c>NotificadorService</c>
/// reais sob o papel de produção (RLS): os dois eventos gravam sem violar o índice único (EmpresaId, CorrelationId), a
/// conversa não muda e o mesmo aviso sai uma vez por janela de 10 minutos.
/// </summary>
[Collection("PostgreSqlTestCollection")]
public sealed class AvisarEquipeSemParadaPostgresTests(PostgreSqlDatabaseFixture fixture)
{
    private const string Categoria = "guarda:preco_inventado";
    private static readonly DateTime Base = new(2026, 12, 11, 15, 0, 0, DateTimeKind.Utc);
    private static readonly TipoEventoNotificacao[] TiposDoAviso =
        [TipoEventoNotificacao.ConversaEscalada, TipoEventoNotificacao.AvisoEquipeAtencaoAtendimento];

    private readonly MotorNotificacoesSuporte _s = new(fixture);

    [SkippableFact]
    public async Task Avisar_grava_os_dois_eventos_sem_mudar_a_conversa_e_deduplica_por_janela()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var empresa = await _s.SemearEmpresaAsync();
        var conversaId = await SemearConversaAsync(empresa);

        // (a) primeira chamada: os dois eventos gravam, com a chave av:... e a do WhatsApp da equipe com o sufixo :eq.
        await AvisarEComitarAsync(empresa, conversaId, Base);
        var primeiros = await LerAvisosAsync(empresa);
        primeiros.Select(e => e.Tipo).Should().BeEquivalentTo(TiposDoAviso);
        primeiros.Select(e => e.CorrelationId).Should().OnlyHaveUniqueItems().And.OnlyContain(c => c.Length <= 64);
        primeiros.Single(e => e.Tipo == TipoEventoNotificacao.ConversaEscalada).CorrelationId.Should()
            .StartWith($"av:{conversaId:N}:").And.NotEndWith(":eq");
        primeiros.Single(e => e.Tipo == TipoEventoNotificacao.AvisoEquipeAtencaoAtendimento).CorrelationId.Should().EndWith(":eq");

        // (b) a situação e o responsável não mudam.
        var conversa = await LerConversaAsync(empresa, conversaId);
        conversa.Situacao.Should().Be(SituacaoConversa.Automatica);
        conversa.AssumidaPorUsuarioId.Should().BeNull();
        conversa.MotivoEscalada.Should().BeNull();

        // (c) a mesma janela e categoria: nenhum evento novo.
        await AvisarEComitarAsync(empresa, conversaId, Base);
        (await LerAvisosAsync(empresa)).Should().HaveCount(2, "o mesmo aviso na mesma janela sai uma vez só");

        // (d) fora da janela (11 minutos depois, outro balde): grava de novo, sem violar o índice único.
        await AvisarEComitarAsync(empresa, conversaId, Base.AddMinutes(11));
        var depois = await LerAvisosAsync(empresa);
        depois.Should().HaveCount(4);
        depois.Select(e => e.CorrelationId).Should().OnlyHaveUniqueItems();
        (await LerConversaAsync(empresa, conversaId)).Situacao.Should().Be(SituacaoConversa.Automatica);
    }

    // Dois avisos da mesma chave na mesma unidade de trabalho (o evento ainda só estagiado): o commit não lança.
    [SkippableFact]
    public async Task Avisar_duas_vezes_antes_do_commit_grava_uma_vez_e_o_commit_nao_lanca()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var empresa = await _s.SemearEmpresaAsync();
        var conversaId = await SemearConversaAsync(empresa);

        var comitar = () => AvisarEComitarAsync(empresa, conversaId, Base, chamadas: 2);

        await comitar.Should().NotThrowAsync();
        var avisos = await LerAvisosAsync(empresa);
        avisos.Select(e => e.Tipo).Should().BeEquivalentTo(TiposDoAviso);
        avisos.Select(e => e.CorrelationId).Should().OnlyHaveUniqueItems();
    }

    private async Task AvisarEComitarAsync(Guid empresa, Guid conversaId, DateTime agora, int chamadas = 1)
    {
        await using var provider = _s.ConstruirProviderDoWorker(papelRls: true);
        await using var escopo = provider.CreateAsyncScope();
        escopo.ServiceProvider.GetRequiredService<EasyStock.Infra.Postgre.Data.EasyStockDbContext>().SetMobileTenantContext(empresa);
        var conversaRepo = escopo.ServiceProvider.GetRequiredService<EasyStock.Application.Ports.Output.Persistence.Atendimento.IConversaRepository>();
        var conversa = await conversaRepo.ObterPorIdAsync(empresa, conversaId) ?? throw new InvalidOperationException("conversa semeada não lida");
        var escalador = escopo.ServiceProvider.GetRequiredService<IEscaladorConversa>();
        for (var i = 0; i < chamadas; i++)
            await escalador.AvisarAsync(empresa, conversa, "o Assistente não conseguiu validar o preço", agora, default, Categoria);
        await escopo.ServiceProvider.GetRequiredService<IUnitOfWork>().CommitAsync();
    }

    private async Task<Guid> SemearConversaAsync(Guid empresa)
    {
        var conversa = Conversa.Abrir(empresa, $"5511{Random.Shared.NextInt64(900000000, 999999999)}", Base, "Maria");
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(empresa);
        db.AtendimentoConversas.Add(conversa);
        await db.SaveChangesAsync();
        return conversa.Id;
    }

    private async Task<Conversa> LerConversaAsync(Guid empresa, Guid id)
    {
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(empresa);
        return await db.AtendimentoConversas.AsNoTracking().SingleAsync(c => c.Id == id);
    }

    private async Task<List<EasyStock.Domain.Entities.Notifications.EventoNotificacao>> LerAvisosAsync(Guid empresa) =>
        (await _s.LerEventosDaEmpresaAsync(empresa)).Where(e => TiposDoAviso.Contains(e.Tipo)).ToList();
}
