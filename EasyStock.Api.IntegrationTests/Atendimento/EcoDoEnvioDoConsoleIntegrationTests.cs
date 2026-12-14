using System.Net.Http.Json;
using EasyStock.Application.Ports.Output.Atendimento;
using EasyStock.Application.UseCases.Atendimento.Webhook;
using EasyStock.Application.UseCases.FeatureFlags;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Infra.Postgre.Data;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace EasyStock.Api.IntegrationTests.Atendimento;

// #3778: o eco do próprio envio (WPPConnect devolve o mesmo id pelo webhook) disputa o índice único do ExternoId com o registro do console.
public sealed partial class PedidoConversaConcorrenciaTests
{
    private const string TelefoneDoEco = "5511999998888";

    [SkippableFact]
    public async Task EcoDoEnvio_ChegaAntesDoRegistroDoConsole_FicaUmaLinhaDaAtendenteEOEnvioResponde200()
    {
        Skip.If(!_isAvailable, "Docker/PostgreSQL unavailable");
        var wamid = "wpp:sessao:" + Guid.NewGuid().ToString("N");
        WebApplicationFactory<Program>? ativa = null;
        var cloud = CanalQueDevolve(wamid, () => EcoAsync(ativa!, wamid, "Oi, tudo bem?"));
        var (factory, conversaId) = await FabricaComEcoAsync(cloud);
        ativa = factory;
        await using var _ = factory;

        using var resposta = await factory.CreateClient().PostAsJsonAsync(RotaDoEco(conversaId), new { texto = "Oi, tudo bem?" });

        resposta.EnsureSuccessStatusCode();
        var linhas = await LinhasDoEcoAsync(factory, wamid);
        var linha = linhas.Should().ContainSingle().Subject;
        linha.Autor.Should().Be(AutorMensagem.Atendente);
        linha.EnviadaPorUsuarioId.Should().Be(UsuarioId);
        using var json = System.Text.Json.JsonDocument.Parse(await resposta.Content.ReadAsStringAsync());
        json.RootElement.GetProperty("data").GetProperty("id").GetGuid().Should().Be(linha.Id, "a tela reage e apaga por este id");
    }

    [SkippableFact]
    public async Task EcoDoEnvio_ChegaDepoisDoRegistroDoConsole_NadaMuda()
    {
        Skip.If(!_isAvailable, "Docker/PostgreSQL unavailable");
        var wamid = "wpp:sessao:" + Guid.NewGuid().ToString("N");
        var cloud = CanalQueDevolve(wamid, () => Task.CompletedTask);
        var (factory, conversaId) = await FabricaComEcoAsync(cloud);
        await using var _ = factory;

        using var resposta = await factory.CreateClient().PostAsJsonAsync(RotaDoEco(conversaId), new { texto = "Oi, tudo bem?" });
        resposta.EnsureSuccessStatusCode();
        var antes = (await LinhasDoEcoAsync(factory, wamid)).Single();

        (await EcoAsync(factory, wamid, "Oi, tudo bem?")).Should().BeTrue();

        var linhas = await LinhasDoEcoAsync(factory, wamid);
        var depois = linhas.Should().ContainSingle().Subject;
        depois.Id.Should().Be(antes.Id);
        depois.Autor.Should().Be(AutorMensagem.Atendente);
    }

    [SkippableFact]
    public async Task Eco_DeMensagemEscritaNoCelular_GravaComoDona()
    {
        Skip.If(!_isAvailable, "Docker/PostgreSQL unavailable");
        var wamid = "wpp:sessao:" + Guid.NewGuid().ToString("N");
        var (factory, _) = await FabricaComEcoAsync(CanalQueDevolve(wamid, () => Task.CompletedTask));
        await using var __ = factory;

        (await EcoAsync(factory, wamid, "Escrito no celular")).Should().BeTrue();

        var linha = (await LinhasDoEcoAsync(factory, wamid)).Should().ContainSingle().Subject;
        linha.Autor.Should().Be(AutorMensagem.Dona);
        linha.Texto.Should().Be("Escrito no celular");
        linha.EnviadaPorUsuarioId.Should().BeNull();
    }

