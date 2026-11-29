using System.Net;
using System.Text;
using System.Text.Json;
using EasyStock.Web.Models.Api;
using EasyStock.Web.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;

namespace EasyStock.Web.UnitTests.Services;

/// <summary>
/// #3507 (FR-06): o binder do MVC entrega campo apagado como null e a API lê null como "não mexe".
/// Na edição, os textos do formulário seguem como "" para limpar; na criação nada muda.
/// </summary>
public class CardapioServiceEdicaoTests
{
    private static readonly string[] TextosDoFormulario =
        ["categoriaTexto", "descricaoPublica", "ingredientes", "alergenos", "sugestaoMolho", "tempoPreparo", "pesoExibicao"];

    private static (CardapioService servico, CorpoHandler handler) Servico()
    {
        var handler = new CorpoHandler();
        var http = new HttpClient(handler) { BaseAddress = new Uri("http://api.test/") };
        return (new CardapioService(new ApiClient(http, NullLogger<ApiClient>.Instance)), handler);
    }

    /// <summary>O formulário como o binder entrega quando todos os textos foram apagados.</summary>
    private static CardapioItemFormApi Apagado() => new(
        ProdutoId: null, NomePublico: null, PrecoStorefront: null, CategoriaTexto: null, DescricaoPublica: null,
        Ingredientes: null, Alergenos: null, SugestaoMolho: null, TempoPreparo: null, PesoExibicao: null,
        Tag: null, Visivel: false, Opcoes: []);

    private static string? Texto(JsonElement corpo, string campo) =>
        corpo.TryGetProperty(campo, out var valor) ? valor.GetString() : null;

    [Fact]
    public async Task Editar_com_texto_apagado_envia_vazio_para_limpar()
    {
        var (servico, handler) = Servico();

        await servico.EditarAsync(Guid.NewGuid(), Apagado());

        var corpo = handler.Corpo();
        TextosDoFormulario.Where(c => Texto(corpo, c) != "").Should().BeEmpty("todo texto apagado segue como vazio");
    }

    [Fact]
    public async Task Editar_nao_inventa_valor_para_nome_nem_preco()
    {
        var (servico, handler) = Servico();

        await servico.EditarAsync(Guid.NewGuid(), Apagado());

        var corpo = handler.Corpo();
        Texto(corpo, "nomePublico").Should().BeNull();
        (corpo.TryGetProperty("precoStorefront", out var preco) && preco.ValueKind != JsonValueKind.Null).Should().BeFalse();
    }

    [Fact]
    public async Task Editar_mantem_o_texto_preenchido()
    {
        var (servico, handler) = Servico();

        await servico.EditarAsync(Guid.NewGuid(), Apagado() with { Alergenos = "Glúten, leite" });

        Texto(handler.Corpo(), "alergenos").Should().Be("Glúten, leite");
    }

    [Fact]
    public async Task Criar_continua_sem_enviar_vazio()
    {
        var (servico, handler) = Servico();

        await servico.CriarAsync(Apagado() with { NomePublico = "Lasanha" });

        var corpo = handler.Corpo();
        TextosDoFormulario.Where(c => Texto(corpo, c) is not null).Should().BeEmpty();
    }

    private sealed class CorpoHandler : HttpMessageHandler
    {
        private string? _corpo;

        public JsonElement Corpo() => JsonDocument.Parse(_corpo!).RootElement;

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            _corpo = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json")
            };
        }
    }
}
