using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Domain.Sales;
using EasyStock.Infra.Postgre.Repositories.Atendimento;
using FluentAssertions;

namespace EasyStock.Infra.Postgre.IntegrationTests.Repositories;

/// <summary>#3564: a consulta do encerramento noturno em Postgres real, de todas as empresas, com RLS em bypass.</summary>
[Collection("PostgreSqlTestCollection")]
public sealed class ConversasVencidasIntegrationTests(PostgreSqlDatabaseFixture fixture)
{
    [SkippableFact]
    public async Task ListaSoAParadaSemPedidoEmAndamento_DeQualquerEmpresa()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponível");
        var agora = DateTime.UtcNow;
        var empresa = Empresa.Criar("Vencidas A", null);
        var outra = Empresa.Criar("Vencidas B", null);

        Conversa Parada(Empresa e, string fone, int horasEntrada, int? horasSaida = null)
        {
            var c = Conversa.Abrir(e.Id, fone, agora.AddHours(-horasEntrada - 1));
            c.RegistrarEntrada(agora.AddHours(-horasEntrada));
            if (horasSaida is { } s) c.RegistrarSaida(agora.AddHours(-s));
            return c;
        }

        var vencida = Parada(empresa, "5511988880001", 30);
        var daOutra = Parada(outra, "5511988880002", 48);
        var recente = Parada(empresa, "5511988880003", 3);
        var respondidaHaPouco = Parada(empresa, "5511988880004", 30, horasSaida: 2);
        var comPedidoAtivo = Parada(empresa, "5511988880005", 30);
        var comPedidoEntregue = Parada(empresa, "5511988880006", 30);
        var comAnteriorAtivo = Parada(empresa, "5511988880008", 30);
        var encerrada = Parada(empresa, "5511988880007", 30);
        encerrada.Encerrar(agora.AddHours(-20));

        var ativo = Pedido.Criar(empresa.Id);
        ativo.Status = StatusPedidoMapper.Preparando;
        var entregue = Pedido.Criar(empresa.Id);
        entregue.Status = StatusPedidoMapper.Entregue;
        comPedidoAtivo.DefinirPedidoEmAndamento(ativo.Id);
        comPedidoEntregue.DefinirPedidoEmAndamento(entregue.Id);
        comAnteriorAtivo.DefinirPedidoEmAndamento(ativo.Id);
        comAnteriorAtivo.DefinirPedidoEmAndamento(entregue.Id);

        await using var db = fixture.CreateDbContext();
        using var bypass = db.UseRowLevelSecurityBypass();
        db.Empresas.AddRange(empresa, outra);
        db.Pedidos.AddRange(ativo, entregue);
        db.AtendimentoConversas.AddRange(vencida, daOutra, recente, respondidaHaPouco, comPedidoAtivo, comPedidoEntregue, comAnteriorAtivo, encerrada);
        db.AtendimentoMensagens.Add(Mensagem.Saida(empresa.Id, respondidaHaPouco.Id, AutorMensagem.Dona, agora.AddHours(-2),
            TipoConteudoMensagem.Texto, "já vejo", "wamid.respondida"));
        await db.SaveChangesAsync();

        var lista = await new ConversaRepository(db).ListarVencidasParaEncerrarAsync(agora.AddHours(-24), agora.AddDays(-7), 1000);

