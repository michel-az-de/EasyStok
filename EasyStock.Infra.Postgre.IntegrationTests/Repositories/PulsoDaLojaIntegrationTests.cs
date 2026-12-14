using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Domain.Sales;
using EasyStock.Infra.Postgre.Repositories;
using EasyStock.Infra.Postgre.Repositories.Atendimento;
using FluentAssertions;

namespace EasyStock.Infra.Postgre.IntegrationTests.Repositories;

/// <summary>#3746: os agregados do deck (próximo agendado, atrasados, clientes esperando) em Postgres real.</summary>
[Collection("PostgreSqlTestCollection")]
public sealed class PulsoDaLojaIntegrationTests(PostgreSqlDatabaseFixture fixture)
{
    private static readonly DateTime Agora = new(2026, 12, 12, 15, 0, 0, DateTimeKind.Utc);

    [SkippableFact]
    public async Task Pedidos_ProximoIgnoraPreOperacionalEAtrasado_AtrasadoSegueARegraExistente()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponível");
        var empresa = Empresa.Criar("Pulso A", null);
        var alheia = Empresa.Criar("Pulso B", null);

        Pedido P(Empresa e, string status, DateTime? agendado)
        {
            var p = Pedido.Criar(e.Id);
            p.Status = status;
            p.AgendadoParaEm = agendado;
            return p;
        }

        await using (var seed = fixture.CreateDbContext())
        {
            using var bypass = seed.UseRowLevelSecurityBypass();
            seed.Empresas.AddRange(empresa, alheia);
            seed.Pedidos.AddRange(
                P(empresa, StatusPedidoMapper.Aguardando, Agora.AddHours(5)),
                P(empresa, StatusPedidoMapper.AprovadoBaba, Agora.AddHours(2)),           // o próximo
                P(empresa, StatusPedidoMapper.AguardandoAprovacaoBaba, Agora.AddHours(1)), // pré-operacional
                P(empresa, StatusPedidoMapper.Rascunho, Agora.AddMinutes(30)),             // pré-operacional
                P(empresa, StatusPedidoMapper.Entregue, Agora.AddMinutes(20)),             // não aberto
                P(empresa, StatusPedidoMapper.Aguardando, null),                           // sem hora marcada
                P(empresa, StatusPedidoMapper.Aguardando, Agora.AddDays(-1)),              // atrasado, não é "próximo"
                P(empresa, StatusPedidoMapper.Preparando, Agora.AddHours(-1)),             // atrasado
                P(empresa, StatusPedidoMapper.Cancelado, Agora.AddDays(-2)),               // fora da regra de atraso
                P(empresa, StatusPedidoMapper.AguardandoPagamento, Agora.AddDays(-2)),     // não pago: não é atraso de operação
                P(empresa, StatusPedidoMapper.AguardandoAprovacaoBaba, Agora.AddHours(-3)),
                P(empresa, StatusPedidoMapper.Rascunho, Agora.AddHours(-4)),
                P(alheia, StatusPedidoMapper.Aguardando, Agora.AddMinutes(10)),            // tenant alheio
                P(alheia, StatusPedidoMapper.Aguardando, Agora.AddDays(-1)));
            await seed.SaveChangesAsync();
        }

        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(empresa.Id);
        var pulso = await new PedidoRepository(db).ObterPulsoAsync(empresa.Id, Agora);

        // Contexto da outra empresa pedindo os números desta: o filtro global esconde tudo, e o EmpresaId explícito
        // do WHERE é o que impede de somar as linhas da própria alheia.
        await using var comoAlheia = fixture.CreateDbContext();
        comoAlheia.SetMobileTenantContext(alheia.Id);
        (await new PedidoRepository(comoAlheia).ObterPulsoAsync(empresa.Id, Agora))
            .Should().Be(new EasyStock.Application.Ports.Output.Persistence.PulsoDePedidos(null, 0));

        pulso.ProximoAgendadoEm.Should().Be(Agora.AddHours(2));
        pulso.Atrasados.Should().Be(2);

