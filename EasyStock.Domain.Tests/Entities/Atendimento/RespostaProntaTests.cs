using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Exceptions;
using FluentAssertions;

namespace EasyStock.Domain.Tests.Entities.Atendimento;

/// <summary>S42: resposta pronta com atalho e variáveis renderizadas no servidor.</summary>
public class RespostaProntaTests
{
    private static readonly Guid Empresa = Guid.NewGuid();
    private static readonly DateTime Agora = new(2026, 9, 30, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void CriarNormalizaAtalhoETexto()
    {
        var resposta = RespostaPronta.Criar(Empresa, "  Boas-vindas ", " /Oi ", "  Olá, {nome}!  ", Agora);

        resposta.Titulo.Should().Be("Boas-vindas");
        resposta.Atalho.Should().Be("/oi");
        resposta.Texto.Should().Be("Olá, {nome}!");
        resposta.Arquivada.Should().BeFalse();
    }

    [Theory]
    [InlineData("")]
    [InlineData("com espaco")]
    public void AtalhoInvalidoRecusa(string atalho)
    {
        var act = () => RespostaPronta.Criar(Empresa, "T", atalho, "texto", Agora);
        act.Should().Throw<RegraDeDominioVioladaException>();
    }

    [Fact]
    public void RenderSubstituiVariaveis()
    {
        var resposta = RespostaPronta.Criar(Empresa, "T", "/p", "Oi {nome}, pedido {pedido} às {faixa}.", Agora);

        var texto = resposta.Renderizar(new Dictionary<string, string?>
        {
            ["nome"] = "Ana", ["pedido"] = "AB12CD34", ["faixa"] = "30/09 às 18:00",
        });

        texto.Should().Be("Oi Ana, pedido AB12CD34 às 30/09 às 18:00.");
    }

    [Fact]
    public void RenderSemVariavelFalha()
    {
        var resposta = RespostaPronta.Criar(Empresa, "T", "/p", "Seu pedido {pedido} saiu.", Agora);

        var act = () => resposta.Renderizar(new Dictionary<string, string?> { ["nome"] = "Ana", ["pedido"] = null });

        act.Should().Throw<VariavelSemValorException>().Which.Variavel.Should().Be("pedido");
    }

    [Fact]
    public void RenderIgnoraChaveQueNaoEVariavel()
    {
        var texto = ModeloTextoAtendimento.Renderizar("Use {cupom} hoje", new Dictionary<string, string?>());
        texto.Should().Be("Use {cupom} hoje");
    }

    [Fact]
    public void ArquivarEEditar()
    {
        var resposta = RespostaPronta.Criar(Empresa, "T", "/p", "x", Agora);

        resposta.Editar("Novo", "/novo", "y", Agora.AddMinutes(1));
        resposta.Arquivar(Agora.AddMinutes(2));

        resposta.Atalho.Should().Be("/novo");
        resposta.Texto.Should().Be("y");
        resposta.Arquivada.Should().BeTrue();
    }

    [Fact]
    public void CategoriaAntigaOuOmitidaFicaNula()
    {
        RespostaPronta.Criar(Empresa, "T", "/p", "x", Agora).Categoria.Should().BeNull();
    }

    [Theory]
    [InlineData("  Entrega ", "Entrega")]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData(null, null)]
    public void CategoriaApararEVazioViraNulo(string? entrada, string? esperado)
    {
        var resposta = RespostaPronta.Criar(Empresa, "T", "/p", "x", Agora, entrada);

        resposta.Categoria.Should().Be(esperado);
    }

    [Fact]
    public void EditarTrocaELimpaACategoria()
    {
        var resposta = RespostaPronta.Criar(Empresa, "T", "/p", "x", Agora, "Entrega");

        resposta.Editar("T", "/p", "x", Agora.AddMinutes(1), "Pagamento");
        resposta.Categoria.Should().Be("Pagamento");

        resposta.Editar("T", "/p", "x", Agora.AddMinutes(2), null);
        resposta.Categoria.Should().BeNull();
    }

    [Fact]
    public void CategoriaNoLimiteAceitaEAcimaRecusa()
    {
        RespostaPronta.Criar(Empresa, "T", "/p", "x", Agora, new string('a', RespostaPronta.CategoriaTamanhoMaximo))
            .Categoria.Should().HaveLength(RespostaPronta.CategoriaTamanhoMaximo);

        var act = () => RespostaPronta.Criar(Empresa, "T", "/p", "x", Agora, new string('a', RespostaPronta.CategoriaTamanhoMaximo + 1));
        act.Should().Throw<RegraDeDominioVioladaException>();
    }

    [Theory]
    [InlineData("Entrega\nrápida")]
    [InlineData("Entrega\r\nrápida")]
    public void CategoriaComQuebraDeLinhaRecusa(string categoria)
    {
        var act = () => RespostaPronta.Criar(Empresa, "T", "/p", "x", Agora, categoria);
        act.Should().Throw<RegraDeDominioVioladaException>();
    }

    // #2781: resposta antiga com chave que o servidor não preenche; editar só o título não recusa o texto já gravado.
    [Fact]
    public void EditarRespostaComTextoAntigoMantemSalva()
    {
        var r = RespostaPronta.Criar(Empresa, "Titulo", "atalho", "Oi, {nome}", Agora);
        typeof(RespostaPronta).GetProperty(nameof(RespostaPronta.Texto))!.SetValue(r, "Oi {loja}");

        r.Editar("Novo titulo", "atalho", "Oi {loja}", Agora);

        r.Titulo.Should().Be("Novo titulo");
        ((Action)(() => r.Editar("Novo titulo", "atalho", "Oi {outra}", Agora))).Should().Throw<RegraDeDominioVioladaException>();
    }

    [Fact]
    public void ChaveDeTotalEhRecusadaNaRespostaPronta()
    {
        var act = () => RespostaPronta.Criar(Empresa, "T", "/p", "Total {total}", Agora);

        act.Should().Throw<RegraDeDominioVioladaException>().WithMessage("*{total}*");
    }
}
