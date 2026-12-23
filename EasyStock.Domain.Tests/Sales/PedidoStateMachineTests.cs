using EasyStock.Domain.Entities;
using EasyStock.Domain.Exceptions;
using EasyStock.Domain.Sales;
using FluentAssertions;

namespace EasyStock.Domain.Tests.Sales;

public class PedidoStateMachineTests
{
    public static IEnumerable<object[]> TransicoesValidas() => new[]
    {
        new object[] { StatusPedido.Aguardando, StatusPedido.Preparando },
        new object[] { StatusPedido.Aguardando, StatusPedido.Cancelado },
        new object[] { StatusPedido.Preparando, StatusPedido.Pronto },
        new object[] { StatusPedido.Preparando, StatusPedido.Cancelado },
        new object[] { StatusPedido.Pronto, StatusPedido.Entregue },
        new object[] { StatusPedido.Pronto, StatusPedido.Cancelado },
        new object[] { StatusPedido.Pronto, StatusPedido.SaiuParaEntrega },
        new object[] { StatusPedido.SaiuParaEntrega, StatusPedido.Entregue },
        new object[] { StatusPedido.SaiuParaEntrega, StatusPedido.Cancelado },
        new object[] { StatusPedido.Entregue, StatusPedido.Cancelado },
        // Storefront flow (ADR-0014)
        new object[] { StatusPedido.Rascunho, StatusPedido.AguardandoPagamento },
        new object[] { StatusPedido.Rascunho, StatusPedido.Cancelado },
        new object[] { StatusPedido.AguardandoPagamento, StatusPedido.Aguardando },
        new object[] { StatusPedido.AguardandoPagamento, StatusPedido.AguardandoAprovacaoBaba },
        new object[] { StatusPedido.AguardandoPagamento, StatusPedido.Cancelado },
        new object[] { StatusPedido.AguardandoAprovacaoBaba, StatusPedido.AprovadoBaba },
        new object[] { StatusPedido.AguardandoAprovacaoBaba, StatusPedido.Cancelado },
        new object[] { StatusPedido.AprovadoBaba, StatusPedido.Preparando },
        new object[] { StatusPedido.AprovadoBaba, StatusPedido.Cancelado },
        // Pedido de canal (iFood, #3861): do aceite do canal só para a fila ou cancelado
        new object[] { StatusPedido.AguardandoAceiteCanal, StatusPedido.Aguardando },
        new object[] { StatusPedido.AguardandoAceiteCanal, StatusPedido.Cancelado },
    };

