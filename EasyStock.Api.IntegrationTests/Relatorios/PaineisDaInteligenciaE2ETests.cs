using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using EasyStock.Api.IntegrationTests.Mobile;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Enums;
using EasyStock.Domain.ValueObjects;
using EasyStock.Infra.Postgre.Data;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;

namespace EasyStock.Api.IntegrationTests.Relatorios;

/// <summary>
/// #3916: os endpoints dos painéis com lote de verdade, HTTP e Postgres reais. Os nomes conferidos aqui são os que a tela
/// lê; o outro lado do contrato está em <c>InteligenciaPaineisTests</c> (EasyStock.Web.UnitTests).
/// </summary>
public sealed class PaineisDaInteligenciaE2ETests(MobileE2EFixture fx) : IClassFixture<MobileE2EFixture>
{
    [SkippableFact]
    public async Task Paineis_devolvem_o_lote_com_os_campos_que_a_tela_le()
    {
        Skip.IfNot(fx.IsAvailable, "Docker indisponível");
        var (empresa, api) = await PrepararAsync();

        var parado = await PrimeiroAsync(api, $"/api/inteligencia/parados?empresaId={empresa}&diasSemMovimento=60&pageSize=10");
        parado.GetProperty("nomeProduto").GetString().Should().Be("Queijo 3916");
        parado.GetProperty("quantidadeAtual").GetDecimal().Should().Be(0.4m);
        parado.GetProperty("diasSemMovimento").GetInt32().Should().Be(70);
        parado.GetProperty("custoUnitario").GetDecimal().Should().Be(10m);

        var vencendo = await PrimeiroAsync(api, $"/api/inteligencia/proximo-vencimento?empresaId={empresa}&dias=30&pageSize=10");
        vencendo.GetProperty("nomeProduto").GetString().Should().Be("Queijo 3916");
        vencendo.GetProperty("quantidadeAtual").GetDecimal().Should().Be(0.4m);
        vencendo.GetProperty("dataVencimento").ValueKind.Should().Be(JsonValueKind.String);
        vencendo.GetProperty("diasAteVencimento").ValueKind.Should().Be(JsonValueKind.Number);
        vencendo.GetProperty("custoUnitario").GetDecimal().Should().Be(10m);

        var baixo = await PrimeiroAsync(api, $"/api/inteligencia/estoque-baixo?empresaId={empresa}&pageSize=10");
        baixo.GetProperty("nomeProduto").GetString().Should().StartWith("Queijo 3916");
        baixo.GetProperty("quantidadeAtual").GetDecimal().Should().Be(0.4m);
        baixo.GetProperty("limiteMinimo").ValueKind.Should().Be(JsonValueKind.Number);

        var sugestao = await PrimeiroAsync(api, $"/api/inteligencia/sugestao-reposicao?empresaId={empresa}&pageSize=10");
        sugestao.GetProperty("nomeProduto").GetString().Should().StartWith("Queijo 3916");
        sugestao.GetProperty("quantidadeAtual").GetDecimal().Should().Be(0.4m);
        sugestao.GetProperty("velocidadeSaidaDiaria").ValueKind.Should().Be(JsonValueKind.Number);
        sugestao.TryGetProperty("diasAteRuptura", out _).Should().BeTrue();

        var ruptura = await PrimeiroAsync(api, $"/api/inteligencia/projecao-ruptura?empresaId={empresa}&pageSize=5");
        ruptura.GetProperty("nomeProduto").GetString().Should().Be("Queijo 3916");
        ruptura.GetProperty("quantidadeAtual").GetDecimal().Should().Be(0.4m);
        ruptura.GetProperty("itemEstoqueId").GetGuid().Should().BeEmpty("a projeção é por produto, não por lote (#3931)");
    }

    [SkippableFact]
    public async Task Abrir_a_tela_tres_vezes_no_minuto_nao_esgota_a_cota()
    {
        Skip.IfNot(fx.IsAvailable, "Docker indisponível");
        var (empresa, api) = await PrepararAsync();
        string[] daTela = ["board", "estoque-baixo", "proximo-vencimento", "parados", "sugestao-reposicao", "projecao-ruptura"];

        foreach (var rota in Enumerable.Repeat(daTela, 3).SelectMany(r => r))
        {
            // Acima da cota a chamada fica na fila até a janela virar: o prazo curto a transforma em falha.
            using var prazo = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var resposta = await api.GetAsync($"/api/inteligencia/{rota}?empresaId={empresa}", prazo.Token);
            resposta.StatusCode.Should().Be(HttpStatusCode.OK, rota);
        }
    }

    private static async Task<JsonElement> PrimeiroAsync(HttpClient api, string rota)
    {
        var resposta = await api.GetAsync(rota);
        var corpo = await resposta.Content.ReadAsStringAsync();
        resposta.StatusCode.Should().Be(HttpStatusCode.OK, corpo);
        return JsonDocument.Parse(corpo).RootElement.GetProperty("data").EnumerateArray().Should().ContainSingle(corpo).Subject;
    }

    private async Task<(Guid Empresa, HttpClient Api)> PrepararAsync()
    {
        var (empresa, _) = await fx.SeedEmpresaELojaAsync();
        var agora = DateTime.UtcNow;
        using var scope = fx.Factory!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EasyStockDbContext>();
        using var bypass = db.UseRowLevelSecurityBypass();
        var usuario = Usuario.Criar("Paineis 3916", $"p3916-{Guid.NewGuid():N}@example.test", "sem-login-por-senha");
        var categoria = new Categoria { Id = Guid.NewGuid(), EmpresaId = empresa, Nome = "Frios", CriadoEm = agora, AlteradoEm = agora };
        var produto = new Produto
        {
            Id = Guid.NewGuid(), EmpresaId = empresa, CategoriaId = categoria.Id, Nome = "Queijo 3916",
            Tipo = TipoProduto.Fisico, Status = StatusProduto.Ativo, CriadoEm = agora, AlteradoEm = agora
        };
        db.AddRange(usuario, categoria, produto, new ItemEstoque
        {
            Id = Guid.NewGuid(), EmpresaId = empresa, ProdutoId = produto.Id,
            QuantidadeInicial = Quantidade.From(1m), QuantidadeAtual = Quantidade.From(0.4m), CustoUnitario = Dinheiro.FromDecimal(10m),
            Status = StatusItemEstoque.Ok, EntradaEm = agora.AddDays(-90), UltimaMovimentacaoEm = agora.AddDays(-70.5),
            ValidadeEm = Validade.From(agora.AddDays(5)), CriadoEm = agora, AlteradoEm = agora
        });
        await db.SaveChangesAsync();

        var api = fx.CreateClient();
        api.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Jwt(empresa, usuario.Id));
        return (empresa, api);
    }

    private static string Jwt(Guid empresa, Guid usuario)
    {
        var creds = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes("EasyStock-Test-SuperSecretKey-Min32Chars!!")), SecurityAlgorithms.HmacSha256);
        var claims = new List<Claim>
        {
            new("sub", usuario.ToString()),
            new("nivel", "Admin"),
            new("empresaId", empresa.ToString()),
            new("iat", DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(), ClaimValueTypes.Integer64),
        };
        var token = new JwtSecurityToken("EasyStock", "EasyStock", claims, expires: DateTime.UtcNow.AddMinutes(30), signingCredentials: creds);
        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}
