using System.Text.Json;
using EasyStock.Application.Services.Atendimento;
using EasyStock.Application.Services.Atendimento.Ferramentas;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;

namespace EasyStock.Application.Tests.Services.Atendimento.Ferramentas;

/// <summary>#3681 (R06): a descrição das ferramentas de equipe não manda o Assistente avisar o cliente; o sistema manda a mensagem.</summary>
public class EscalarParaDonaFerramentaTests
{
    [Fact]
    public void Descricao_NaoMandaAvisarOCliente()
    {
        var descricao = new EscalarParaDonaFerramenta(Substitute.For<IEscaladorConversa>()).Descricao;

        descricao.Should().NotContain("avise o cliente").And.NotContain("frase curta").And.Contain("sistema");
    }

    // #3682: a categoria é obrigatória e o enum é fechado no schema.
    [Fact]
    public void Schema_CategoriaObrigatoriaComEnumFechado()
    {
        using var schema = JsonDocument.Parse(new EscalarParaDonaFerramenta(Substitute.For<IEscaladorConversa>()).SchemaJson);

        var categoria = schema.RootElement.GetProperty("properties").GetProperty("categoria");
        categoria.GetProperty("enum").EnumerateArray().Select(e => e.GetString()).Should()
            .Equal("duvida_produto", "outro", "pediu_pessoa", "dinheiro", "reclamacao");
        schema.RootElement.GetProperty("required").EnumerateArray().Select(e => e.GetString()).Should().Contain(["motivo", "categoria"]);
    }

    [Theory]
    [InlineData("duvida_produto", CategoriaEscalada.DuvidaProduto)]
    [InlineData("outro", CategoriaEscalada.Outro)]
    [InlineData("pediu_pessoa", CategoriaEscalada.PediuPessoa)]
    [InlineData("dinheiro", CategoriaEscalada.Dinheiro)]
    [InlineData("reclamacao", CategoriaEscalada.Reclamacao)]
    [InlineData("inventada", CategoriaEscalada.Outro)]
    [InlineData("", CategoriaEscalada.Outro)]
    [InlineData(null, CategoriaEscalada.Outro)]
    public async Task Executar_RegistraACategoria_EAusenteOuInvalidaViraOutro(string? categoria, CategoriaEscalada esperada)
    {
        var escalador = Substitute.For<IEscaladorConversa>();
        var conversa = Conversa.Abrir(Guid.NewGuid(), "5511999998888", DateTime.UtcNow);
        var contexto = new ContextoTurnoAgente(conversa.EmpresaId, conversa, DateTime.UtcNow);
        var entrada = JsonSerializer.SerializeToElement(new { motivo = "dúvida", categoria });

        await new EscalarParaDonaFerramenta(escalador).ExecutarAsync(contexto, entrada);

        contexto.CategoriaEscalada.Should().Be(esperada);
    }

    // #3682: a escalada falhou; o caminho de falha do turno não pode herdar "cozinha".
    [Fact]
    public async Task Executar_EscaladaFalha_NaoRegistraACategoria()
    {
        var escalador = Substitute.For<IEscaladorConversa>();
        var conversa = Conversa.Abrir(Guid.NewGuid(), "5511999998888", DateTime.UtcNow);
        var contexto = new ContextoTurnoAgente(conversa.EmpresaId, conversa, DateTime.UtcNow);
        escalador.EscalarAsync(default, default!, default!, default, default)
            .ReturnsForAnyArgs(Task.FromException(new InvalidOperationException("falhou")));
        var entrada = JsonSerializer.SerializeToElement(new { motivo = "dúvida", categoria = "dinheiro" });

        var executar = () => new EscalarParaDonaFerramenta(escalador).ExecutarAsync(contexto, entrada);

        await executar.Should().ThrowAsync<InvalidOperationException>();
        contexto.CategoriaEscalada.Should().BeNull();
    }

    // #3682: dúvida de produto e "outro" só avisam; o resto para o Assistente.
    [Theory]
    [InlineData("duvida_produto", "DuvidaProduto")]
    [InlineData("outro", "Outro")]
    public async Task Executar_DuvidaDeProdutoEOutro_AvisamESeguem(string? categoria, string esperada)
    {
        var escalador = Substitute.For<IEscaladorConversa>();
        var conversa = Conversa.Abrir(Guid.NewGuid(), "5511999998888", DateTime.UtcNow);
        var contexto = new ContextoTurnoAgente(conversa.EmpresaId, conversa, DateTime.UtcNow);
        var entrada = JsonSerializer.SerializeToElement(new { motivo = "dúvida", categoria });

        var retorno = await new EscalarParaDonaFerramenta(escalador).ExecutarAsync(contexto, entrada);

        retorno.Should().Contain("false");
        contexto.Avisou.Should().BeTrue();
        await escalador.Received(1).AvisarOuPararAsync(conversa.EmpresaId, conversa, "dúvida", Arg.Any<DateTime>(), Arg.Any<CancellationToken>(), esperada);
        await escalador.DidNotReceiveWithAnyArgs().EscalarAsync(default, default!, default!, default, default);
    }

    [Theory]
    [InlineData("pediu_pessoa")]
    [InlineData("dinheiro")]
    [InlineData("reclamacao")]
    [InlineData("inventada")]
    [InlineData("")]
    [InlineData(null)]
    public async Task Executar_PediuPessoaDinheiroReclamacaoEAusenteOuInvalida_ParamOAssistente(string? categoria)
    {
        var escalador = Substitute.For<IEscaladorConversa>();
        var conversa = Conversa.Abrir(Guid.NewGuid(), "5511999998888", DateTime.UtcNow);
        var contexto = new ContextoTurnoAgente(conversa.EmpresaId, conversa, DateTime.UtcNow);
        var entrada = JsonSerializer.SerializeToElement(new { motivo = "dúvida", categoria });

        await new EscalarParaDonaFerramenta(escalador).ExecutarAsync(contexto, entrada);

        contexto.Avisou.Should().BeFalse();
        await escalador.Received(1).EscalarAsync(conversa.EmpresaId, conversa, "dúvida", Arg.Any<DateTime>(), Arg.Any<CancellationToken>());
        await escalador.DidNotReceiveWithAnyArgs().AvisarOuPararAsync(default, default!, default!, default, default, default);
    }
}