        var ids = lista.Select(l => l.ConversaId).ToList();
        ids.Should().Contain([vencida.Id, daOutra.Id, comPedidoEntregue.Id]);
        ids.Should().NotContain([recente.Id, respondidaHaPouco.Id, comPedidoAtivo.Id, comAnteriorAtivo.Id, encerrada.Id]);
        lista.Single(l => l.ConversaId == daOutra.Id).EmpresaId.Should().Be(outra.Id);
    }

    [SkippableFact]
    public async Task ClienteQueFalouPorUltimoSoEntraDepoisDeSeteDias_NasDuasEmpresas()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponível");
        var agora = DateTime.UtcNow;
        var empresa = Empresa.Criar("Cliente 7d A", null);
        var outra = Empresa.Criar("Cliente 7d B", null);
        var mensagens = new List<Mensagem>();

        Conversa Com(Empresa e, string fone, int diasEntrada, int? horasSaida = null, bool saidaFalhou = false)
        {
            var entrada = agora.AddDays(-diasEntrada);
            var c = Conversa.Abrir(e.Id, fone, entrada.AddMinutes(-1));
            c.RegistrarEntrada(entrada);
            mensagens.Add(Mensagem.Entrada(e.Id, c.Id, entrada, TipoConteudoMensagem.Texto, "oi"));
            if (horasSaida is { } h)
            {
                var em = agora.AddHours(-h);
                c.RegistrarSaida(em);
                var saida = Mensagem.Saida(e.Id, c.Id, AutorMensagem.Dona, em, TipoConteudoMensagem.Texto, "olá", "wamid.saida" + fone);
                if (saidaFalhou) saida.AtualizarStatusEntrega(StatusMensagem.Falhou, "erro");
                mensagens.Add(saida);
            }
            return c;
        }

        var c1A = Com(empresa, "5511977770001", 3);
        var c2A = Com(empresa, "5511977770002", 8);
        var c3A = Com(empresa, "5511977770003", 9, horasSaida: 48);
        var c4A = Com(empresa, "5511977770004", 3, horasSaida: 30, saidaFalhou: true);
        var c1B = Com(outra, "5511977770011", 3);
        var c2B = Com(outra, "5511977770012", 8);
        var c3B = Com(outra, "5511977770013", 9, horasSaida: 48);
        var c4B = Com(outra, "5511977770014", 3, horasSaida: 30, saidaFalhou: true);
        var todas = new[] { c1A, c2A, c3A, c4A, c1B, c2B, c3B, c4B };

        await using (var seed = fixture.CreateDbContext())
        {
            using var bypass = seed.UseRowLevelSecurityBypass();
            seed.Empresas.AddRange(empresa, outra);
            seed.AtendimentoConversas.AddRange(todas);
            seed.AtendimentoMensagens.AddRange(mensagens);
            await seed.SaveChangesAsync();
        }

        await using var db = fixture.CreateDbContext();
        using var bypassLista = db.UseRowLevelSecurityBypass();
        var lista = await new ConversaRepository(db).ListarVencidasParaEncerrarAsync(agora.AddHours(-24), agora.AddDays(-7), 1000);

        var ids = lista.Select(l => l.ConversaId).Where(id => todas.Any(t => t.Id == id)).ToList();
        ids.Should().BeEquivalentTo([c2A.Id, c3A.Id, c2B.Id, c3B.Id]);

        await using var dbA = fixture.CreateDbContext();
        dbA.SetMobileTenantContext(empresa.Id);
        var repoA = new ConversaRepository(dbA);
        (await repoA.ClienteFalouPorUltimoAsync(empresa.Id, c1A.Id)).Should().BeTrue();
        (await repoA.ClienteFalouPorUltimoAsync(empresa.Id, c3A.Id)).Should().BeFalse();
        (await repoA.ClienteFalouPorUltimoAsync(empresa.Id, c4A.Id)).Should().BeTrue("a saída que falhou não responde ao cliente");
        (await repoA.ClienteFalouPorUltimoAsync(outra.Id, c1B.Id)).Should().BeFalse("o tenant do escopo é a outra empresa");
    }

    [SkippableFact]
    public async Task AvisoAutomaticoEFalhaNaoContamComoUltimaPalavra()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponível");
        var agora = DateTime.UtcNow;
        var falaEm = agora.AddHours(-30);
        var empresa = Empresa.Criar("Ultima palavra", null);
        var conversa = Conversa.Abrir(empresa.Id, "5511988880021", falaEm.AddMinutes(-1));
        conversa.RegistrarEntrada(falaEm);
        conversa.RegistrarSaida(agora.AddHours(-2));
        var falhou = Mensagem.Saida(empresa.Id, conversa.Id, AutorMensagem.Dona, agora.AddHours(-1), TipoConteudoMensagem.Texto, "x", "wamid.falhou");
        falhou.AtualizarStatusEntrega(StatusMensagem.Falhou, "erro");
        var outraSemMensagem = Conversa.Abrir(empresa.Id, "5511988880022", falaEm);
        outraSemMensagem.RegistrarEntrada(falaEm);

        await using var db = fixture.CreateDbContext();
        using var bypass = db.UseRowLevelSecurityBypass();
        db.Empresas.Add(empresa);
        db.AtendimentoConversas.AddRange(conversa, outraSemMensagem);
        db.AtendimentoMensagens.AddRange(
            Mensagem.Entrada(empresa.Id, conversa.Id, falaEm, TipoConteudoMensagem.Texto, "oi"),
            Mensagem.Saida(empresa.Id, conversa.Id, AutorMensagem.Sistema, agora.AddHours(-2), TipoConteudoMensagem.Texto, "aviso", "wamid.aviso"),
            falhou);
        await db.SaveChangesAsync();
        await using var dbTenant = fixture.CreateDbContext();
        dbTenant.SetMobileTenantContext(empresa.Id);
        var repo = new ConversaRepository(dbTenant);

        var inbox = await repo.ListarInboxAsync(empresa.Id, null, null, null, 1, 10);

        inbox.Single(i => i.Id == conversa.Id).UltimaPalavraEm.Should().BeCloseTo(falaEm, TimeSpan.FromMilliseconds(1));
        inbox.Single(i => i.Id == outraSemMensagem.Id).UltimaPalavraEm.Should().BeNull();
        (await repo.ObterUltimaPalavraEmAsync(empresa.Id, conversa.Id)).Should().BeCloseTo(falaEm, TimeSpan.FromMilliseconds(1));
        // Só o relógio ignora o aviso. Quem falou por último continua sendo a loja, e vale o prazo das 24 h, não o dos 7 dias.
        (await repo.ClienteFalouPorUltimoAsync(empresa.Id, conversa.Id)).Should().BeFalse();
        var noAdmin = new ConversaRepository(db);
        (await noAdmin.ListarVencidasParaEncerrarAsync(agora.AddHours(-24), agora.AddDays(-7), 1000))
            .Select(l => l.ConversaId).Should().Contain(conversa.Id, "o relógio é o da fala, não o do aviso");
        (await noAdmin.ListarVencidasParaEncerrarAsync(falaEm.AddMinutes(-1), agora.AddDays(-7), 1000))
            .Select(l => l.ConversaId).Should().NotContain(conversa.Id, "a fala ainda está dentro do prazo");
    }

    [SkippableFact]
    public async Task LeituraTravadaDaConversaExigeOTenantDaEmpresa()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponível");
        var empresa = Empresa.Criar("Vencidas trava", null);
        var conversa = Conversa.Abrir(empresa.Id, "5511988880011", DateTime.UtcNow.AddHours(-30));
        await using (var seed = fixture.CreateDbContext())
        {
            using var bypass = seed.UseRowLevelSecurityBypass();
            seed.Empresas.Add(empresa);
            seed.AtendimentoConversas.Add(conversa);
            await seed.SaveChangesAsync();
        }

        // O job lista com bypass, mas encerra cada conversa num escopo com o tenant dela: o filtro do EF também vale aqui.
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(empresa.Id);
        var lida = await new ConversaRepository(db).ObterPorIdComLockAsync(empresa.Id, conversa.Id);

        lida.Should().NotBeNull();
    }
}