        var vazio = await new PedidoRepository(db).ObterPulsoAsync(Guid.NewGuid(), Agora);
        vazio.Should().Be(new EasyStock.Application.Ports.Output.Persistence.PulsoDePedidos(null, 0));
    }

    [SkippableFact]
    public async Task Conversas_ContaAssumidaComClienteEsperandoOuSemDona_ENaoOutrasSituacoesNemTenantAlheio()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponível");
        var empresa = Guid.NewGuid();
        var alheia = Guid.NewGuid();
        var ana = Guid.NewGuid();

        Conversa Nova(Guid e, string fone, int min) => Conversa.Abrir(e, fone, Agora.AddMinutes(-min - 20));
        Mensagem Entrada(Guid e, Conversa c, int min) =>
            Mensagem.Entrada(e, c.Id, Agora.AddMinutes(-min), TipoConteudoMensagem.Texto, "oi", externoId: $"wamid.in.{Guid.NewGuid():N}");
        Mensagem Saida(Guid e, Conversa c, int min) =>
            Mensagem.Saida(e, c.Id, AutorMensagem.Agente, Agora.AddMinutes(-min), TipoConteudoMensagem.Texto, "ola", externoId: $"wamid.out.{Guid.NewGuid():N}");

        // cliente falou por último, com dona: entra, espera desde a mensagem dela
        var esperando = Nova(empresa, "5511977770001", 50);
        esperando.Assumir(Agora.AddMinutes(-50), ana); esperando.RegistrarEntrada(Agora.AddMinutes(-50));
        // a dona respondeu por último: não entra
        var respondida = Nova(empresa, "5511977770002", 40);
        respondida.Assumir(Agora.AddMinutes(-40), ana); respondida.RegistrarEntrada(Agora.AddMinutes(-40)); respondida.RegistrarSaida(Agora.AddMinutes(-30));
        // assumida sem dona, a última palavra é nossa: entra, desde a última mensagem da conversa
        var semDona = Nova(empresa, "5511977770003", 35);
        semDona.Escalar(Agora.AddMinutes(-40), "pediu humano"); semDona.RegistrarSaida(Agora.AddMinutes(-35));
        // encerrada não entra; conversa nova sem dona com cliente esperando entra (não há mais modo automático)
        var encerrada = Nova(empresa, "5511977770004", 60);
        encerrada.Assumir(Agora.AddMinutes(-60), ana); encerrada.RegistrarEntrada(Agora.AddMinutes(-60)); encerrada.Encerrar(Agora.AddMinutes(-5));
        var novaSemDona = Nova(empresa, "5511977770005", 90);
        novaSemDona.RegistrarEntrada(Agora.AddMinutes(-90));
        // tenant alheio, mais antigo: não entra nem puxa o "desde"
        var daAlheia = Nova(alheia, "5511977770006", 120);
        daAlheia.Assumir(Agora.AddMinutes(-120), ana); daAlheia.RegistrarEntrada(Agora.AddMinutes(-120));
        var daAlheiaSemDona = Nova(alheia, "5511977770007", 130);
        daAlheiaSemDona.Escalar(Agora.AddMinutes(-130), "pediu humano"); daAlheiaSemDona.RegistrarSaida(Agora.AddMinutes(-125));

        await using (var seed = fixture.CreateDbContext())
        {
            seed.SetMobileTenantContext(empresa);
            seed.AtendimentoConversas.AddRange(esperando, respondida, semDona, encerrada, novaSemDona);
            seed.AtendimentoMensagens.AddRange(
                Entrada(empresa, esperando, 50), Entrada(empresa, respondida, 40), Saida(empresa, respondida, 30),
                Saida(empresa, semDona, 35), Entrada(empresa, encerrada, 60), Entrada(empresa, novaSemDona, 90));
            await seed.SaveChangesAsync();
        }
        await using (var seedAlheia = fixture.CreateDbContext())
        {
            seedAlheia.SetMobileTenantContext(alheia);
            seedAlheia.AtendimentoConversas.AddRange(daAlheia, daAlheiaSemDona);
            seedAlheia.AtendimentoMensagens.AddRange(Entrada(alheia, daAlheia, 120), Saida(alheia, daAlheiaSemDona, 125));
            await seedAlheia.SaveChangesAsync();
        }

        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(empresa);
        var r = await new ConversaRepository(db).ContarAguardandoAtendimentoAsync(empresa);

        r.Quantidade.Should().Be(3);
        r.Desde.Should().Be(Agora.AddMinutes(-90), "a mais antiga é a conversa nova sem dona com o cliente esperando");

        await using var comoAlheia = fixture.CreateDbContext();
        comoAlheia.SetMobileTenantContext(alheia);
        (await new ConversaRepository(comoAlheia).ContarAguardandoAtendimentoAsync(empresa))
            .Should().Be(new EasyStock.Application.Ports.Output.Persistence.Atendimento.ConversasAguardando(0, null), "o EmpresaId do WHERE vale além do filtro global");

        var vazio = await new ConversaRepository(db).ContarAguardandoAtendimentoAsync(Guid.NewGuid());
        vazio.Should().Be(new EasyStock.Application.Ports.Output.Persistence.Atendimento.ConversasAguardando(0, null));
    }

    [SkippableFact]
    public async Task Conversas_SemDonaMaisAntiga_DesdeEhAUltimaMensagemDaConversa()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponível");
        var empresa = Guid.NewGuid();
        var ana = Guid.NewGuid();

        // sem dona, nossa mensagem foi a última (-80), mas a conversa mexeu depois (escalada em -70): Desde é UltimaMensagemEm
        var semDona = Conversa.Abrir(empresa, "5511977771001", Agora.AddMinutes(-100));
        semDona.RegistrarSaida(Agora.AddMinutes(-80));
        semDona.Escalar(Agora.AddMinutes(-70), "pediu humano");
        var esperando = Conversa.Abrir(empresa, "5511977771002", Agora.AddMinutes(-60));
        esperando.Assumir(Agora.AddMinutes(-50), ana); esperando.RegistrarEntrada(Agora.AddMinutes(-50));

        await using (var seed = fixture.CreateDbContext())
        {
            seed.SetMobileTenantContext(empresa);
            seed.AtendimentoConversas.AddRange(semDona, esperando);
            seed.AtendimentoMensagens.AddRange(
                Mensagem.Saida(empresa, semDona.Id, AutorMensagem.Agente, Agora.AddMinutes(-80), TipoConteudoMensagem.Texto, "ola", externoId: $"wamid.out.{Guid.NewGuid():N}"),
                Mensagem.Entrada(empresa, esperando.Id, Agora.AddMinutes(-50), TipoConteudoMensagem.Texto, "oi", externoId: $"wamid.in.{Guid.NewGuid():N}"));
            await seed.SaveChangesAsync();
        }

        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(empresa);
        var r = await new ConversaRepository(db).ContarAguardandoAtendimentoAsync(empresa);

        r.Quantidade.Should().Be(2);
        r.Desde.Should().Be(Agora.AddMinutes(-70), "a sem dona é a mais antiga e a data dela é a UltimaMensagemEm");
    }

    [SkippableFact]
    public async Task Conversas_ClienteEsperando_DesdeEhAEntradaMesmoComMensagemPosteriorIgnorada()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponível");
        var empresa = Guid.NewGuid();

        // com dona; a cliente falou em -50 e uma resposta nossa ainda pendente (a última palavra ignora) mexeu na conversa em -20
        var conversa = Conversa.Abrir(empresa, "5511977772001", Agora.AddMinutes(-60));
        conversa.Assumir(Agora.AddMinutes(-55), Guid.NewGuid());
        conversa.RegistrarEntrada(Agora.AddMinutes(-50));
        conversa.RegistrarSaida(Agora.AddMinutes(-20));

        await using (var seed = fixture.CreateDbContext())
        {
            seed.SetMobileTenantContext(empresa);
            seed.AtendimentoConversas.Add(conversa);
            seed.AtendimentoMensagens.AddRange(
                Mensagem.Entrada(empresa, conversa.Id, Agora.AddMinutes(-50), TipoConteudoMensagem.Texto, "oi", externoId: $"wamid.in.{Guid.NewGuid():N}"),
                Mensagem.Saida(empresa, conversa.Id, AutorMensagem.Agente, Agora.AddMinutes(-20), TipoConteudoMensagem.Texto, "ola", externoId: null));
            await seed.SaveChangesAsync();
        }

        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(empresa);
        var r = await new ConversaRepository(db).ContarAguardandoAtendimentoAsync(empresa);

        r.Quantidade.Should().Be(1);
        r.Desde.Should().Be(Agora.AddMinutes(-50), "a espera conta da entrada da cliente, não da mensagem pendente que a última palavra ignora");
    }
}
