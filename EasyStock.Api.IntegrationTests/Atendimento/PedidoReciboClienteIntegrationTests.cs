using System.Net;
using System.Text.Json;
using EasyStock.Application.Ports.Output.Atendimento;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Domain.Sales;
using EasyStock.Domain.ValueObjects;
using EasyStock.Infra.Postgre.Data;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using NSubstitute;

namespace EasyStock.Api.IntegrationTests.Atendimento;

public sealed partial class PedidoConversaConcorrenciaTests
{
    /// <summary>#3538: a rota do recibo precisa de módulo (sem ele a API não sobe) e das dependências registradas.</summary>
    [SkippableFact]
    public async Task Recibo_ApiSobeEPedidoInexistenteRespondeNaoEncontrado()
    {
        Skip.If(!_isAvailable, "Docker/PostgreSQL unavailable");
        await using var factory = CriarFactory(Provedor(new()));
        using var client = factory.CreateClient();
        await SemearAsync(factory);

        using var resposta = await client.PostAsync($"/api/pedidos/{Guid.NewGuid()}/recibo-cliente", null);

        resposta.StatusCode.Should().Be(HttpStatusCode.NotFound, await resposta.Content.ReadAsStringAsync());
    }

    [SkippableFact]
    public async Task Recibo_EnviaOPdfUmaVezERegistraNaConversa()
    {
        Skip.If(!_isAvailable, "Docker/PostgreSQL unavailable");
        var canal = CanalDoRecibo();
        await using var origem = CriarFactory(Provedor(new()));
        var factory = ComCanalDoRecibo(origem, canal);
        using var client = factory.CreateClient();
        var c = await SemearAsync(factory);
        var pedidoId = await SemearPedidoDoReciboAsync(factory, c.ClienteId, c.ConversaId);

        var primeiro = (await PedirRecibo(client, pedidoId, HttpStatusCode.OK)).GetProperty("data");
        var segundo = (await PedirRecibo(client, pedidoId, HttpStatusCode.OK)).GetProperty("data");

        primeiro.GetProperty("situacao").GetString().Should().Be("enviado");
        primeiro.GetProperty("pdfEnviado").GetBoolean().Should().BeTrue();
        primeiro.GetProperty("conversaId").GetGuid().Should().Be(c.ConversaId);
        segundo.GetProperty("situacao").GetString().Should().Be("ja_enviado");
        EnviosNoCanal(canal).Should().Be(1);
        await canal.Received(1).EnviarDocumentoAsync("5511999998888",
            Arg.Is<string>(url => url.StartsWith("https://loja.exemplo/")), Arg.Any<string>(),
            Arg.Is<string?>(legenda => legenda!.Contains("Aqui é da loja SF Conversa.")), Arg.Any<CancellationToken>());
        (await ReservasDoRecibo(factory, pedidoId)).Should().Be(1);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
        using var semRls = db.UseRowLevelSecurityBypass();
        (await db.AtendimentoMensagens.IgnoreQueryFilters()
            .CountAsync(m => m.ConversaId == c.ConversaId && m.ExternoId == "wamid.recibo")).Should().Be(1);
    }

