using System.Text.Json;
using EasyStock.Application.Ports.Output.Ai;
using EasyStock.Application.Ports.Output.Atendimento;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Services.Atendimento.Ferramentas;
using EasyStock.Application.Services.Atendimento;
using EasyStock.Application.Tests.Services.Storefront;
using EasyStock.Application.UseCases.Cliente.Dossie;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Sales;
using Microsoft.Extensions.Logging.Abstractions;

namespace EasyStock.Application.Tests.Services.Atendimento.Ferramentas;

/// <summary>
/// <c>criar_pedido</c> (S06 ligada na S11): núcleo do checkout (S10). Desde #2544 (S73) cria o pedido sem link e
/// devolve o resumo; a cobrança sai por <c>enviar_link_pagamento</c>.
/// </summary>
public class CriarPedidoFerramentaTests
{
    private static readonly DateTime Agora = new(2026, 6, 1, 15, 0, 0, DateTimeKind.Utc);

    private sealed class Cenario
    {
        public CheckoutCoreServiceTests.Cenario Checkout { get; } = new();
        public Cliente Cliente { get; }
        public Conversa Conversa { get; }
        public IUnitOfWork Uow { get; } = Substitute.For<IUnitOfWork>();
        public IConversaRepository Conversas { get; } = Substitute.For<IConversaRepository>();
        public IClienteRepository Clientes { get; } = Substitute.For<IClienteRepository>();
        public CriarPedidoFerramenta Ferramenta { get; }
        public IPedidoRepository Pedidos { get; } = Substitute.For<IPedidoRepository>();
        public IEscaladorConversa Escalador { get; } = Substitute.For<IEscaladorConversa>();

        /// <summary>#3744: pedido do cliente com o prato do checkout, carregado com itens (GetByIdWithDetailsAsync).</summary>
        public Pedido NovoPedido(string origem, decimal quantidade = 5, StatusPedido status = StatusPedido.Aguardando, DateTime? criadoEm = null)
        {
            var empresaId = Checkout.Storefront.EmpresaId;
            var pedido = new Pedido { Id = Guid.NewGuid(), EmpresaId = empresaId, ClienteId = Cliente.Id, Origem = origem, CriadoEm = criadoEm ?? Agora.AddMinutes(-10) };
            if (status != StatusPedido.Aguardando) pedido.MudarStatus(status);
            pedido.Itens.Add(new PedidoItem { CardapioItemId = Checkout.CardapioItemId, Quantidade = quantidade, Nome = "Rondelli" });
            Pedidos.GetByIdWithDetailsAsync(empresaId, pedido.Id).Returns(pedido);
            return pedido;
        }

        /// <summary>#3744: pedido aberto na conversa (vinculado).</summary>
        public Pedido PedidoEmAndamento(string origem, decimal quantidade)
        {
            var pedido = NovoPedido(origem, quantidade);
            Conversa.DefinirPedidoEmAndamento(pedido.Id);
            return pedido;
        }

        /// <summary>#3744: sem vínculo na conversa, o último pedido do cliente na listagem.</summary>
        public Pedido UltimoPedidoDoCliente(string origem, StatusPedido status, DateTime criadoEm)
        {
            var pedido = NovoPedido(origem, status: status, criadoEm: criadoEm);
            Pedidos.ListByClienteAsync(Checkout.Storefront.EmpresaId, Cliente.Id, 1).Returns(new List<Pedido> { pedido });
            return pedido;
        }
        public EasyStock.Application.Ports.Output.Notifications.INotificadorService Notificador { get; } =
            Substitute.For<EasyStock.Application.Ports.Output.Notifications.INotificadorService>();

