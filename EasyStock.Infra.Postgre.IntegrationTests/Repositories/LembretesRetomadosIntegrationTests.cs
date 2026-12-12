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
        var encerradaAntesDaAbertura = await SemearAsync(empresa, encerrar: true);
        var humanaPendente = await SemearSaidaAsync(empresa, enviada: false);
        var encerradaSemAviso = await SemearAsync(empresa, encerrar: true);
        var encerradaAntesDoAviso = await SemearAsync(empresa, encerrar: true);
        var programada = await SemearSaidaAsync(empresa, enviada: true, m => m.MarcarComoProgramada());
        var apagada = await SemearSaidaAsync(empresa, enviada: true, m => m.ApagarParaTodos(Guid.NewGuid(), Base.AddMinutes(6)));
        var deOutraEmpresaAberta = await SemearAsync(outra);

        var lembretes = new[]
        {
            Pedido(empresa, semResposta, criadoEm), Pedido(empresa, soAssistente, criadoEm), Pedido(empresa, humanaDepois, criadoEm),
            Pedido(empresa, donaDepois, criadoEm), Pedido(empresa, humanaAntes, criadoEm), Pedido(empresa, encerrada, criadoEm, avisadoEm: Base.AddMinutes(1)),
            // encerrada (pelo Assistente ou pela rotina) antes da abertura: a equipe ainda não viu
            Pedido(empresa, encerradaAntesDaAbertura, criadoEm, Base.AddHours(8), Base.AddHours(8)), Pedido(empresa, humanaPendente, criadoEm),
            // encerrada sem a equipe ter sido avisada, ou antes do aviso (loja fechada na mão: vence ao nascer)
            Pedido(empresa, encerradaSemAviso, criadoEm), Pedido(empresa, encerradaAntesDoAviso, criadoEm, avisadoEm: Base.AddMinutes(10)),
            Pedido(empresa, programada, criadoEm), Pedido(empresa, apagada, criadoEm),
            // a conversa existe aberta e sem resposta, mas é de outra empresa: não casa; para esta empresa ela não existe
            Pedido(empresa, deOutraEmpresaAberta, criadoEm),
        };

        await using var db = fixture.CreateDbContext();
        var retomados = await new CandidatosLembreteQuery(db).ListarLembretesRetomadosAsync(lembretes);

        retomados.Should().BeEquivalentTo(new[] { humanaDepois, donaDepois, encerrada, deOutraEmpresaAberta }
            .Select(c => lembretes.Single(l => l.ConversaId == c).LembreteId));
        retomados.Should().NotContain(new[] { semResposta, soAssistente, humanaAntes, encerradaAntesDaAbertura, humanaPendente, encerradaSemAviso, encerradaAntesDoAviso,
                programada, apagada }
            .Select(c => lembretes.Single(l => l.ConversaId == c).LembreteId));
    }

    private static LembreteDeConversa Pedido(Guid empresa, Guid conversaId, DateTime criadoEm, DateTime? venceEm = null,
        DateTime? avisadoEm = null) => new(empresa, Guid.NewGuid(), conversaId, criadoEm, venceEm ?? criadoEm, avisadoEm);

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