    public static IEnumerable<object[]> TransicoesInvalidas() => new[]
    {
        // Skip estados (não pode pular preparando)
        new object[] { StatusPedido.Aguardando, StatusPedido.Pronto },
        new object[] { StatusPedido.Aguardando, StatusPedido.Entregue },
        new object[] { StatusPedido.Preparando, StatusPedido.Entregue },

        // Voltar atrás (irreversível)
        new object[] { StatusPedido.Preparando, StatusPedido.Aguardando },
        new object[] { StatusPedido.Pronto, StatusPedido.Preparando },
        new object[] { StatusPedido.Entregue, StatusPedido.Preparando },
        new object[] { StatusPedido.Entregue, StatusPedido.Pronto },

        // Mesmo estado (idempotência é responsabilidade do caller, máquina rejeita)
        new object[] { StatusPedido.Aguardando, StatusPedido.Aguardando },
        new object[] { StatusPedido.Cancelado, StatusPedido.Cancelado },

        // Cancelado é estado final — nada sai
        new object[] { StatusPedido.Cancelado, StatusPedido.Aguardando },
        new object[] { StatusPedido.Cancelado, StatusPedido.Preparando },
        new object[] { StatusPedido.Cancelado, StatusPedido.Pronto },
        new object[] { StatusPedido.Cancelado, StatusPedido.Entregue },

        // Saiu para entrega (S12): só avança para Entregue/Cancelado, nunca volta nem pula
        new object[] { StatusPedido.SaiuParaEntrega, StatusPedido.Pronto },
        new object[] { StatusPedido.SaiuParaEntrega, StatusPedido.Preparando },
        new object[] { StatusPedido.SaiuParaEntrega, StatusPedido.Aguardando },
        new object[] { StatusPedido.SaiuParaEntrega, StatusPedido.SaiuParaEntrega },
        new object[] { StatusPedido.Preparando, StatusPedido.SaiuParaEntrega },
        new object[] { StatusPedido.Aguardando, StatusPedido.SaiuParaEntrega },
        new object[] { StatusPedido.Entregue, StatusPedido.SaiuParaEntrega },
        new object[] { StatusPedido.Cancelado, StatusPedido.SaiuParaEntrega },
        new object[] { StatusPedido.AprovadoBaba, StatusPedido.SaiuParaEntrega },
        // Pedido de canal: não pula a fila, não vira aprovação da Baba e ninguém mais entra no status
        new object[] { StatusPedido.AguardandoAceiteCanal, StatusPedido.Preparando },
        new object[] { StatusPedido.AguardandoAceiteCanal, StatusPedido.Pronto },
        new object[] { StatusPedido.AguardandoAceiteCanal, StatusPedido.Entregue },
        new object[] { StatusPedido.AguardandoAceiteCanal, StatusPedido.AprovadoBaba },
        new object[] { StatusPedido.AguardandoAceiteCanal, StatusPedido.AguardandoAceiteCanal },
        new object[] { StatusPedido.Aguardando, StatusPedido.AguardandoAceiteCanal },
        new object[] { StatusPedido.Rascunho, StatusPedido.AguardandoAceiteCanal },
        new object[] { StatusPedido.AguardandoPagamento, StatusPedido.AguardandoAceiteCanal },
        new object[] { StatusPedido.Cancelado, StatusPedido.AguardandoAceiteCanal },
    };

    [Theory]
    [MemberData(nameof(TransicoesValidas))]
    public void PodeTransicionar_retorna_true_em_transicao_valida(StatusPedido de, StatusPedido para)
    {
        PedidoStateMachine.PodeTransicionar(de, para).Should().BeTrue();
    }

    [Theory]
    [MemberData(nameof(TransicoesInvalidas))]
    public void PodeTransicionar_retorna_false_em_transicao_invalida(StatusPedido de, StatusPedido para)
    {
        PedidoStateMachine.PodeTransicionar(de, para).Should().BeFalse();
    }

    [Theory]
    [MemberData(nameof(TransicoesValidas))]
    public void EnsureTransicaoValida_nao_lanca_em_transicao_valida(StatusPedido de, StatusPedido para)
    {
        Action act = () => PedidoStateMachine.EnsureTransicaoValida(de, para);
        act.Should().NotThrow();
    }

    [Theory]
    [MemberData(nameof(TransicoesInvalidas))]
    public void EnsureTransicaoValida_lanca_TransicaoInvalida_em_invalida(StatusPedido de, StatusPedido para)
    {
        Action act = () => PedidoStateMachine.EnsureTransicaoValida(de, para);
        act.Should().Throw<TransicaoInvalidaException>()
            .Where(ex => ex.De == de && ex.Para == para);
    }

    [Fact]
    public void TransicaoInvalida_mensagem_contem_status_format()
    {
        var ex = Assert.Throws<TransicaoInvalidaException>(() =>
            PedidoStateMachine.EnsureTransicaoValida(StatusPedido.Cancelado, StatusPedido.Aguardando));

        ex.Message.Should().Contain("cancelado").And.Contain("aguardando");
    }

    [Fact]
    public void Transicoes_cobre_todos_os_status_como_origem()
    {
        var todosStatus = Enum.GetValues<StatusPedido>();
        foreach (var status in todosStatus)
        {
            PedidoStateMachine.Transicoes.Should().ContainKey(status,
                $"todo status precisa ter entrada em Transicoes (mesmo que vazia, como Cancelado)");
        }
    }

    // Status que nunca seguram a troca/desconexao da loja: terminais ou de fluxos que o canal nao usa.
    private static readonly StatusPedido[] ForaDoCanal =
    {
        StatusPedido.Rascunho, StatusPedido.AguardandoPagamento, StatusPedido.AguardandoAprovacaoBaba,
        StatusPedido.AprovadoBaba, StatusPedido.Entregue, StatusPedido.Cancelado,
    };