        public Cenario()
        {
            var empresaId = Checkout.Storefront.EmpresaId;
            Cliente = new Cliente { Id = Guid.NewGuid(), EmpresaId = empresaId, Nome = "Maria" };
            Cliente.Enderecos.Add(new ClienteEndereco { Id = Guid.NewGuid(), ClienteId = Cliente.Id, Cep = "01310-100", Padrao = true });
            var clienteRepo = Clientes;
            clienteRepo.GetByIdWithDetailsAsync(empresaId, Cliente.Id).Returns(Cliente);

            Conversa = Conversa.Abrir(empresaId, "5511999998888", Agora, "Maria", Cliente.Id);
            var conversaRepo = Conversas;
            conversaRepo.ObterPorIdAsync(empresaId, Conversa.Id, Arg.Any<CancellationToken>()).Returns(Conversa);
            conversaRepo.ObterPorIdComLockAsync(empresaId, Conversa.Id, Arg.Any<CancellationToken>()).Returns(Conversa);

            var uow = Uow;
            Ferramenta = new CriarPedidoFerramenta(
                Checkout.CriarPedidoAtendimento(conversaRepo, clienteRepo, uow),
                clienteRepo, Checkout.StorefrontRepo, Checkout.JanelaRepo, Notificador, Pedidos, Escalador);
            Pedidos.ListByClienteAsync(empresaId, Cliente.Id, 1).Returns(new List<Pedido>());
            Uow.ExecuteInTransactionSemRetryAsync(Arg.Any<Func<CancellationToken, Task<string>>>(), Arg.Any<CancellationToken>())
                .Returns(ci => ci.Arg<Func<CancellationToken, Task<string>>>()(default));
            Uow.ExecuteInTransactionSemRetryAsync(Arg.Any<Func<CancellationToken, Task<ResultadoTurnoAgente>>>(), Arg.Any<CancellationToken>())
                .Returns(ci => ci.Arg<Func<CancellationToken, Task<ResultadoTurnoAgente>>>()(default));
        }

        public AgenteAtendimentoService Agente(IAgenteLlmClient llm, IWhatsAppCloudClient cloud)
        {
            var empresa = Checkout.Storefront.EmpresaId;
            var config = ConfiguracaoAtendimento.CriarPadrao(empresa);
            config.Ativo = true;
            Checkout.ConfiguracaoAtendimentoRepo.GetByEmpresaIdAsync(empresa).Returns(config);
            Conversa.RegistrarEntrada(Agora);
            Conversas.ObterComMensagensAsync(empresa, Conversa.Id, Arg.Any<int>(), Arg.Any<CancellationToken>())
                .Returns(new ConversaComMensagens(Conversa, [Mensagem.Entrada(empresa, Conversa.Id, Agora,
                    EasyStock.Domain.Enums.Atendimento.TipoConteudoMensagem.Texto, "Pode fechar", "wamid.pedido")]));
            Conversas.ObterSituacaoAsync(empresa, Conversa.Id, Arg.Any<CancellationToken>()).Returns(_ => Conversa.Situacao);
            var dossie = new ObterDossieClienteUseCase(Clientes, Substitute.For<IClienteCrmRepository>(),
                Substitute.For<IHistoricoPedidosClienteQueries>(), Substitute.For<IDomicilioQueries>(), Conversas);
            return new AgenteAtendimentoService(llm, Conversas, Checkout.ConfiguracaoAtendimentoRepo, Clientes,
                [Ferramenta], Substitute.For<IEscaladorConversa>(), cloud, Uow,
                dossie, Substitute.For<ICadernoRepository>(), NullLogger<AgenteAtendimentoService>.Instance,
                Substitute.For<EasyStock.Application.Ports.Output.Persistence.Atendimento.ITurnoAgenteRepository>(),
                Microsoft.Extensions.Options.Options.Create(new LimiteRespostasAgenteOptions()));
        }

        public ContextoTurnoAgente? Contexto { get; private set; }
        public Task<string> ExecutarAsync(object entrada)
        {
            Contexto = new ContextoTurnoAgente(Checkout.Storefront.EmpresaId, Conversa, Agora);
            return Ferramenta.ExecutarAsync(Contexto, JsonSerializer.SerializeToElement(entrada));
        }
    }

    [Fact]
    public async Task Identidade_muda_entre_guard_e_reserva_interrompe_sem_segunda_llm_ou_efeito()
    {
        var c = new Cenario();
        var empresa = c.Checkout.Storefront.EmpresaId;
        c.Conversas.TravarParaPedidoAsync(empresa, c.Conversa.Id, Arg.Any<CancellationToken>()).Returns(_ =>
        {
            c.Conversa.CorrigirVinculoCliente(null, c.Conversa.VinculoRevisao);
            c.Conversa.CorrigirVinculoCliente(c.Cliente.Id, c.Conversa.VinculoRevisao);
            return (Guid?)null;
        });
        var entrada = JsonSerializer.SerializeToElement(new
        {
            itens = new[] { new { cardapio_item_id = c.Checkout.CardapioItemId, quantidade = 1 } },
            data_entrega = c.Checkout.DataEntrega.ToString("yyyy-MM-dd"), janela_id = c.Checkout.JanelaId,
        });
        var llm = Substitute.For<IAgenteLlmClient>();
        llm.Disponivel.Returns(true); llm.DisponivelAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(true);
        llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>())
            .Returns(new RespostaLlm("tool_use", [new BlocoUsoFerramentaLlm("tool-1", "criar_pedido", entrada)], 5, 5));
        var cloud = Substitute.For<IWhatsAppCloudClient>();

