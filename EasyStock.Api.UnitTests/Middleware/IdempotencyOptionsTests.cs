using EasyStock.Api.Middleware;
using FluentAssertions;

namespace EasyStock.Api.UnitTests.Middleware;

public class IdempotencyOptionsTests
{
    [Theory]
    [InlineData("/api/atendimento/mensagens-programadas")]
    public void Programacao_usa_a_protecao_de_retentativa(string rota)
    {
        EasyStock.Api.Hosting.PipelineExtensions.ConfigurarRotasIdempotentes(new IdempotencyOptions())
            .PathMatchesAny(rota).Should().BeTrue();
    }

    // #2401 (C3.5): o console repetia "Nova viagem" depois de uma resposta perdida e criava duas viagens.
    [Fact]
    public void Criar_viagem_usa_a_protecao_de_retentativa()
    {
        EasyStock.Api.Hosting.PipelineExtensions.ConfigurarRotasIdempotentes(new IdempotencyOptions())
            .PathMatchesAny("/api/atendimento/viagens").Should().BeTrue();
    }

    [Fact]
    public void Gerar_pedidos_da_lista_de_compras_usa_a_protecao_de_retentativa()
    {
        EasyStock.Api.Hosting.PipelineExtensions.ConfigurarRotasIdempotentes(new IdempotencyOptions())
            .PathMatchesAny($"/api/listas-compras/{Guid.NewGuid()}/gerar-pedidos").Should().BeTrue();
    }

    // #1786: resposta perdida e o mesmo envio repetido mandavam duas mensagens ao cliente.
    [Theory]
    [InlineData("mensagens")]
    [InlineData("mensagens/imagem")]
    [InlineData("mensagens/audio")]
    [InlineData("mensagens/imagem-cardapio")]
    public void Envio_de_mensagem_do_atendimento_usa_a_protecao_de_retentativa(string sufixo)
    {
        EasyStock.Api.Hosting.PipelineExtensions.ConfigurarRotasIdempotentes(new IdempotencyOptions())
            .PathMatchesAny($"/api/atendimento/conversas/{Guid.NewGuid()}/{sufixo}").Should().BeTrue();
    }

    // #4174: "pode tentar de novo: não vai duplicar" só vale com as duas rotas da nota protegidas.
    [Theory]
    [InlineData("/api/atendimento/conversas/3f2504e0-4f89-11d3-9a0c-0305e82c3301/notas")]
    [InlineData("/api/clientes/3f2504e0-4f89-11d3-9a0c-0305e82c3301/notas")]
    public void Nota_do_cliente_usa_a_protecao_de_retentativa(string rota)
    {
        EasyStock.Api.Hosting.PipelineExtensions.ConfigurarRotasIdempotentes(new IdempotencyOptions())
            .PathMatchesAny(rota).Should().BeTrue();
    }

    // #2462: timeout que gravou e o mesmo cadastro enviado de novo criavam um segundo registro.
    [Theory]
    [InlineData("/api/clientes")]
    [InlineData("/api/fornecedores")]
    [InlineData("/api/produtos")]
    [InlineData("/api/notificacoes/templates")]
    public void Criacao_de_cadastro_usa_a_protecao_de_retentativa(string rota)
    {
        EasyStock.Api.Hosting.PipelineExtensions.ConfigurarRotasIdempotentes(new IdempotencyOptions())
            .PathMatchesAny(rota).Should().BeTrue();
    }

    [Fact]
    public void Lancamento_de_caixa_usa_a_protecao_de_retentativa()
    {
        EasyStock.Api.Hosting.PipelineExtensions.ConfigurarRotasIdempotentes(new IdempotencyOptions())
            .PathMatchesAny("/api/caixa/movimentos").Should().BeTrue();
    }

    // #917 (http-2): conta sem documento não tem índice que segure a repetição; a chave do envio é a única defesa.
    [Theory]
    [InlineData("/api/contas-a-pagar")]
    [InlineData("/api/contas-a-receber")]
    [InlineData("/api/contas-a-pagar/3f2504e0-4f89-11d3-9a0c-0305e82c3301/parcelas")]
    [InlineData("/api/contas-a-receber/parcelas/3f2504e0-4f89-11d3-9a0c-0305e82c3301/pagamentos")]
    public void Conta_e_baixa_usam_a_protecao_de_retentativa(string rota)
    {
        EasyStock.Api.Hosting.PipelineExtensions.ConfigurarRotasIdempotentes(new IdempotencyOptions())
            .PathMatchesAny(rota).Should().BeTrue();
    }

    [Fact]
    public void PathMatchesAny_sem_prefixos_sempre_falso()
    {
        var opts = new IdempotencyOptions();
        opts.PathMatchesAny("/api/itensestoque").Should().BeFalse();
    }

    [Fact]
    public void PathMatchesAny_match_por_prefixo_case_insensitive()
    {
        var opts = new IdempotencyOptions().Add("/api/itensestoque").Add("/api/vendas");

        opts.PathMatchesAny("/api/itensestoque").Should().BeTrue();
        opts.PathMatchesAny("/API/ItensEstoque/123").Should().BeTrue();
        opts.PathMatchesAny("/api/vendas/checkout").Should().BeTrue();
        opts.PathMatchesAny("/api/produtos").Should().BeFalse();
        opts.PathMatchesAny("").Should().BeFalse();
    }

    [Fact]
    public void Add_ignora_string_vazia_ou_null()
    {
        var opts = new IdempotencyOptions().Add("").Add(null!).Add("   ").Add("/api/x");
        opts.PathMatchesAny("/api/x").Should().BeTrue();
        opts.PathMatchesAny("/api/y").Should().BeFalse();
    }
}