    [SkippableFact]
    public async Task EcoDoEnvio_ConferidoAntesDaTrava_ReconfereComElaENaoDuplica()
    {
        Skip.If(!_isAvailable, "Docker/PostgreSQL unavailable");
        var wamid = "wpp:sessao:" + Guid.NewGuid().ToString("N");
        var (factory, conversaId) = await FabricaComEcoAsync(CanalQueDevolve(wamid, () => Task.CompletedTask));
        await using var _ = factory;
        var travada = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var soltar = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        // O console segura a trava da conversa com a saída já gravada, como no meio do RegistrarAsync.
        var console = Task.Run(async () =>
        {
            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
            db.SetMobileTenantContext(EmpresaId);
            var conversas = scope.ServiceProvider.GetRequiredService<EasyStock.Application.Ports.Output.Persistence.Atendimento.IConversaRepository>();
            await scope.ServiceProvider.GetRequiredService<EasyStock.Application.Ports.Output.Persistence.IUnitOfWork>()
                .ExecuteInTransactionSemRetryAsync<bool>(async ct =>
                {
                    await conversas.ObterPorIdComLockAsync(EmpresaId, conversaId, ct);
                    var saida = Mensagem.Saida(EmpresaId, conversaId, AutorMensagem.Atendente, DateTime.UtcNow,
                        TipoConteudoMensagem.Texto, "Oi, tudo bem?", wamid);
                    saida.RegistrarEnviadaPor(UsuarioId);
                    await conversas.AddMensagemAsync(saida, ct);
                    await db.SaveChangesAsync(ct);
                    travada.SetResult();
                    await soltar.Task;
                    return true;
                });
        });
        await travada.Task.WaitAsync(TimeSpan.FromSeconds(30));

        // O eco confere o wamid (nada gravado ainda), pede a trava e fica na fila dela.
        var eco = Task.Run(() => EcoAsync(factory, wamid, "Oi, tudo bem?"));
        await EsperarFilaNaTravaAsync(factory);
        soltar.SetResult();
        await console;

        (await eco).Should().BeTrue();
        var linha = (await LinhasDoEcoAsync(factory, wamid)).Should().ContainSingle().Subject;
        linha.Autor.Should().Be(AutorMensagem.Atendente);
    }

    // Sinal do banco, não relógio: espera até existir uma sessão aguardando lock concedido a outra.
    private static async Task EsperarFilaNaTravaAsync(WebApplicationFactory<Program> factory)
    {
        using var limite = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (true)
        {
            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
            var espera = await db.Database.SqlQueryRaw<long>("select count(*)::bigint as \"Value\" from pg_stat_activity "
                + "where datname = current_database() and cardinality(pg_blocking_pids(pid)) > 0").SingleAsync(limite.Token);
            if (espera > 0) return;
            await Task.Yield();
        }
    }

    private static string RotaDoEco(Guid conversaId) => $"/api/atendimento/conversas/{conversaId}/mensagens";

    // O envio só devolve o id depois de rodar o gancho: o eco entra exatamente entre o retorno do canal e o registro.
    private static IWhatsAppCloudClient CanalQueDevolve(string wamid, Func<Task> aoEnviar)
    {
        var cloud = Substitute.For<IWhatsAppCloudClient>();
        cloud.EnviarTextoAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(async _ =>
            {
                await aoEnviar();
                return new EnvioWhatsAppResult(wamid);
            });
        return cloud;
    }

    private async Task<(WebApplicationFactory<Program> Factory, Guid ConversaId)> FabricaComEcoAsync(IWhatsAppCloudClient cloud)
    {
        var factory = CriarFactory(Provedor(new())).WithWebHostBuilder(b =>
            b.ConfigureTestServices(s => s.AddSingleton(cloud)));
        factory.UseKestrel(0);
        var cenario = await SemearAsync(factory);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
        db.SetMobileTenantContext(EmpresaId);
        db.TenantFeatureFlags.Add(TenantFeatureFlag.Criar(EmpresaId, FeatureCatalogo.ModuloAtendimento, true, "teste@local.invalid"));
        // Dentro da janela de 24 h: o cliente falou e a conversa está assumida.
        var agora = DateTime.UtcNow;
        var conversa = await db.AtendimentoConversas.SingleAsync(c => c.Id == cenario.ConversaId);
        conversa.RegistrarEntrada(agora);
        conversa.Assumir(agora, UsuarioId);
        db.AtendimentoMensagens.Add(Mensagem.Entrada(EmpresaId, conversa.Id, agora,
            TipoConteudoMensagem.Texto, "Oi", "wamid.eco.entrada." + Guid.NewGuid().ToString("N")));
        await db.SaveChangesAsync();
        return (factory, cenario.ConversaId);
    }

    private static async Task<bool> EcoAsync(WebApplicationFactory<Program> factory, string wamid, string texto)
    {
        using var scope = factory.Services.CreateScope();
        var eco = new EcoWhatsApp(TelefoneDoEco, wamid, DateTimeOffset.UtcNow, "text", texto, null, null);
        var entrada = new EntradaWhatsApp("pnid-eco", "{}", [], [], [], [eco]);
        return await scope.ServiceProvider.GetRequiredService<ProcessarEventoWhatsAppUseCase>()
            .ExecuteNormalizadoAsync(new EventoWhatsApp([entrada]), EmpresaId);
    }

    private static async Task<List<Mensagem>> LinhasDoEcoAsync(WebApplicationFactory<Program> factory, string wamid)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
        db.SetMobileTenantContext(EmpresaId);
        using var bypass = db.UseRowLevelSecurityBypass();
        return await db.AtendimentoMensagens.AsNoTracking().Where(m => m.ExternoId == wamid).ToListAsync();
    }
}