    /// <summary>
    /// O pedido fica travado por fora até os dois cliques estarem esperando no banco: os dois já passaram pela
    /// conferência sem trava, e só a reserva feita com o pedido travado impede o segundo envio.
    /// </summary>
    [SkippableFact]
    public async Task Recibo_CliqueDuploConcorrenteEnviaUmaVezSo()
    {
        Skip.If(!_isAvailable, "Docker/PostgreSQL unavailable");
        var canal = CanalDoRecibo();
        await using var origem = CriarFactory(Provedor(new()));
        var factory = ComCanalDoRecibo(origem, canal);
        using var client = factory.CreateClient();
        var c = await SemearAsync(factory);
        var pedidoId = await SemearPedidoDoReciboAsync(factory, c.ClienteId, c.ConversaId);

        await using var conexao = new NpgsqlConnection(_pg!.GetConnectionString());
        await conexao.OpenAsync();
        await using var tx = await conexao.BeginTransactionAsync();
        await using (var travar = new NpgsqlCommand(@"SELECT ""Id"" FROM pedidos WHERE ""Id"" = @id FOR UPDATE", conexao, tx))
        {
            travar.Parameters.AddWithValue("id", pedidoId);
            (await travar.ExecuteScalarAsync()).Should().Be(pedidoId);
        }

        Task<JsonElement>[] cliques =
            [PedirRecibo(client, pedidoId, HttpStatusCode.OK), PedirRecibo(client, pedidoId, HttpStatusCode.OK)];
        try
        {
            await AguardarNaTravaAsync(cliques);
        }
        finally
        {
            await tx.RollbackAsync();
        }

        var situacoes = (await Task.WhenAll(cliques))
            .Select(r => r.GetProperty("data").GetProperty("situacao").GetString()).ToList();
        EnviosNoCanal(canal).Should().Be(1, "o clique duplo não manda o segundo recibo");
        situacoes.Should().ContainSingle(x => x == "enviado");
        situacoes.Should().ContainSingle(x => x == "em_andamento" || x == "ja_enviado");
        (await ReservasDoRecibo(factory, pedidoId)).Should().Be(1);
    }

    [SkippableFact]
    public async Task Recibo_SemCelularOuEmRascunhoRecusaComCodigoEMotivo()
    {
        Skip.If(!_isAvailable, "Docker/PostgreSQL unavailable");
        var canal = CanalDoRecibo();
        await using var origem = CriarFactory(Provedor(new()));
        var factory = ComCanalDoRecibo(origem, canal);
        using var client = factory.CreateClient();
        var c = await SemearAsync(factory);
        var pedidoId = await SemearPedidoDoReciboAsync(factory, c.ClienteId, c.ConversaId);
        async Task Ajustar(Action<Cliente, Pedido> mudar)
        {
            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
            db.SetMobileTenantContext(EmpresaId);
            mudar(await db.Clientes.SingleAsync(x => x.Id == c.ClienteId), await db.Pedidos.SingleAsync(x => x.Id == pedidoId));
            await db.SaveChangesAsync();
        }

        await Ajustar((cliente, _) => cliente.Telefone = "1133334444");
        var semCelular = (await PedirRecibo(client, pedidoId, HttpStatusCode.Conflict)).GetProperty("error");
        await Ajustar((cliente, pedido) =>
        {
            cliente.Telefone = "11999998888";
            pedido.Status = StatusPedidoMapper.Rascunho;
        });
        var rascunho = (await PedirRecibo(client, pedidoId, HttpStatusCode.Conflict)).GetProperty("error");

        semCelular.GetProperty("code").GetString().Should().Be("sem_celular");
        semCelular.GetProperty("message").GetString().Should().Contain("celular válido");
        rascunho.GetProperty("code").GetString().Should().Be("pedido_rascunho");
        rascunho.GetProperty("message").GetString().Should().Contain("rascunho");
        EnviosNoCanal(canal).Should().Be(0);
        (await ReservasDoRecibo(factory, pedidoId)).Should().Be(0);
    }

    [SkippableFact]
    public async Task Recibo_PedidoDeOutraEmpresaRespondeNaoEncontrado()
    {
        Skip.If(!_isAvailable, "Docker/PostgreSQL unavailable");
        var canal = CanalDoRecibo();
        await using var origem = CriarFactory(Provedor(new()));
        var factory = ComCanalDoRecibo(origem, canal);
        using var client = factory.CreateClient();
        await SemearAsync(factory);
        var empresa = Empresa.Criar("Recibo de outra empresa", null);
        var cliente = Cliente.Criar(empresa.Id, "Cadastro alheio");
        cliente.Telefone = "11988887777";
        var alheio = Pedido.Criar(empresa.Id, cliente);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
            using var semRls = db.UseRowLevelSecurityBypass();
            db.AddRange(empresa, cliente, alheio);
            await db.SaveChangesAsync();
        }

        await PedirRecibo(client, alheio.Id, HttpStatusCode.NotFound);