        var resultado = await c.Agente(llm, cloud).ProcessarTurnoAsync(empresa, c.Conversa.Id, Agora);

        resultado.Respondeu.Should().BeFalse();
        c.Checkout.PedidosAdicionados.Should().BeEmpty();
        await llm.Received(1).EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>());
        await cloud.DidNotReceiveWithAnyArgs().EnviarTextoAsync(default!, default!, default, default);
    }

    [Theory]
    [InlineData(100, 0)]
    [InlineData(60, 60)]
    public async Task Teto_do_assistente_continua_em_99(int primeira, int segunda)
    {
        // #3499: liberar a equipe no console não libera o assistente.
        var c = new Cenario();
        var itens = new[] { primeira, segunda }.Where(q => q > 0)
            .Select(q => new { cardapio_item_id = c.Checkout.CardapioItemId, quantidade = q }).ToArray();

        var chamada = () => c.ExecutarAsync(new
        {
            itens,
            data_entrega = c.Checkout.DataEntrega.ToString("yyyy-MM-dd"),
            janela_id = c.Checkout.JanelaId,
        });

        string recusa;
        try { recusa = await chamada(); }
        catch (Exception ex) { recusa = ex.Message; }

        recusa.Should().Contain("99");
        c.Checkout.PedidosAdicionados.Should().BeEmpty();
    }

    [Fact]
    public async Task JanelaRecusada_DevolvePedidoRecusadoComOMotivo()
    {
        // #3476: o tipo próprio da janela não muda o que o assistente recebe.
        var c = new Cenario();

        var resultado = await c.ExecutarAsync(new
        {
            itens = new[] { new { cardapio_item_id = c.Checkout.CardapioItemId, quantidade = 1 } },
            data_entrega = c.Checkout.DataEntrega.AddDays(1).ToString("yyyy-MM-dd"),
            janela_id = c.Checkout.JanelaId,
        });

        using var json = JsonDocument.Parse(resultado);
        json.RootElement.GetProperty("erro").GetString().Should().Be("pedido_recusado");
        json.RootElement.GetProperty("motivo").GetString().Should().Contain("não atende o dia 03/06/2026");
        c.Checkout.PedidosAdicionados.Should().BeEmpty();
    }

    [Fact]
    public async Task CriaPedidoSemLink_EOrientaOResumoAntesDoPagamento()
    {
        // #2544 (S73): o link só sai depois do ok ao resumo, por enviar_link_pagamento.
        var c = new Cenario();

        var resultado = await c.ExecutarAsync(new
        {
            itens = new[] { new { cardapio_item_id = c.Checkout.CardapioItemId, quantidade = 2, observacao = "sem granulado" } },
            data_entrega = c.Checkout.DataEntrega.ToString("yyyy-MM-dd"),
            janela_id = c.Checkout.JanelaId,
        });

        using var json = JsonDocument.Parse(resultado);
        json.RootElement.TryGetProperty("erro", out _).Should().BeFalse(resultado);
        json.RootElement.TryGetProperty("linkPagamento", out _).Should().BeFalse(resultado);
        json.RootElement.GetProperty("pedido_id").GetString().Should().NotBeNullOrWhiteSpace();
        json.RootElement.GetProperty("total").GetString().Should().NotBeNullOrWhiteSpace();
        json.RootElement.GetProperty("itens")[0].GetProperty("observacao").GetString().Should().Be("sem granulado");
        json.RootElement.GetProperty("orientacao").GetString().Should().Contain("resumo já sai sozinho");
        c.Conversa.PedidoEmAndamentoId.Should().NotBeNull();
        c.Checkout.PedidosAdicionados.Should().ContainSingle();
        c.Contexto!.RespostaVerificada.Should().BeNull("sem link não há resposta pronta para substituir a do agente");
    }

    [Fact]
    public async Task SemClienteIdentificado_DevolveErro()
    {
        var c = new Cenario();
        var anonima = Conversa.Abrir(c.Checkout.Storefront.EmpresaId, "5511911112222", Agora);

        var resultado = await c.Ferramenta.ExecutarAsync(
            new ContextoTurnoAgente(c.Checkout.Storefront.EmpresaId, anonima, Agora),
            JsonSerializer.SerializeToElement(new { itens = Array.Empty<object>(), data_entrega = "2026-06-02" }));

        resultado.Should().Contain("cliente_nao_identificado");
    }

    // #3651 parte 2: em conferência o Assistente fecha o pedido sem cliente, com o endereço digitado e confirmado na conversa.
    private Conversa SiteEmConferencia(Cenario c, bool comEndereco = true)
    {
        var empresa = c.Checkout.Storefront.EmpresaId;
        var site = Conversa.Abrir(empresa, "sessao-1", Agora, "Visitante", canal: EasyStock.Domain.Enums.Atendimento.CanalConversa.ChatSite);
        site.RegistrarContatoInformado(ContatoInformadoVisitante.Criar("Joana Visitante", "11999990000", null, true, Agora));
        site.ExigirConferenciaCliente();
        if (comEndereco)
            ContextoConversaJson.Gravar(site, ContextoConversaJson.EnderecoConfirmadoSite,
                new EasyStock.Application.UseCases.Atendimento.Endereco.EnderecoNormalizado(
                    "01310100", "Avenida Paulista", "1000", null, "Bela Vista", "São Paulo", "SP", null));
        c.Checkout.EntregaGeocoding.GeocodificarAsync(Arg.Any<EasyStock.Application.Ports.Output.Lookup.GeocodeQuery>(), Arg.Any<CancellationToken>())
            .Returns(new EasyStock.Application.Ports.Output.Lookup.GeocodeResultado(-23.55, -46.63, true));
        c.Conversas.ObterPorIdAsync(empresa, site.Id, Arg.Any<CancellationToken>()).Returns(site);
        c.Conversas.ObterPorIdComLockAsync(empresa, site.Id, Arg.Any<CancellationToken>()).Returns(site);
        return site;
    }

    private static Task<string> Pedir(Cenario c, Conversa conversa) => c.Ferramenta.ExecutarAsync(
        new ContextoTurnoAgente(c.Checkout.Storefront.EmpresaId, conversa, Agora),
        JsonSerializer.SerializeToElement(new
        {
            itens = new[] { new { cardapio_item_id = c.Checkout.CardapioItemId, quantidade = 1 } },
            data_entrega = c.Checkout.DataEntrega.ToString("yyyy-MM-dd"), janela_id = c.Checkout.JanelaId,
        }));

    [Fact]
    public async Task Conferencia_CriaPedidoSemClienteSemLerOCadastroEAvisaAEquipe()
    {
        var c = new Cenario();
        var site = SiteEmConferencia(c);

        var resultado = await Pedir(c, site);

        resultado.Should().NotContain("\"erro\"");
        var pedido = c.Checkout.PedidosAdicionados.Should().ContainSingle().Subject;
        pedido.ClienteId.Should().BeNull();
        pedido.ClienteNome.Should().Be("Joana Visitante");
        site.PedidoEmAndamentoId.Should().Be(pedido.Id);
        c.Clientes.ReceivedCalls().Should().BeEmpty();
        await c.Notificador.Received(1).EnfileirarEventoAsync(Arg.Any<EasyStock.Domain.Enums.Notifications.TipoEventoNotificacao>(),
            c.Checkout.Storefront.EmpresaId, Arg.Is<string>(p => p.Contains(CriarPedidoFerramenta.MotivoPedidoEmConferencia)),
            site.Id, Arg.Any<CancellationToken>(), Arg.Any<string?>());
    }

    [Fact]
    public async Task Conferencia_EnderecoNovoValidadoSemConfirmar_NaoUsaOConfirmadoAntes()
    {
        var c = new Cenario();
        var site = SiteEmConferencia(c);
        // o visitante trocou de endereço: validar_endereco gravou o pendente e ele ainda não confirmou
        ContextoConversaJson.Gravar(site, ContextoConversaJson.EnderecoPendente,
            new EasyStock.Application.UseCases.Atendimento.Endereco.EnderecoNormalizado(
                "01310100", "Rua Nova", "50", null, "Bela Vista", "São Paulo", "SP", null));

        var resultado = await Pedir(c, site);

        using var json = JsonDocument.Parse(resultado);
        json.RootElement.GetProperty("erro").GetString().Should().Be("informe_endereco");
        c.Checkout.PedidosAdicionados.Should().BeEmpty();
    }

    [Fact]
    public async Task Conferencia_SemEnderecoConfirmado_PedeEnderecoComListaVazia()
    {
        var c = new Cenario();
        var site = SiteEmConferencia(c, comEndereco: false);

        var resultado = await Pedir(c, site);

        using var json = JsonDocument.Parse(resultado);
        json.RootElement.GetProperty("erro").GetString().Should().Be("informe_endereco");
        json.RootElement.GetProperty("enderecos").GetArrayLength().Should().Be(0);
        c.Checkout.PedidosAdicionados.Should().BeEmpty();
        c.Clientes.ReceivedCalls().Should().BeEmpty();
    }

    [Fact]
    public async Task Conferencia_TelefoneBloqueado_DevolveOCodigoGenerico()
    {
        var c = new Cenario();
        var site = SiteEmConferencia(c);
        c.Checkout.ClientesSite.ExisteBloqueadoPorTelefoneAsync(Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(true);

        var resultado = await Pedir(c, site);

        resultado.Should().Contain("cliente_bloqueado");
        c.Checkout.PedidosAdicionados.Should().BeEmpty();
        c.Clientes.ReceivedCalls().Should().BeEmpty();
    }

    [Fact]
    public async Task Conferencia_ItensInvalidos_DevolveErro()
    {
        var c = new Cenario();
        var site = SiteEmConferencia(c);

        var resultado = await c.Ferramenta.ExecutarAsync(
            new ContextoTurnoAgente(c.Checkout.Storefront.EmpresaId, site, Agora),
            JsonSerializer.SerializeToElement(new { itens = Array.Empty<object>(), data_entrega = "2026-06-02" }));

        resultado.Should().Contain("itens_invalidos");
        c.Checkout.PedidosAdicionados.Should().BeEmpty();
    }

    // #3340 (revisão da PR): a resposta verificada soma o que cada ferramenta registra, mas o pedido novo muda a situação
    // que uma consulta da mesma volta descreveu; o status velho não pode sair no lugar do texto do pedido.
    [Fact]
    public async Task PedidoCriadoApagaOStatusVelhoDeUmaConsultaDaMesmaVolta()
    {
        var c = new Cenario();
        var contexto = new ContextoTurnoAgente(c.Checkout.Storefront.EmpresaId, c.Conversa, Agora);
        contexto.RegistrarRespostaVerificada("Seu pedido 41 está em preparo.");
        var resultado = await c.Ferramenta.ExecutarAsync(contexto, JsonSerializer.SerializeToElement(new
        {
            itens = new[] { new { cardapio_item_id = c.Checkout.CardapioItemId, quantidade = 1 } },
            data_entrega = c.Checkout.DataEntrega.ToString("yyyy-MM-dd"), janela_id = c.Checkout.JanelaId,
        }));

        resultado.Should().NotContain("\"erro\"");
        contexto.RespostaVerificada.Should().BeNull();
    }

    [Fact]
    public async Task Snapshot_do_turno_recusa_pedido_apos_retirar_e_restaurar_a_mesma_pessoa()
    {
        var c = new Cenario();
        var contexto = new ContextoTurnoAgente(c.Checkout.Storefront.EmpresaId, c.Conversa, Agora);
        c.Conversa.CorrigirVinculoCliente(null, c.Conversa.VinculoRevisao);
        c.Conversa.CorrigirVinculoCliente(c.Cliente.Id, c.Conversa.VinculoRevisao);
        var resultado = await c.Ferramenta.ExecutarAsync(contexto, JsonSerializer.SerializeToElement(new
        {
            itens = new[] { new { cardapio_item_id = c.Checkout.CardapioItemId, quantidade = 1 } },
            data_entrega = c.Checkout.DataEntrega.ToString("yyyy-MM-dd"), janela_id = c.Checkout.JanelaId,
        }));

        resultado.Should().Contain("contexto_alterado");
        contexto.Interrompido.Should().BeTrue();
        c.Checkout.PedidosAdicionados.Should().BeEmpty();
    }

    [Fact]
    public async Task ClienteBloqueado_RecusaComCodigoSemCriarPedido()
    {
        var c = new Cenario();
        c.Cliente.Bloquear("golpe", Agora);

        var resultado = await c.ExecutarAsync(new
        {
            itens = new[] { new { cardapio_item_id = c.Checkout.CardapioItemId, quantidade = 1 } },
            data_entrega = c.Checkout.DataEntrega.ToString("yyyy-MM-dd"),
            janela_id = c.Checkout.JanelaId,
        });

        using var json = JsonDocument.Parse(resultado);
        json.RootElement.GetProperty("erro").GetString().Should().Be("cliente_bloqueado");
        resultado.Should().NotContain("golpe", "o motivo do bloqueio é interno");
        c.Conversa.PedidoEmAndamentoId.Should().BeNull();
    }

    // #3449 (F5, Onda 1 item 1e): fora da área o Assistente oferece a retirada na loja; sem frete e sem endereço.
    [Fact]
    public async Task Retirada_CriaPedidoSemFreteESemEndereco()
    {
        var c = new Cenario();
        c.Cliente.Enderecos.Clear();

        var resultado = await c.ExecutarAsync(new
        {
            itens = new[] { new { cardapio_item_id = c.Checkout.CardapioItemId, quantidade = 2 } },
            data_entrega = c.Checkout.DataEntrega.ToString("yyyy-MM-dd"),
            janela_id = c.Checkout.JanelaId,
            modalidade = "retirada",
            horario_retirada = "10:00",
        });

        using var json = JsonDocument.Parse(resultado);
        json.RootElement.TryGetProperty("erro", out _).Should().BeFalse(resultado);
        json.RootElement.GetProperty("modalidade").GetString().Should().Be("retirada");
        json.RootElement.GetProperty("frete").GetString().Should().Be(0m.ToString("C", new System.Globalization.CultureInfo("pt-BR")));
        var pedido = c.Checkout.PedidosAdicionados.Should().ContainSingle().Subject;
        pedido.Modalidade.Should().Be(EasyStock.Domain.Sales.ModalidadeDoPedido.Retirada);
        pedido.Observacoes.Should().Contain("10:00");
        var frete = c.Checkout.ItensAdicionados.Single(i => i.ProdutoId is null);
        frete.Subtotal.Should().Be(0m);
        pedido.Total.Valor.Should().Be(c.Checkout.ItensAdicionados.Where(i => i.ProdutoId is not null).Sum(i => i.Subtotal));
    }

    [Theory]
    [InlineData("09:00")]
    [InlineData("09:59")]
    [InlineData("18:01")]
    [InlineData("18:30")]
    public async Task Retirada_ForaDaJanela_RecusaComFatoEstruturadoSemCriarPedido(string horario)
    {
        var c = new Cenario();

        var resultado = await c.ExecutarAsync(new
        {
            itens = new[] { new { cardapio_item_id = c.Checkout.CardapioItemId, quantidade = 1 } },
            data_entrega = c.Checkout.DataEntrega.ToString("yyyy-MM-dd"),
            janela_id = c.Checkout.JanelaId,
            modalidade = "retirada",
            horario_retirada = horario,
        });

        using var json = JsonDocument.Parse(resultado);
        json.RootElement.GetProperty("erro").GetString().Should().Be("horario_retirada_fora_da_janela");
        json.RootElement.GetProperty("retirada_abre").GetString().Should().Be("10:00");
        json.RootElement.GetProperty("retirada_fecha").GetString().Should().Be("18:00");
        c.Checkout.PedidosAdicionados.Should().BeEmpty();
    }

    [Theory]
    [InlineData("10:00")]
    [InlineData("14:30")]
    [InlineData("18:00")]
    public async Task Retirada_DentroDaJanela_AceitaInclusiveOsExtremos(string horario)
    {
        var c = new Cenario();

        var resultado = await c.ExecutarAsync(new
        {
            itens = new[] { new { cardapio_item_id = c.Checkout.CardapioItemId, quantidade = 1 } },
            data_entrega = c.Checkout.DataEntrega.ToString("yyyy-MM-dd"),
            janela_id = c.Checkout.JanelaId,
            modalidade = "retirada",
            horario_retirada = horario,
        });

        resultado.Should().NotContain("\"erro\"");
        c.Checkout.PedidosAdicionados.Should().ContainSingle();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("tarde")]
    public async Task Retirada_SemHorarioValido_PedeOHorarioComAJanela(string? horario)
    {
        var c = new Cenario();

        var resultado = await c.ExecutarAsync(new
        {
            itens = new[] { new { cardapio_item_id = c.Checkout.CardapioItemId, quantidade = 1 } },
            data_entrega = c.Checkout.DataEntrega.ToString("yyyy-MM-dd"),
            janela_id = c.Checkout.JanelaId,
            modalidade = "retirada",
            horario_retirada = horario,
        });

        using var json = JsonDocument.Parse(resultado);
        json.RootElement.GetProperty("erro").GetString().Should().Be("informe_horario_retirada");
        json.RootElement.GetProperty("retirada_abre").GetString().Should().Be("10:00");
        c.Checkout.PedidosAdicionados.Should().BeEmpty();
    }

    [Fact]
    public async Task Retirada_AgendaNoHorarioEscolhido_SemJanelaESemVaga()
    {
        var c = new Cenario();
        c.Cliente.Enderecos.Clear();

        var resultado = await c.ExecutarAsync(new
        {
            itens = new[] { new { cardapio_item_id = c.Checkout.CardapioItemId, quantidade = 1 } },
            data_entrega = c.Checkout.DataEntrega.ToString("yyyy-MM-dd"),
            modalidade = "retirada",
            horario_retirada = "15:30",
        });

        resultado.Should().NotContain("\"erro\"");
        var pedido = c.Checkout.PedidosAdicionados.Should().ContainSingle().Subject;
        pedido.AgendadoParaEm.Should().Be(new DateTime(2026, 6, 2, 18, 30, 0, DateTimeKind.Utc), "15:30 em Brasília, não o início da janela de entrega (9h)");
        await c.Checkout.VagaRepo.DidNotReceiveWithAnyArgs().OcuparAsync(default, default, default, default);
    }

    [Fact]
    public async Task Retirada_HorarioJaPassado_RecusaComFatoEstruturado()
    {
        var c = new Cenario();
        c.Checkout.Relogio.Advance(new DateTimeOffset(2026, 6, 2, 17, 0, 0, TimeSpan.Zero) - c.Checkout.Relogio.GetUtcNow()); // 14:00 em Brasília

        var resultado = await c.ExecutarAsync(new
        {
            itens = new[] { new { cardapio_item_id = c.Checkout.CardapioItemId, quantidade = 1 } },
            data_entrega = c.Checkout.DataEntrega.ToString("yyyy-MM-dd"),
            modalidade = "retirada",
            horario_retirada = "11:00",
        });

        using var json = JsonDocument.Parse(resultado);
        json.RootElement.GetProperty("erro").GetString().Should().Be("horario_retirada_indisponivel");
        json.RootElement.GetProperty("motivo").GetString().Should().Be("retirada_horario_passado");
        json.RootElement.GetProperty("horario_informado").GetString().Should().Be("11:00");
        c.Checkout.PedidosAdicionados.Should().BeEmpty();
    }

    [Fact]
    public async Task PedidoEmAndamentoDaEquipe_OutrosItens_NaoCriaEEscalaParaAEquipe()
    {
        var c = new Cenario();
        c.PedidoEmAndamento(origem: "mobile", quantidade: 5);

        var resultado = await c.ExecutarAsync(new
        {
            itens = new[] { new { cardapio_item_id = c.Checkout.CardapioItemId, quantidade = 4 } },
            data_entrega = c.Checkout.DataEntrega.ToString("yyyy-MM-dd"), janela_id = c.Checkout.JanelaId,
        });

        using var json = JsonDocument.Parse(resultado);
        json.RootElement.GetProperty("erro").GetString().Should().Be("pedido_em_andamento");
        c.Checkout.PedidosAdicionados.Should().BeEmpty();
        await c.Escalador.Received(1).EscalarAsync(c.Checkout.Storefront.EmpresaId, c.Conversa, Arg.Any<string>(),
            Arg.Any<DateTime>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PedidoEmAndamentoDoAgente_MesmosItens_RecusaSemCriarNemEscalar()
    {
        var c = new Cenario();
        var pedido = c.PedidoEmAndamento(origem: "whatsapp", quantidade: 4);

        var resultado = await c.ExecutarAsync(new
        {
            itens = new[] { new { cardapio_item_id = c.Checkout.CardapioItemId, quantidade = 4 } },
            data_entrega = c.Checkout.DataEntrega.ToString("yyyy-MM-dd"), janela_id = c.Checkout.JanelaId,
        });

        using var json = JsonDocument.Parse(resultado);
        json.RootElement.GetProperty("erro").GetString().Should().Be("pedido_em_andamento");
        json.RootElement.GetProperty("pedido_id").GetGuid().Should().Be(pedido.Id);
        c.Checkout.PedidosAdicionados.Should().BeEmpty();
        await c.Escalador.DidNotReceive().EscalarAsync(Arg.Any<Guid>(), Arg.Any<Conversa>(), Arg.Any<string>(),
            Arg.Any<DateTime>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PedidoDaEquipeEmPreparando_NaoBloqueiaNovoPedido()
    {
        var c = new Cenario();
        c.UltimoPedidoDoCliente("mobile", StatusPedido.Preparando, Agora.AddMinutes(-10));

        var resultado = await c.ExecutarAsync(new
        {
            itens = new[] { new { cardapio_item_id = c.Checkout.CardapioItemId, quantidade = 1 } },
            data_entrega = c.Checkout.DataEntrega.ToString("yyyy-MM-dd"), janela_id = c.Checkout.JanelaId,
        });

        resultado.Should().NotContain("pedido_em_andamento");
        c.Checkout.PedidosAdicionados.Should().ContainSingle();
        await c.Escalador.DidNotReceive().EscalarAsync(Arg.Any<Guid>(), Arg.Any<Conversa>(), Arg.Any<string>(),
            Arg.Any<DateTime>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PedidoDaEquipeDeTresDias_NaoBloqueiaNovoPedido()
    {
        var c = new Cenario();
        c.UltimoPedidoDoCliente("mobile", StatusPedido.Aguardando, Agora.AddDays(-3));

        var resultado = await c.ExecutarAsync(new
        {
            itens = new[] { new { cardapio_item_id = c.Checkout.CardapioItemId, quantidade = 1 } },
            data_entrega = c.Checkout.DataEntrega.ToString("yyyy-MM-dd"), janela_id = c.Checkout.JanelaId,
        });

        resultado.Should().NotContain("pedido_em_andamento");
        c.Checkout.PedidosAdicionados.Should().ContainSingle();
    }

    [Fact]
    public async Task PedidoEmAndamentoComQuantidadeFracionada_EhDiferenteECEscala()
    {
        var c = new Cenario();
        c.PedidoEmAndamento(origem: "whatsapp", quantidade: 1.5m);

        var resultado = await c.ExecutarAsync(new
        {
            itens = new[] { new { cardapio_item_id = c.Checkout.CardapioItemId, quantidade = 1 } },
            data_entrega = c.Checkout.DataEntrega.ToString("yyyy-MM-dd"), janela_id = c.Checkout.JanelaId,
        });

        using var json = JsonDocument.Parse(resultado);
        json.RootElement.GetProperty("erro").GetString().Should().Be("pedido_em_andamento");
        c.Checkout.PedidosAdicionados.Should().BeEmpty();
        await c.Escalador.Received(1).EscalarAsync(c.Checkout.Storefront.EmpresaId, c.Conversa, Arg.Any<string>(),
            Arg.Any<DateTime>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PedidoEmAndamentoComLinhaSemItemDoCardapio_EhDiferenteECEscala()
    {
        var c = new Cenario();
        var pedido = c.PedidoEmAndamento(origem: "whatsapp", quantidade: 4);
        pedido.Itens.Add(new PedidoItem { Nome = "Avulso", Quantidade = 1 });

        var resultado = await c.ExecutarAsync(new
        {
            itens = new[] { new { cardapio_item_id = c.Checkout.CardapioItemId, quantidade = 4 } },
            data_entrega = c.Checkout.DataEntrega.ToString("yyyy-MM-dd"), janela_id = c.Checkout.JanelaId,
        });

        using var json = JsonDocument.Parse(resultado);
        json.RootElement.GetProperty("erro").GetString().Should().Be("pedido_em_andamento");
        c.Checkout.PedidosAdicionados.Should().BeEmpty();
        await c.Escalador.Received(1).EscalarAsync(c.Checkout.Storefront.EmpresaId, c.Conversa, Arg.Any<string>(),
            Arg.Any<DateTime>(), Arg.Any<CancellationToken>());
    }
}
