using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Infra.Postgre.Repositories.Atendimento;
using FluentAssertions;

namespace EasyStock.Infra.Postgre.IntegrationTests.Repositories;

/// <summary>
/// #3683: o lembrete de loja fechada só sai quando a equipe retoma a conversa (resposta de dona ou atendente depois do
/// lembrete, ou conversa encerrada), em Postgres real. Assistente e mensagem automática não retomam, resposta anterior ao
/// lembrete não conta e a conversa é sempre casada pela empresa do lembrete.
/// </summary>
public class LembretesRetomadosIntegrationTests(PostgreSqlDatabaseFixture fixture)
    : IClassFixture<PostgreSqlDatabaseFixture>
{
    private static readonly DateTime Base = new(2026, 12, 11, 22, 0, 0, DateTimeKind.Utc);

    [SkippableFact]
    public async Task ConsultaEmLote_RespeitaAutorMomentoEncerramentoEEmpresa()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponível");
        var empresa = Guid.NewGuid();
        var outra = Guid.NewGuid();
        var criadoEm = Base;

        var semResposta = await SemearAsync(empresa);
        var soAssistente = await SemearAsync(empresa, (AutorMensagem.Agente, Base.AddMinutes(5)), (AutorMensagem.Sistema, Base.AddMinutes(6)));
        var humanaDepois = await SemearAsync(empresa, (AutorMensagem.Atendente, Base.AddMinutes(5)));
        var donaDepois = await SemearAsync(empresa, (AutorMensagem.Dona, Base.AddMinutes(5)));
        var humanaAntes = await SemearAsync(empresa, (AutorMensagem.Atendente, Base.AddMinutes(-5)));
        var encerrada = await SemearAsync(empresa, encerrar: true);
        var humanaPendente = await SemearSaidaAsync(empresa, enviada: false);
        var programada = await SemearSaidaAsync(empresa, enviada: true, m => m.MarcarComoProgramada());
        var apagada = await SemearSaidaAsync(empresa, enviada: true, m => m.ApagarParaTodos(Guid.NewGuid(), Base.AddMinutes(6)));
        var deOutraEmpresaComResposta = await SemearAsync(outra, (AutorMensagem.Dona, Base.AddMinutes(5)));

        var lembretes = new[]
        {
            Pedido(empresa, semResposta, criadoEm), Pedido(empresa, soAssistente, criadoEm), Pedido(empresa, humanaDepois, criadoEm),
            Pedido(empresa, donaDepois, criadoEm), Pedido(empresa, humanaAntes, criadoEm), Pedido(empresa, encerrada, criadoEm),
            Pedido(empresa, humanaPendente, criadoEm), Pedido(empresa, programada, criadoEm), Pedido(empresa, apagada, criadoEm),
            // a conversa tem resposta da dona, mas é de outra empresa: não casa, não pode retomar o lembrete desta
            Pedido(empresa, deOutraEmpresaComResposta, criadoEm),
        };

        await using var db = fixture.CreateDbContext();
        var retomados = await new CandidatosLembreteQuery(db).ListarLembretesRetomadosAsync(lembretes);

        retomados.Should().BeEquivalentTo(new[] { humanaDepois, donaDepois }
            .Select(c => lembretes.Single(l => l.ConversaId == c).LembreteId));
        retomados.Should().NotContain(new[] { semResposta, soAssistente, humanaAntes, encerrada, humanaPendente, programada, apagada,
                deOutraEmpresaComResposta }
            .Select(c => lembretes.Single(l => l.ConversaId == c).LembreteId));
    }

    private static LembreteDeConversa Pedido(Guid empresa, Guid conversaId, DateTime criadoEm) =>
        new(empresa, Guid.NewGuid(), conversaId, criadoEm);

    private async Task<Guid> SemearAsync(Guid empresa, params (AutorMensagem Autor, DateTime Em)[] saidas) =>
        await SemearAsync(empresa, false, saidas);

    /// <summary>Conversa com uma saída da atendente depois do lembrete; sem id externo nasce Pendente.</summary>
    private async Task<Guid> SemearSaidaAsync(Guid empresa, bool enviada, Action<Mensagem>? ajustar = null)
    {
        var id = await SemearAsync(empresa);
        var saida = Mensagem.Saida(empresa, id, AutorMensagem.Atendente, Base.AddMinutes(5), TipoConteudoMensagem.Texto, "resposta",
            enviada ? "t:" + Guid.NewGuid().ToString("N") : null);
        ajustar?.Invoke(saida);
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(empresa);
        db.AtendimentoMensagens.Add(saida);
        await db.SaveChangesAsync();
        return id;
    }

    private async Task<Guid> SemearAsync(Guid empresa, bool encerrar, params (AutorMensagem Autor, DateTime Em)[] saidas)
    {
        var conversa = Conversa.Abrir(empresa, Guid.NewGuid().ToString("N"), Base.AddMinutes(-30), canal: CanalConversa.ChatSite);
        if (encerrar) conversa.Encerrar(Base.AddMinutes(3));
        var mensagens = new List<Mensagem>
        {
            Mensagem.Entrada(empresa, conversa.Id, Base.AddMinutes(-1), TipoConteudoMensagem.Texto, "oi, tem bolo?"),
        };
        mensagens.AddRange(saidas.Select(s => Mensagem.Saida(empresa, conversa.Id, s.Autor, s.Em, TipoConteudoMensagem.Texto,
            "resposta", "t:" + Guid.NewGuid().ToString("N"))));
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(empresa);
        db.AtendimentoConversas.Add(conversa);
        db.AtendimentoMensagens.AddRange(mensagens);
        await db.SaveChangesAsync();
        return conversa.Id;
    }
}