    [Fact]
    public void EmAndamentoNoCanal_classifica_todo_status_do_pedido()
    {
        // Status novo do enum falha aqui ate ser classificado: em andamento no canal ou fora dele (B-6, #3985).
        foreach (var status in Enum.GetValues<StatusPedido>())
        {
            var dentro = PedidoStateMachine.EmAndamentoNoCanal.Contains(status);
            var fora = ForaDoCanal.Contains(status);
            (dentro ^ fora).Should().BeTrue($"{status} precisa estar em EmAndamentoNoCanal ou em ForaDoCanal, e so em um");
        }
        PedidoStateMachine.EmAndamentoNoCanal.Should().Contain(StatusPedido.AguardandoAceiteCanal);
    }

    [Fact]
    public void AguardandoAceiteCanal_e_pre_operacional_aberto_sem_estoque_e_sem_demanda()
    {
        var s = StatusPedido.AguardandoAceiteCanal;
        PedidoStateMachine.PreOperacionais.Should().Contain(s);
        PedidoStateMachine.Abertos.Should().Contain(s);
        PedidoStateMachine.AceitaPagamento(s).Should().BeFalse();
        PedidoStateMachine.DemandaAConsumir.Should().NotContain(s);
        PedidoStateMachine.ComEstoqueDescontado.Should().NotContain(s);
        PedidoStateMachine.DescontaEstoque(s).Should().BeFalse();
        PedidoStateMachine.Finais.Should().NotContain(s);
    }

    [Fact]
    public void Pedido_de_canal_nasce_em_AguardandoAceiteCanal()
    {
        var pedido = Pedido.Criar(Guid.NewGuid(), origem: "ifood", statusInicial: StatusPedido.AguardandoAceiteCanal);

        pedido.StatusEnum.Should().Be(StatusPedido.AguardandoAceiteCanal);
        pedido.Status.Should().Be("aguardando_aceite_canal");
    }

    [Theory]
    [InlineData("web")]
    [InlineData("console")]
    [InlineData(null)]
    public void Pedido_que_nao_e_de_canal_nao_nasce_em_AguardandoAceiteCanal(string? origem)
    {
        var act = () => Pedido.Criar(Guid.NewGuid(), origem: origem, statusInicial: StatusPedido.AguardandoAceiteCanal);

        act.Should().Throw<RegraDeDominioVioladaException>();
    }

    [Fact]
    public void Aceite_do_canal_leva_o_pedido_para_a_fila_da_cozinha()
    {
        var pedido = Pedido.Criar(Guid.NewGuid(), origem: "ifood", statusInicial: StatusPedido.AguardandoAceiteCanal);

        pedido.MudarStatus(StatusPedido.Aguardando);

        pedido.StatusEnum.Should().Be(StatusPedido.Aguardando);
    }

    [Fact]
    public void Cancelado_nao_tem_destinos()
    {
        PedidoStateMachine.Transicoes[StatusPedido.Cancelado].Should().BeEmpty();
    }

    [Fact]
    public void ProntoParaSaiuParaEntrega()
        => PedidoStateMachine.PodeTransicionar(StatusPedido.Pronto, StatusPedido.SaiuParaEntrega).Should().BeTrue();

    [Fact]
    public void SaiuParaEntregaParaEntregue()
        => PedidoStateMachine.PodeTransicionar(StatusPedido.SaiuParaEntrega, StatusPedido.Entregue).Should().BeTrue();

    [Fact]
    public void SaiuParaEntrega_so_tem_Entregue_e_Cancelado_como_destino()
        => PedidoStateMachine.Transicoes[StatusPedido.SaiuParaEntrega].Should()
            .BeEquivalentTo(new[] { StatusPedido.Entregue, StatusPedido.Cancelado });

