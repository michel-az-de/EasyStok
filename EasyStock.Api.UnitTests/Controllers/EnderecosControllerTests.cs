using System.Security.Claims;
using System.Text.Json;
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
            .Returns([new SugestaoEndereco("Rua Augusta", "1500", "Consolação", "São Paulo", "SP", "01304001", -23.55, -46.65)]);

        var resposta = await Controller().Sugestoes("rua augusta", null, CancellationToken.None);

        var corpo = resposta.Should().BeOfType<OkObjectResult>().Subject.Value!;
        var json = JsonSerializer.SerializeToElement(corpo, corpo.GetType(), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var item = json.GetProperty("data")[0];
        item.EnumerateObject().Select(p => p.Name).Should().Equal(
            "logradouro", "numero", "bairro", "cidade", "estado", "cep", "lat", "lng", "origem");
        item.GetProperty("estado").GetString().Should().Be("SP");
        item.GetProperty("origem").GetString().Should().Be("busca");
    }

    [Fact]
    public async Task Empresa_divergente_e_recusada_sem_consultar()
    {
        var resposta = await Controller().Sugestoes("rua augusta", Guid.NewGuid(), CancellationToken.None);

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