        EnviosNoCanal(canal).Should().Be(0);
        (await ReservasDoRecibo(factory, alheio.Id)).Should().Be(0);
    }

    private static ICanalMensageria CanalDoRecibo()
    {
        var canal = Substitute.For<ICanalMensageria>();
        canal.Canal.Returns(CanalConversa.WhatsApp);
        canal.EnviarDocumentoAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(),
            Arg.Any<CancellationToken>()).Returns("wamid.recibo");
        return canal;
    }

    /// <summary>Nenhum WhatsApp real: os adaptadores saem e entra o dublê, com URL pública para o PDF.</summary>
    private static WebApplicationFactory<Program> ComCanalDoRecibo(WebApplicationFactory<Program> origem, ICanalMensageria canal) =>
        origem.WithWebHostBuilder(b =>
        {
            b.ConfigureAppConfiguration((_, cfg) => cfg.AddInMemoryCollection(
                new Dictionary<string, string?> { ["App:BaseUrl"] = "https://loja.exemplo" }));
            b.ConfigureTestServices(s =>
            {
                foreach (var d in s.Where(d => d.ServiceType == typeof(ICanalMensageria)).ToList()) s.Remove(d);
                s.AddSingleton(canal);
            });
        });

    private static async Task<Guid> SemearPedidoDoReciboAsync(WebApplicationFactory<Program> factory, Guid clienteId, Guid conversaId)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
        db.SetMobileTenantContext(EmpresaId);
        var cliente = await db.Clientes.SingleAsync(x => x.Id == clienteId);
        cliente.Ativo = true; // a semente comum nasce desativada, e cadastro desativado não recebe recibo
        var pedido = Pedido.Criar(EmpresaId, cliente, origem: "whatsapp");
        pedido.ClienteId = clienteId;
        pedido.Total = Dinheiro.FromDecimal(60m);
        db.Pedidos.Add(pedido);
        // Dentro da janela de 24 h o recibo vai direto pelo canal.
        (await db.AtendimentoConversas.SingleAsync(x => x.Id == conversaId)).RegistrarEntrada(DateTime.UtcNow);
        await db.SaveChangesAsync();
        return pedido.Id;
    }

    private static async Task<JsonElement> PedirRecibo(HttpClient client, Guid pedidoId, HttpStatusCode esperado)
    {
        using var resposta = await client.PostAsync($"/api/pedidos/{pedidoId}/recibo-cliente", null);
        var texto = await resposta.Content.ReadAsStringAsync();
        resposta.StatusCode.Should().Be(esperado, "a resposta foi {0}", texto);
        using var json = JsonDocument.Parse(texto);
        return json.RootElement.Clone();
    }

    private async Task AguardarNaTravaAsync(IReadOnlyCollection<Task> cliques)
    {
        await using var observador = new NpgsqlConnection(_pg!.GetConnectionString());
        await observador.OpenAsync();
        await using var contar = new NpgsqlCommand(
            "SELECT count(*)::int FROM pg_stat_activity WHERE datname = current_database() " +
            "AND cardinality(pg_blocking_pids(pid)) > 0", observador);
        var limite = DateTime.UtcNow.AddSeconds(30);
        while ((int)(await contar.ExecuteScalarAsync())! < cliques.Count)
        {
            cliques.Should().NotContain(t => t.IsCompleted, "os dois cliques têm de esperar a trava do pedido");
            DateTime.UtcNow.Should().BeBefore(limite, "os dois cliques têm de chegar à trava");
            await Task.Delay(100);
        }
    }

    private static int EnviosNoCanal(ICanalMensageria canal) =>
        canal.ReceivedCalls().Count(x => x.GetMethodInfo().Name.StartsWith("Enviar", StringComparison.Ordinal));

    private static async Task<int> ReservasDoRecibo(WebApplicationFactory<Program> factory, Guid pedidoId)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
        using var semRls = db.UseRowLevelSecurityBypass();
        return await db.Set<PedidoEvento>().IgnoreQueryFilters()
            .CountAsync(e => e.PedidoId == pedidoId && e.Tipo == "recibo_cliente");
    }
}