    [Theory]
    [InlineData(StatusPedido.Aguardando, false)]
    [InlineData(StatusPedido.Preparando, false)]
    [InlineData(StatusPedido.Pronto, false)]
    [InlineData(StatusPedido.SaiuParaEntrega, false)]
    [InlineData(StatusPedido.Entregue, true)]
    [InlineData(StatusPedido.Cancelado, true)]
    public void EstaFinalizado_classifica_corretamente(StatusPedido status, bool esperado)
    {
        PedidoStateMachine.EstaFinalizado(status).Should().Be(esperado);
    }

    [Theory]
    [InlineData(StatusPedido.Aguardando, false)]
    [InlineData(StatusPedido.Preparando, false)]
    [InlineData(StatusPedido.Pronto, true)]
    [InlineData(StatusPedido.SaiuParaEntrega, true)]
    [InlineData(StatusPedido.Entregue, true)]
    [InlineData(StatusPedido.Cancelado, false)]
    public void DescontaEstoque_classifica_corretamente(StatusPedido status, bool esperado)
    {
        PedidoStateMachine.DescontaEstoque(status).Should().Be(esperado);
    }

    // #1543: o aparelho manda só o último status; o caminho até ele passa pela linha da cozinha.
    [Theory]
    [InlineData(StatusPedido.Aguardando, StatusPedido.Preparando, new[] { StatusPedido.Preparando })]
    [InlineData(StatusPedido.Aguardando, StatusPedido.Pronto, new[] { StatusPedido.Preparando, StatusPedido.Pronto })]
    [InlineData(StatusPedido.Aguardando, StatusPedido.Entregue, new[] { StatusPedido.Preparando, StatusPedido.Pronto, StatusPedido.Entregue })]
    [InlineData(StatusPedido.Preparando, StatusPedido.Entregue, new[] { StatusPedido.Pronto, StatusPedido.Entregue })]
    [InlineData(StatusPedido.AprovadoBaba, StatusPedido.Pronto, new[] { StatusPedido.Preparando, StatusPedido.Pronto })]
    [InlineData(StatusPedido.SaiuParaEntrega, StatusPedido.Entregue, new[] { StatusPedido.Entregue })]
    [InlineData(StatusPedido.Entregue, StatusPedido.Cancelado, new[] { StatusPedido.Cancelado })]
    [InlineData(StatusPedido.AguardandoPagamento, StatusPedido.Cancelado, new[] { StatusPedido.Cancelado })]
    [InlineData(StatusPedido.Pronto, StatusPedido.Pronto, new StatusPedido[0])]
    public void CaminhoPelaCozinha_percorre_passo_a_passo(StatusPedido de, StatusPedido para, StatusPedido[] esperado)
    {
        var caminho = PedidoStateMachine.CaminhoPelaCozinha(de, para);

        caminho.Should().Equal(esperado);
        var atual = de;
        foreach (var passo in caminho!)
        {
            PedidoStateMachine.PodeTransicionar(atual, passo).Should().BeTrue($"{atual} → {passo} tem de ser transição válida");
            atual = passo;
        }
    }

    [Theory]
    [InlineData(StatusPedido.AguardandoPagamento, StatusPedido.Preparando)] // não pula o pagamento
    [InlineData(StatusPedido.AguardandoAprovacaoBaba, StatusPedido.Pronto)] // não pula a aprovação
    [InlineData(StatusPedido.Rascunho, StatusPedido.Entregue)]
    // Transições válidas na máquina, mas que não são da cozinha: dar o pagamento ou a aprovação por feitos.
    [InlineData(StatusPedido.AguardandoPagamento, StatusPedido.Aguardando)]
    [InlineData(StatusPedido.AguardandoAprovacaoBaba, StatusPedido.AprovadoBaba)]
    [InlineData(StatusPedido.Rascunho, StatusPedido.AguardandoPagamento)]
    [InlineData(StatusPedido.Pronto, StatusPedido.Preparando)]              // não volta atrás
    [InlineData(StatusPedido.Entregue, StatusPedido.Pronto)]
    [InlineData(StatusPedido.Cancelado, StatusPedido.Preparando)]
    public void CaminhoPelaCozinha_sem_caminho_devolve_null(StatusPedido de, StatusPedido para)
    {
        PedidoStateMachine.CaminhoPelaCozinha(de, para).Should().BeNull();
    }
}
