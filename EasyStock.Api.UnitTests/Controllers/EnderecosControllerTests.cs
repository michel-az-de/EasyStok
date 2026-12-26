using System.Security.Claims;
using System.Text.Json;
using System.Threading.RateLimiting;
using EasyStock.Api.Authorization;
using EasyStock.Api.Configuration;
using EasyStock.Api.Controllers;
using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Lookup;
using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Application.UseCases.Atendimento.Endereco;
using EasyStock.Domain.Enums;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace EasyStock.Api.UnitTests.Controllers;

/// <summary>#4043: GET api/enderecos/sugestoes, contrato lido pelo console.</summary>
public class EnderecosControllerTests
{
    private readonly Guid _empresaId = Guid.NewGuid();
    private readonly ISugestaoEnderecoClient _busca = Substitute.For<ISugestaoEnderecoClient>();

    private EnderecosController Controller()
    {
        var usuario = Substitute.For<ICurrentUserAccessor>();
        usuario.Nivel.Returns(NivelAcesso.Operador);
        usuario.EmpresaId.Returns(_empresaId);
        return new EnderecosController(
            new SugerirEnderecosUseCase(Substitute.For<IStorefrontRepository>(), _busca), usuario)
        { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() } };
    }

    [Fact]
    public async Task Devolve_data_em_camelCase()
    {
        _busca.PorTextoAsync("rua augusta", null, Arg.Any<CancellationToken>())
            .Returns(new SugestoesDeEndereco([new SugestaoEndereco("Rua Augusta", "1500", "Consolação", "São Paulo", "SP", "01304001", -23.55, -46.65)]));

        var resposta = await Controller().Sugestoes("rua augusta", null);

        var json = Json(resposta);
        json.GetProperty("meta").GetProperty("indisponivel").GetBoolean().Should().BeFalse();
        var item = json.GetProperty("data")[0];
        item.EnumerateObject().Select(p => p.Name).Should().Equal(
            "logradouro", "numero", "bairro", "cidade", "estado", "cep", "lat", "lng", "origem");
        item.GetProperty("estado").GetString().Should().Be("SP");
        item.GetProperty("origem").GetString().Should().Be("busca");
    }

    [Fact]
    public async Task Provedor_fora_do_ar_responde_200_com_o_sinal_no_meta()
    {
        _busca.PorTextoAsync("rua augusta", null, Arg.Any<CancellationToken>()).Returns(SugestoesDeEndereco.ForaDoAr);

        var json = Json(await Controller().Sugestoes("rua augusta", null));

        json.GetProperty("data").GetArrayLength().Should().Be(0);
        json.GetProperty("meta").GetProperty("indisponivel").GetBoolean().Should().BeTrue();
    }

    private static JsonElement Json(IActionResult resposta)
    {
        var corpo = resposta.Should().BeOfType<OkObjectResult>().Subject.Value!;
        return JsonSerializer.SerializeToElement(corpo, corpo.GetType(), new JsonSerializerOptions(JsonSerializerDefaults.Web));
    }

    [Fact]
    public async Task Empresa_divergente_e_recusada_sem_consultar()
    {
        var resposta = await Controller().Sugestoes("rua augusta", Guid.NewGuid());

        resposta.Should().BeOfType<ForbidResult>();
        _busca.ReceivedCalls().Should().BeEmpty();
    }

    [Fact]
    public void Exige_operador_modulo_atendimento_e_limite_proprio()
    {
        var tipo = typeof(EnderecosController);
        var acao = tipo.GetMethod(nameof(EnderecosController.Sugestoes))!;

        acao.GetCustomAttributes(typeof(AuthorizeAttribute), true).Cast<AuthorizeAttribute>()
            .Should().Contain(a => a.Policy == "Operador");
        acao.GetCustomAttributes(typeof(EnableRateLimitingAttribute), true).Cast<EnableRateLimitingAttribute>()
            .Should().ContainSingle(a => a.PolicyName == SugestaoEnderecoRateLimit.Politica);
        ModulosConvention.ModulosDe(tipo, acao.Name).Should().Equal(Modulo.Atendimento);
    }

    [Fact]
    public async Task Cancelamento_recebido_chega_ao_cliente_de_busca()
    {
        using var cancelamento = new CancellationTokenSource();
        _busca.PorTextoAsync("rua augusta", null, cancelamento.Token).Returns(SugestoesDeEndereco.Nada);

        await Controller().Sugestoes("rua augusta", null, ct: cancelamento.Token);

        await _busca.Received(1).PorTextoAsync("rua augusta", null, cancelamento.Token);
    }

    [Fact]
    public async Task Sem_coordenada_chega_ao_use_case_e_o_cep_nao_consulta_a_rua()
    {
        _busca.PorCepAsync("01310100", Arg.Any<CancellationToken>()).Returns(new SugestoesDeEndereco(
            [new SugestaoEndereco("Avenida Paulista", null, "Bela Vista", "São Paulo", "SP", "01310100", null, null)]));

        await Controller().Sugestoes("01310100", null, semCoordenada: true);

        _busca.ReceivedCalls().Should().ContainSingle()
            .Which.GetMethodInfo().Name.Should().Be(nameof(ISugestaoEnderecoClient.PorCepAsync));
    }

    [Fact]
    public void Politica_do_limite_esta_registrada()
    {
        var opcoes = new ServiceCollection().AddEasyStockRateLimit()
            .BuildServiceProvider().GetRequiredService<IOptions<RateLimiterOptions>>().Value;

        // As opções não expõem as policies: registrar o mesmo nome de novo só falha se ele já existe.
        var repetir = () => opcoes.AddPolicy(
            SugestaoEnderecoRateLimit.Politica, _ => RateLimitPartition.GetNoLimiter("x"));

        repetir.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Limite_e_por_usuario()
    {
        HttpContext De(string? usuario) => new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(usuario is null ? [] : [new Claim("sub", usuario)])),
        };

        SugestaoEnderecoRateLimit.PorMinuto.Should().Be(60);
        SugestaoEnderecoRateLimit.Chave(De("ana")).Should().Be("usuario:ana");
        SugestaoEnderecoRateLimit.Chave(De("bia")).Should().Be("usuario:bia");
        SugestaoEnderecoRateLimit.Chave(De(null)).Should().Be("ip:anon");
    }
}
