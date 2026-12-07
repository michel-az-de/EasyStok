using EasyStock.Application.Tests.Helpers;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Services.Atendimento;
using EasyStock.Application.Services.Storefront;
using EasyStock.Application.Tests.Services.Storefront;
using EasyStock.Application.Tests.UseCases.Pedidos.Cobranca;
using EasyStock.Application.UseCases.Atendimento;
using EasyStock.Application.UseCases.CriarPedido;
using EasyStock.Application.UseCases.Pedidos.Cobranca;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Domain.Sales;

namespace EasyStock.Application.Tests.UseCases.Atendimento;

public class CriarPedidoAtendimentoUseCaseTests
{
    private static readonly DateTime Agora = new(2026, 6, 1, 15, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SnapshotDoTurnoAnteriorRecusaPedidoAntesDaReserva(bool mudouIdentidade)
    {
        var c = new CheckoutCoreServiceTests.Cenario();
        var empresa = c.Storefront.EmpresaId;
        var cliente = new Cliente { Id = Guid.NewGuid(), EmpresaId = empresa, Nome = "Maria" };
        var endereco = new ClienteEndereco { Id = Guid.NewGuid(), ClienteId = cliente.Id, Cep = "01310-100" };
        cliente.Enderecos.Add(endereco);
        var clientes = Substitute.For<IClienteRepository>();
        clientes.GetByIdWithDetailsAsync(empresa, cliente.Id).Returns(cliente);
        var conversa = Conversa.Abrir(empresa, "5511999990001", Agora, clienteId: cliente.Id);
        var revisaoDoTurno = conversa.VinculoRevisao;
        if (mudouIdentidade)
        {
            conversa.CorrigirVinculoCliente(null, revisaoDoTurno);
            conversa.CorrigirVinculoCliente(cliente.Id, conversa.VinculoRevisao);
        }
        else conversa.Assumir(Agora);
        var conversas = Substitute.For<IConversaRepository>();
        conversas.EspelharLeituraComLock();
        conversas.ObterPorIdAsync(empresa, conversa.Id, Arg.Any<CancellationToken>()).Returns(conversa);
        var useCase = c.CriarPedidoAtendimento(conversas, clientes, Substitute.For<IUnitOfWork>());

        await useCase.Invoking(s => s.ExecuteAsync(new(empresa, conversa.Id, cliente.Id,
            [new(c.CardapioItemId, 2)], c.JanelaId, c.DataEntrega, endereco.Id,
            VinculoRevisaoEsperada: revisaoDoTurno, SituacaoEsperada: SituacaoConversa.Automatica)))
            .Should().ThrowAsync<RegraDeDominioVioladaException>();

        c.PedidosAdicionados.Should().BeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CorrecaoEnquantoEsperaLockRecusaPedidoComClienteAntigo(bool restaurarMesmaPessoa)
    {
        var c = new CheckoutCoreServiceTests.Cenario();
        var empresa = c.Storefront.EmpresaId;
        var cliente = new Cliente { Id = Guid.NewGuid(), EmpresaId = empresa, Nome = "Maria" };
        var endereco = new ClienteEndereco { Id = Guid.NewGuid(), ClienteId = cliente.Id, Cep = "01310-100", Padrao = true };
        cliente.Enderecos.Add(endereco);
        var clientes = Substitute.For<IClienteRepository>();
        clientes.GetByIdWithDetailsAsync(empresa, cliente.Id).Returns(cliente);
        var conversa = Conversa.Abrir(empresa, "5511999990001", Agora, clienteId: cliente.Id);
        var conversas = Substitute.For<IConversaRepository>();
        conversas.ObterPorIdAsync(empresa, conversa.Id, Arg.Any<CancellationToken>()).Returns(conversa);
        conversas.ObterPorIdComLockAsync(empresa, conversa.Id, Arg.Any<CancellationToken>()).Returns(_ =>
        {
            conversa.CorrigirVinculoCliente(null, 0);
            if (restaurarMesmaPessoa) conversa.CorrigirVinculoCliente(cliente.Id, 1);
            return conversa;
        });
        var useCase = c.CriarPedidoAtendimento(conversas, clientes, Substitute.For<IUnitOfWork>());
        await useCase.Invoking(s => s.ExecuteAsync(new(empresa, conversa.Id, cliente.Id,
            [new(c.CardapioItemId, 2)], c.JanelaId, c.DataEntrega, endereco.Id)))
            .Should().ThrowAsync<RegraDeDominioVioladaException>().WithMessage("A identidade mudou*");
        c.PedidosAdicionados.Should().BeEmpty();
    }

    [Theory]
    [InlineData(CanalConversa.WhatsApp, OrigemPedido.WhatsApp)]
    [InlineData(CanalConversa.ChatSite, OrigemPedido.Storefront)]
    public async Task OrigemDoCanalEObservacaoPorItem(CanalConversa canal, string origem)
    {
        var c = new CheckoutCoreServiceTests.Cenario();
        var empresaId = c.Storefront.EmpresaId;

        var cliente = new Cliente { Id = Guid.NewGuid(), EmpresaId = empresaId, Nome = "Maria" };
        var endereco = new ClienteEndereco { Id = Guid.NewGuid(), ClienteId = cliente.Id, Cep = "01310-100", Padrao = true,
            Logradouro = "Rua escolhida", Numero = "42", Bairro = "Centro", Cidade = "São Paulo", Estado = "SP" };
        cliente.Endereco = "Rua do cadastro antigo, 10";
        c.EntregaGeocoding.GeocodificarAsync(Arg.Any<EasyStock.Application.Ports.Output.Lookup.GeocodeQuery>(), Arg.Any<CancellationToken>())
            .Returns(new EasyStock.Application.Ports.Output.Lookup.GeocodeResultado(-23.55, -46.63, true));
        cliente.Enderecos.Add(endereco);
        var clienteRepo = Substitute.For<IClienteRepository>();
        clienteRepo.GetByIdWithDetailsAsync(empresaId, cliente.Id).Returns(cliente);

        var conversa = Conversa.Abrir(empresaId, "5511999998888", Agora, "Maria", cliente.Id, canal);
        var conversaRepo = Substitute.For<IConversaRepository>().EspelharLeituraComLock();
        conversaRepo.ObterPorIdAsync(empresaId, conversa.Id, Arg.Any<CancellationToken>()).Returns(conversa);

        var unitOfWork = Substitute.For<IUnitOfWork>();

        var useCase = c.CriarPedidoAtendimento(conversaRepo, clienteRepo, unitOfWork);

        var reservado = await useCase.ExecuteAsync(new CriarPedidoAtendimentoInput(
            EmpresaId: empresaId,
            ConversaId: conversa.Id,
            ClienteId: cliente.Id,
            Itens: new List<ItemPedidoCheckout> { new(c.CardapioItemId, 3, "sem granulado") },
            JanelaId: c.JanelaId,
            DataEntrega: c.DataEntrega,
            EnderecoId: endereco.Id,
            Observacoes: "tocar a campainha"));

        var pedido = reservado.Pedido;
        pedido.Origem.Should().Be(origem);
        pedido.Status.Should().Be(StatusPedidoMapper.AguardandoPagamento);
        pedido.ClienteId.Should().Be(cliente.Id);
        pedido.Observacoes.Should().Be("tocar a campainha");
        pedido.EnderecoEntrega.Should().Be("Rua escolhida, 42 - Centro, São Paulo/SP - CEP 01310-100");
        pedido.EntregaLat.Should().Be(-23.55);
        pedido.EntregaLng.Should().Be(-46.63);
        pedido.EnderecoConfirmadoEm.Should().Be(c.Relogio.GetUtcNow().UtcDateTime);
        endereco.Logradouro = "Rua alterada depois";
        cliente.Endereco = "Outro cadastro";
        pedido.EnderecoEntrega.Should().Contain("Rua escolhida").And.NotContain("alterada");

        var item = reservado.Itens.Should().ContainSingle().Subject;
        item.CardapioItemId.Should().Be(c.CardapioItemId);
        item.Nome.Should().Be("Brigadeiro");
        item.PrecoUnitario.Should().Be(10m);
        item.Observacao.Should().Be("sem granulado");

        await c.VagaRepo.Received(1).OcuparAsync(c.JanelaId, c.DataEntrega, pedido.Id, Arg.Any<CancellationToken>());
        conversa.PedidoEmAndamentoId.Should().Be(pedido.Id);
        await unitOfWork.Received(1).CommitAsync();
    }

    [Fact]
    public async Task OrigemDoPedidoDoChatDoSiteSegueOCanalDaConversa()
    {
        var c = new CheckoutCoreServiceTests.Cenario();
        var empresaId = c.Storefront.EmpresaId;

        var cliente = new Cliente { Id = Guid.NewGuid(), EmpresaId = empresaId, Nome = "Maria" };
        var endereco = new ClienteEndereco { Id = Guid.NewGuid(), ClienteId = cliente.Id, Cep = "01310-100", Padrao = true,
            Logradouro = "Rua escolhida", Numero = "42", Bairro = "Centro", Cidade = "São Paulo", Estado = "SP" };
        cliente.Endereco = "Rua do cadastro antigo, 10";
        c.EntregaGeocoding.GeocodificarAsync(Arg.Any<EasyStock.Application.Ports.Output.Lookup.GeocodeQuery>(), Arg.Any<CancellationToken>())
            .Returns(new EasyStock.Application.Ports.Output.Lookup.GeocodeResultado(-23.55, -46.63, true));
        cliente.Enderecos.Add(endereco);
        var clienteRepo = Substitute.For<IClienteRepository>();
        clienteRepo.GetByIdWithDetailsAsync(empresaId, cliente.Id).Returns(cliente);

        var conversa = Conversa.Abrir(empresaId, "visitante-chat-1", Agora, "Maria", cliente.Id, EasyStock.Domain.Enums.Atendimento.CanalConversa.ChatSite);
        var conversaRepo = Substitute.For<IConversaRepository>().EspelharLeituraComLock();
        conversaRepo.ObterPorIdAsync(empresaId, conversa.Id, Arg.Any<CancellationToken>()).Returns(conversa);

        var unitOfWork = Substitute.For<IUnitOfWork>();

        var useCase = c.CriarPedidoAtendimento(conversaRepo, clienteRepo, unitOfWork);

        var reservado = await useCase.ExecuteAsync(new CriarPedidoAtendimentoInput(
            EmpresaId: empresaId,
            ConversaId: conversa.Id,
            ClienteId: cliente.Id,
            Itens: new List<ItemPedidoCheckout> { new(c.CardapioItemId, 3, "sem granulado") },
            JanelaId: c.JanelaId,
            DataEntrega: c.DataEntrega,
            EnderecoId: endereco.Id,
            Observacoes: "tocar a campainha"));

        var pedido = reservado.Pedido;
        pedido.Origem.Should().Be(OrigemPedido.Storefront).And.Be("storefront");
    }

    [Fact]
    public async Task PedidoNasceComNomeTelefoneEAptoDoCliente()
    {
        // #1474 B4: sem o retrato do cliente, o KDS e as Entregas mostravam "Cliente sem nome".
        var c = new CheckoutCoreServiceTests.Cenario();
        var empresaId = c.Storefront.EmpresaId;

        var cliente = new Cliente
        {
            Id = Guid.NewGuid(), EmpresaId = empresaId, Nome = "Maria Souza", Telefone = "+5511999998888", Apt = "12B"
        };
        var endereco = new ClienteEndereco { Id = Guid.NewGuid(), ClienteId = cliente.Id, Cep = "01310-100", Padrao = true };
        cliente.Enderecos.Add(endereco);
        var clienteRepo = Substitute.For<IClienteRepository>();
        clienteRepo.GetByIdWithDetailsAsync(empresaId, cliente.Id).Returns(cliente);

        var conversa = Conversa.Abrir(empresaId, "5511999998888", Agora, "Maria", cliente.Id);
        var conversaRepo = Substitute.For<IConversaRepository>().EspelharLeituraComLock();
        conversaRepo.ObterPorIdAsync(empresaId, conversa.Id, Arg.Any<CancellationToken>()).Returns(conversa);

        var useCase = c.CriarPedidoAtendimento(conversaRepo, clienteRepo, Substitute.For<IUnitOfWork>());

        var reservado = await useCase.ExecuteAsync(new CriarPedidoAtendimentoInput(
            EmpresaId: empresaId,
            ConversaId: conversa.Id,
            ClienteId: cliente.Id,
            Itens: new List<ItemPedidoCheckout> { new(c.CardapioItemId, 1) },
            JanelaId: c.JanelaId,
            DataEntrega: c.DataEntrega,
            EnderecoId: endereco.Id));

        reservado.Pedido.ClienteNome.Should().Be("Maria Souza");
        reservado.Pedido.ClienteTelefone.Should().Be("+5511999998888");
        reservado.Pedido.ClienteApt.Should().Be("12B");
    }

    [Fact]
    public async Task ConversaDeOutroCliente_RecusaSemCriarPedido()
    {
        var c = new CheckoutCoreServiceTests.Cenario();
        var empresaId = c.Storefront.EmpresaId;

        var cliente = new Cliente { Id = Guid.NewGuid(), EmpresaId = empresaId, Nome = "Maria" };
        var endereco = new ClienteEndereco { Id = Guid.NewGuid(), ClienteId = cliente.Id, Cep = "01310-100", Padrao = true };
        cliente.Enderecos.Add(endereco);
        var clienteRepo = Substitute.For<IClienteRepository>();
        clienteRepo.GetByIdWithDetailsAsync(empresaId, cliente.Id).Returns(cliente);

        var conversa = Conversa.Abrir(empresaId, "5511999998888", Agora, "Joana", Guid.NewGuid());
        var conversaRepo = Substitute.For<IConversaRepository>().EspelharLeituraComLock();
        conversaRepo.ObterPorIdAsync(empresaId, conversa.Id, Arg.Any<CancellationToken>()).Returns(conversa);

        var unitOfWork = Substitute.For<IUnitOfWork>();
        var useCase = c.CriarPedidoAtendimento(conversaRepo, clienteRepo, unitOfWork);

        var act = () => useCase.ExecuteAsync(new CriarPedidoAtendimentoInput(
            EmpresaId: empresaId,
            ConversaId: conversa.Id,
            ClienteId: cliente.Id,
            Itens: new List<ItemPedidoCheckout> { new(c.CardapioItemId, 1) },
            JanelaId: c.JanelaId,
            DataEntrega: c.DataEntrega,
            EnderecoId: endereco.Id));

        var erro = await act.Should().ThrowAsync<RegraDeDominioVioladaException>();
        // #1474: o console mostra o detail para a dona; nada de GUID na mensagem.
        erro.Which.Message.Should().NotContain(cliente.Id.ToString()).And.NotContain(conversa.Id.ToString());
        await c.VagaRepo.DidNotReceiveWithAnyArgs().OcuparAsync(default, default, default, default);
        conversa.PedidoEmAndamentoId.Should().BeNull();
        await unitOfWork.DidNotReceive().CommitAsync();
    }
    [Fact]
    public async Task EnderecoDeOutroCliente_RecusaComTextoHumano()
    {
        var c = new CheckoutCoreServiceTests.Cenario();
        var empresaId = c.Storefront.EmpresaId;

        var cliente = new Cliente { Id = Guid.NewGuid(), EmpresaId = empresaId, Nome = "Maria" };
        cliente.Enderecos.Add(new ClienteEndereco { Id = Guid.NewGuid(), ClienteId = cliente.Id, Cep = "01310-100", Padrao = true });
        var clienteRepo = Substitute.For<IClienteRepository>();
        clienteRepo.GetByIdWithDetailsAsync(empresaId, cliente.Id).Returns(cliente);

        var conversa = Conversa.Abrir(empresaId, "5511999998888", Agora, "Maria", cliente.Id);
        var conversaRepo = Substitute.For<IConversaRepository>().EspelharLeituraComLock();
        conversaRepo.ObterPorIdAsync(empresaId, conversa.Id, Arg.Any<CancellationToken>()).Returns(conversa);

        var useCase = c.CriarPedidoAtendimento(conversaRepo, clienteRepo, Substitute.For<IUnitOfWork>());
        var enderecoAlheio = Guid.NewGuid();

        var act = () => useCase.ExecuteAsync(new CriarPedidoAtendimentoInput(
            EmpresaId: empresaId,
            ConversaId: conversa.Id,
            ClienteId: cliente.Id,
            Itens: new List<ItemPedidoCheckout> { new(c.CardapioItemId, 1) },
            JanelaId: c.JanelaId,
            DataEntrega: c.DataEntrega,
            EnderecoId: enderecoAlheio));

        var erro = await act.Should().ThrowAsync<RegraDeDominioVioladaException>();
        erro.Which.Message.Should().Contain("endereço").And.NotContain(enderecoAlheio.ToString());
    }

    private static (CriarPedidoAtendimentoUseCase UseCase, Guid EmpresaId, Conversa Conversa, Cliente Cliente, ClienteEndereco Endereco)
        MontarUseCase(CheckoutCoreServiceTests.Cenario c)
    {
        var empresaId = c.Storefront.EmpresaId;
        var cliente = new Cliente { Id = Guid.NewGuid(), EmpresaId = empresaId, Nome = "Maria" };
        var endereco = new ClienteEndereco { Id = Guid.NewGuid(), ClienteId = cliente.Id, Cep = "01310-100", Padrao = true };
        cliente.Enderecos.Add(endereco);
        var clienteRepo = Substitute.For<IClienteRepository>();
        clienteRepo.GetByIdWithDetailsAsync(empresaId, cliente.Id).Returns(cliente);
        var conversa = Conversa.Abrir(empresaId, "5511999998888", Agora, "Maria", cliente.Id);
        var conversaRepo = Substitute.For<IConversaRepository>().EspelharLeituraComLock();
        conversaRepo.ObterPorIdAsync(empresaId, conversa.Id, Arg.Any<CancellationToken>()).Returns(conversa);
        return (c.CriarPedidoAtendimento(conversaRepo, clienteRepo, Substitute.For<IUnitOfWork>()), empresaId, conversa, cliente, endereco);
    }

    [Fact]
    public async Task Entrega_SemEnderecoEFeitaSemRetirada_Recusa()
    {
        var c = new CheckoutCoreServiceTests.Cenario();
        var (useCase, empresaId, conversa, cliente, _) = MontarUseCase(c);

        var act = () => useCase.ExecuteAsync(new CriarPedidoAtendimentoInput(empresaId, conversa.Id, cliente.Id,
            [new(c.CardapioItemId, 1)], c.JanelaId, c.DataEntrega, EnderecoId: null));

        await act.Should().ThrowAsync<RegraDeDominioVioladaException>().WithMessage("*endereço*");
        c.PedidosAdicionados.Should().BeEmpty();
    }

    [Fact]
    public async Task Entrega_CotaFreteMaiorQueZero()
    {
        var c = new CheckoutCoreServiceTests.Cenario();
        var (useCase, empresaId, conversa, cliente, endereco) = MontarUseCase(c);

        var reservado = await useCase.ExecuteAsync(new CriarPedidoAtendimentoInput(empresaId, conversa.Id, cliente.Id,
            [new(c.CardapioItemId, 1)], c.JanelaId, c.DataEntrega, endereco.Id));

        reservado.ItemFrete.PrecoUnitario.Should().BeGreaterThan(0m);
        reservado.Pedido.Modalidade.Should().NotBe(ModalidadeDoPedido.Retirada);
        reservado.Pedido.AgendadoParaEm.Should().Be(new DateTime(2026, 6, 2, 12, 0, 0, DateTimeKind.Utc), "janela de entrega 9h em Brasília");
    }

    [Fact]
    public async Task Retirada_AgendaNoHorarioEscolhidoENaoNaJanelaDeEntregaESemVaga()
    {
        var c = new CheckoutCoreServiceTests.Cenario();
        var (useCase, empresaId, conversa, cliente, _) = MontarUseCase(c);

        var reservado = await useCase.ExecuteAsync(new CriarPedidoAtendimentoInput(empresaId, conversa.Id, cliente.Id,
            [new(c.CardapioItemId, 1)], Guid.Empty, c.DataEntrega, EnderecoId: null, HorarioRetirada: new TimeOnly(15, 30)));

        reservado.Pedido.AgendadoParaEm.Should().Be(new DateTime(2026, 6, 2, 18, 30, 0, DateTimeKind.Utc), "15:30 em Brasília (UTC-3)");
        reservado.ItemFrete.PrecoUnitario.Should().Be(0m);
        await c.VagaRepo.DidNotReceiveWithAnyArgs().OcuparAsync(default, default, default, default);
    }

    [Fact]
    public async Task Retirada_HorarioJaPassadoNoDia_RecusaSemCriarPedido()
    {
        var c = new CheckoutCoreServiceTests.Cenario();
        c.Relogio.Advance(new DateTimeOffset(2026, 6, 2, 17, 0, 0, TimeSpan.Zero) - c.Relogio.GetUtcNow()); // 14:00 em Brasília
        var (useCase, empresaId, conversa, cliente, _) = MontarUseCase(c);

        var act = () => useCase.ExecuteAsync(new CriarPedidoAtendimentoInput(empresaId, conversa.Id, cliente.Id,
            [new(c.CardapioItemId, 1)], Guid.Empty, c.DataEntrega, EnderecoId: null, HorarioRetirada: new TimeOnly(11, 0)));

        (await act.Should().ThrowAsync<RegraDeDominioVioladaException>()).WithMessage(CheckoutCoreService.RetiradaHorarioPassado);
        c.PedidosAdicionados.Should().BeEmpty();
    }

    [Fact]
    public async Task Retirada_HorarioAbaixoDoPrazoDePreparo_Recusa()
    {
        var c = new CheckoutCoreServiceTests.Cenario();
        c.Relogio.Advance(new DateTimeOffset(2026, 6, 2, 17, 0, 0, TimeSpan.Zero) - c.Relogio.GetUtcNow()); // 14:00; preparo 60 + respiro 40 -> 15:40
        var (useCase, empresaId, conversa, cliente, _) = MontarUseCase(c);

        var act = () => useCase.ExecuteAsync(new CriarPedidoAtendimentoInput(empresaId, conversa.Id, cliente.Id,
            [new(c.CardapioItemId, 1)], Guid.Empty, c.DataEntrega, EnderecoId: null, HorarioRetirada: new TimeOnly(15, 0)));

        (await act.Should().ThrowAsync<RegraDeDominioVioladaException>()).WithMessage(CheckoutCoreService.RetiradaAbaixoDoPrazo);
        c.PedidosAdicionados.Should().BeEmpty();
    }

    [Fact]
    public async Task JanelaAbaixoDoPrazoDaConfiguracao_Recusa()
    {
        // S16: janela 9-12h no dia da entrega; agora 08:00 em Brasília; padrão 60 + respiro 40 → 09:40.
        var c = new CheckoutCoreServiceTests.Cenario();
        c.Relogio.Advance(new DateTimeOffset(2026, 6, 2, 11, 0, 0, TimeSpan.Zero) - c.Relogio.GetUtcNow());
        var empresaId = c.Storefront.EmpresaId;

        var cliente = new Cliente { Id = Guid.NewGuid(), EmpresaId = empresaId, Nome = "Maria" };
        var endereco = new ClienteEndereco { Id = Guid.NewGuid(), ClienteId = cliente.Id, Cep = "01310-100", Padrao = true };
        cliente.Enderecos.Add(endereco);
        var clienteRepo = Substitute.For<IClienteRepository>();
        clienteRepo.GetByIdWithDetailsAsync(empresaId, cliente.Id).Returns(cliente);

        var conversa = Conversa.Abrir(empresaId, "5511999998888", Agora, "Maria", cliente.Id);
        var conversaRepo = Substitute.For<IConversaRepository>().EspelharLeituraComLock();
        conversaRepo.ObterPorIdAsync(empresaId, conversa.Id, Arg.Any<CancellationToken>()).Returns(conversa);

        var unitOfWork = Substitute.For<IUnitOfWork>();
        var useCase = c.CriarPedidoAtendimento(conversaRepo, clienteRepo, unitOfWork);

        var act = () => useCase.ExecuteAsync(new CriarPedidoAtendimentoInput(
            EmpresaId: empresaId,
            ConversaId: conversa.Id,
            ClienteId: cliente.Id,
            Itens: new List<ItemPedidoCheckout> { new(c.CardapioItemId, 1) },
            JanelaId: c.JanelaId,
            DataEntrega: c.DataEntrega,
            EnderecoId: endereco.Id));

        (await act.Should().ThrowAsync<RegraDeDominioVioladaException>()).WithMessage(CheckoutCoreService.JanelaAbaixoDoPrazo);
        conversa.PedidoEmAndamentoId.Should().BeNull();
        await unitOfWork.DidNotReceive().CommitAsync();
    }

    [Fact]
    public async Task RecusaBloqueado()
    {
        var c = new CheckoutCoreServiceTests.Cenario();
        var empresaId = c.Storefront.EmpresaId;

        var cliente = new Cliente { Id = Guid.NewGuid(), EmpresaId = empresaId, Nome = "Maria" };
        var endereco = new ClienteEndereco { Id = Guid.NewGuid(), ClienteId = cliente.Id, Cep = "01310-100", Padrao = true };
        cliente.Enderecos.Add(endereco);
        cliente.Bloquear("não pagou", Agora);
        var clienteRepo = Substitute.For<IClienteRepository>();
        clienteRepo.GetByIdWithDetailsAsync(empresaId, cliente.Id).Returns(cliente);

        var conversa = Conversa.Abrir(empresaId, "5511999998888", Agora, "Maria", cliente.Id);
        var conversaRepo = Substitute.For<IConversaRepository>().EspelharLeituraComLock();
        conversaRepo.ObterPorIdAsync(empresaId, conversa.Id, Arg.Any<CancellationToken>()).Returns(conversa);

        var unitOfWork = Substitute.For<IUnitOfWork>();
        var useCase = c.CriarPedidoAtendimento(conversaRepo, clienteRepo, unitOfWork);

        var act = () => useCase.ExecuteAsync(new CriarPedidoAtendimentoInput(
            EmpresaId: empresaId,
            ConversaId: conversa.Id,
            ClienteId: cliente.Id,
            Itens: new List<ItemPedidoCheckout> { new(c.CardapioItemId, 1) },
            JanelaId: c.JanelaId,
            DataEntrega: c.DataEntrega,
            EnderecoId: endereco.Id));

        (await act.Should().ThrowAsync<ClienteBloqueadoException>())
            .Which.Codigo.Should().Be("cliente_bloqueado");
        await c.VagaRepo.DidNotReceiveWithAnyArgs().OcuparAsync(default, default, default, default);
        conversa.PedidoEmAndamentoId.Should().BeNull();
        await unitOfWork.DidNotReceive().CommitAsync();
    }

    [Fact]
    public async Task ForaDeAreaLiberado_PedidoRequerAprovacao()
    {
        var (reservado, _) = await CriarNaConversa(foraDeAreaLiberado: true);

        reservado.Pedido.RequerAprovacao.Should().BeTrue("a dona liberou o lead fora de área (S14)");
        reservado.Pedido.MotivoRequerAprovacao.Should().Be(CriarPedidoAtendimentoUseCase.MotivoForaDeArea);
    }

    [Fact]
    public async Task SemLiberacao_PedidoNaoRequerAprovacao()
    {
        var (reservado, _) = await CriarNaConversa(foraDeAreaLiberado: null);

        reservado.Pedido.RequerAprovacao.Should().BeFalse();
        reservado.Pedido.MotivoRequerAprovacao.Should().BeNull();
    }

    [Fact]
    public async Task ForaDeAreaLiberado_PagoVaiParaAprovacaoDaBaba()
    {
        var (reservado, _) = await CriarNaConversa(foraDeAreaLiberado: true);
        var f = new CobrancaPedidoFixture(pedido: reservado.Pedido);
        f.AdicionarOnline();

        var r = await f.Confirmar().ExecuteAsync(new ConfirmarPagamentoPedidoInput(
            reservado.Pedido.Id, PagamentoExternoId: "pay-1", StatusPagamento: "approved",
            ValorPago: reservado.Pedido.Total.Valor, MetodoPagamentoExterno: "pix",
            TipoPagamentoExterno: "bank_transfer", PagoEm: CobrancaPedidoFixture.Agora));

        r.Confirmado.Should().BeTrue();
        reservado.Pedido.Status.Should().Be(StatusPedidoMapper.AguardandoAprovacaoBaba,
            "pedido fora de área pago espera a dona, não vai direto para a cozinha");
    }

    [Fact]
    public async Task MarcaDestinatarioComoPediu()
    {
        // S30: quem recebeu campanha nos últimos 7 dias e pede pela conversa conta como conversão.
        var c = new CheckoutCoreServiceTests.Cenario();
        var empresaId = c.Storefront.EmpresaId;

        var cliente = new Cliente { Id = Guid.NewGuid(), EmpresaId = empresaId, Nome = "Maria" };
        var endereco = new ClienteEndereco { Id = Guid.NewGuid(), ClienteId = cliente.Id, Cep = "01310-100", Padrao = true };
        cliente.Enderecos.Add(endereco);
        var clienteRepo = Substitute.For<IClienteRepository>();
        clienteRepo.GetByIdWithDetailsAsync(empresaId, cliente.Id).Returns(cliente);

        var conversa = Conversa.Abrir(empresaId, "5511999998888", Agora, "Maria", cliente.Id);
        var conversaRepo = Substitute.For<IConversaRepository>().EspelharLeituraComLock();
        conversaRepo.ObterPorIdAsync(empresaId, conversa.Id, Arg.Any<CancellationToken>()).Returns(conversa);

        var agora = c.Relogio.GetUtcNow().UtcDateTime;
        var campanha = EasyStock.Domain.Entities.Campanhas.Campanha.Criar(empresaId, Guid.NewGuid(),
            new EasyStock.Domain.Entities.Campanhas.DadosCampanha("Bolo de fubá", "Oi {{nome}}", null, null,
                EasyStock.Domain.Entities.Campanhas.FiltroCampanha.ParaTodos, [], null, false, null),
            agora.AddDays(-3));
        var destinatario = EasyStock.Domain.Entities.Campanhas.CampanhaDestinatario.Criar(campanha, cliente.Id);
        destinatario.Enfileirar(1, Guid.NewGuid());
        destinatario.MarcarEnviado(agora.AddDays(-2));
        c.CampanhaRepo.ObterEnviadoParaAtribuirAsync(empresaId, cliente.Id, agora.AddDays(-7), Arg.Any<CancellationToken>())
            .Returns(destinatario);

        var unitOfWork = Substitute.For<IUnitOfWork>();
        var useCase = c.CriarPedidoAtendimento(conversaRepo, clienteRepo, unitOfWork);

        var reservado = await useCase.ExecuteAsync(new CriarPedidoAtendimentoInput(
            EmpresaId: empresaId,
            ConversaId: conversa.Id,
            ClienteId: cliente.Id,
            Itens: new List<ItemPedidoCheckout> { new(c.CardapioItemId, 1) },
            JanelaId: c.JanelaId,
            DataEntrega: c.DataEntrega,
            EnderecoId: endereco.Id));

        destinatario.Status.Should().Be(EasyStock.Domain.Enums.Campanhas.StatusCampanhaDestinatario.Pediu);
        destinatario.PedidoId.Should().Be(reservado.Pedido.Id);
        await unitOfWork.Received(1).CommitAsync();
    }

    // #2928 S4: o pedido nasce com o anúncio que valia na conversa, e não muda se a conversa mudar depois.
    [Fact]
    public async Task PedidoNasceComAOrigemDoAnuncioDaConversa()
    {
        var origem = EasyStock.Domain.ValueObjects.OrigemAnuncio.DoAnuncioWhatsApp("111", "Promo", "ctwa", new DateTimeOffset(Agora));

        var (reservado, conversa) = await CriarNaConversa(null, origem);

        reservado.Pedido.OrigemAnuncio.Should().BeSameAs(origem);
        conversa.OrigemAnuncio.Should().BeSameAs(origem);
    }

    [Fact]
    public async Task ConversaSemAnuncio_PedidoSemOrigem()
    {
        var (reservado, _) = await CriarNaConversa(null);

        reservado.Pedido.OrigemAnuncio.Should().BeNull();
    }

    private static async Task<(PedidoReservado Reservado, Conversa Conversa)> CriarNaConversa(
        bool? foraDeAreaLiberado, EasyStock.Domain.ValueObjects.OrigemAnuncio? origem = null)
    {
        var c = new CheckoutCoreServiceTests.Cenario();
        var empresaId = c.Storefront.EmpresaId;

        var cliente = new Cliente { Id = Guid.NewGuid(), EmpresaId = empresaId, Nome = "Maria" };
        var endereco = new ClienteEndereco { Id = Guid.NewGuid(), ClienteId = cliente.Id, Cep = "01310-100", Padrao = true };
        cliente.Enderecos.Add(endereco);
        var clienteRepo = Substitute.For<IClienteRepository>();
        clienteRepo.GetByIdWithDetailsAsync(empresaId, cliente.Id).Returns(cliente);

        var conversa = Conversa.Abrir(empresaId, "5511999998888", Agora, "Maria", cliente.Id);
        ContextoConversaJson.Gravar(conversa, ContextoConversaJson.ForaDeAreaLiberado, foraDeAreaLiberado);
        conversa.RegistrarOrigemAnuncio(origem);
        var conversaRepo = Substitute.For<IConversaRepository>().EspelharLeituraComLock();
        conversaRepo.ObterPorIdAsync(empresaId, conversa.Id, Arg.Any<CancellationToken>()).Returns(conversa);

        var useCase = c.CriarPedidoAtendimento(conversaRepo, clienteRepo, Substitute.For<IUnitOfWork>());

        var reservado = await useCase.ExecuteAsync(new CriarPedidoAtendimentoInput(
            EmpresaId: empresaId,
            ConversaId: conversa.Id,
            ClienteId: cliente.Id,
            Itens: new List<ItemPedidoCheckout> { new(c.CardapioItemId, 2) },
            JanelaId: c.JanelaId,
            DataEntrega: c.DataEntrega,
            EnderecoId: endereco.Id));

        return (reservado, conversa);
    }

    // ── #3651 parte 2: pedido do visitante do site em conferência, sem cliente e sem ler o cadastro ──

    private static readonly EasyStock.Application.UseCases.Atendimento.Endereco.EnderecoNormalizado Paulista =
        new("01310100", "Avenida Paulista", "1000", null, "Bela Vista", "São Paulo", "SP", null);

    private sealed record CenarioConferencia(
        CheckoutCoreServiceTests.Cenario Checkout, Conversa Conversa, IClienteRepository Clientes,
        IConversaRepository Conversas, CriarPedidoAtendimentoUseCase UseCase)
    {
        public CriarPedidoAtendimentoInput Input(bool retirada = false, Guid? clienteId = null) => new(
            Checkout.Storefront.EmpresaId, Conversa.Id, clienteId, [new(Checkout.CardapioItemId, 2)],
            retirada ? Guid.Empty : Checkout.JanelaId, Checkout.DataEntrega, null,
            HorarioRetirada: retirada ? new TimeOnly(14, 0) : null);
    }

    private static CenarioConferencia Conferencia(
        EasyStock.Application.UseCases.Atendimento.Endereco.EnderecoNormalizado? confirmado = null, bool semEndereco = false,
        CanalConversa canal = CanalConversa.ChatSite)
    {
        var c = new CheckoutCoreServiceTests.Cenario();
        var empresa = c.Storefront.EmpresaId;
        var conversa = Conversa.Abrir(empresa, canal == CanalConversa.WhatsApp ? "5511999990000" : "sessao-1", Agora, "Visitante", canal: canal);
        conversa.RegistrarContatoInformado(ContatoInformadoVisitante.Criar("Joana Visitante", "11999990000", null, true, Agora));
        conversa.ExigirConferenciaCliente();
        if (!semEndereco)
            ContextoConversaJson.Gravar(conversa, ContextoConversaJson.EnderecoConfirmadoSite, confirmado ?? Paulista);
        c.EntregaGeocoding.GeocodificarAsync(Arg.Any<EasyStock.Application.Ports.Output.Lookup.GeocodeQuery>(), Arg.Any<CancellationToken>())
            .Returns(new EasyStock.Application.Ports.Output.Lookup.GeocodeResultado(-23.55, -46.63, true));
        var clientes = Substitute.For<IClienteRepository>();
        var conversas = Substitute.For<IConversaRepository>().EspelharLeituraComLock();
        conversas.ObterPorIdAsync(empresa, conversa.Id, Arg.Any<CancellationToken>()).Returns(conversa);
        return new(c, conversa, clientes, conversas, c.CriarPedidoAtendimento(conversas, clientes, Substitute.For<IUnitOfWork>()));
    }

    [Fact]
    public async Task Conferencia_CriaPedidoSemClienteComRetratoDaConversaESemLerOCadastro()
    {
        var x = Conferencia();

        var reservado = await x.UseCase.ExecuteAsync(x.Input());

        var pedido = reservado.Pedido;
        pedido.ClienteId.Should().BeNull();
        pedido.ClienteNome.Should().Be("Joana Visitante");
        pedido.ClienteTelefone.Should().Be("+5511999990000");
        pedido.EnderecoEntrega.Should().Contain("Avenida Paulista, 1000");
        x.Conversa.PedidoEmAndamentoId.Should().Be(pedido.Id);
        ContextoConversaJson.Ler<EasyStock.Application.UseCases.Atendimento.Endereco.EnderecoNormalizado>(
            x.Conversa, ContextoConversaJson.EnderecoConfirmadoSite).Should().BeNull();
        x.Clientes.ReceivedCalls().Should().BeEmpty("o cadastro antigo nunca é lido nem alterado");
        x.Checkout.CampanhaRepo.ReceivedCalls().Should().BeEmpty("sem cliente não há atribuição de campanha");
        await x.Checkout.ClientesSite.Received(1).ExisteBloqueadoPorTelefoneAsync(
            x.Checkout.Storefront.EmpresaId, "+5511999990000", Arg.Any<string>(), Arg.Any<CancellationToken>());
        x.Checkout.ClientesSite.ReceivedCalls().Should().ContainSingle("só a flag de bloqueio");
    }

    [Fact]
    public async Task Conferencia_Retirada_NaoExigeEndereco()
    {
        var x = Conferencia(semEndereco: true);

        var reservado = await x.UseCase.ExecuteAsync(x.Input(retirada: true));

        reservado.Pedido.ClienteId.Should().BeNull();
    }

    [Fact]
    public async Task Conferencia_TelefoneBloqueado_RecusaSemPedido()
    {
        var x = Conferencia();
        x.Checkout.ClientesSite.ExisteBloqueadoPorTelefoneAsync(Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(true);

        await x.UseCase.Invoking(u => u.ExecuteAsync(x.Input())).Should().ThrowAsync<ClienteBloqueadoException>();

        x.Checkout.PedidosAdicionados.Should().BeEmpty();
        x.Clientes.ReceivedCalls().Should().BeEmpty();
    }

    [Theory]
    [InlineData("sem")]
    [InlineData("incompleto")]
    [InlineData("fora")]
    public async Task Conferencia_EnderecoAusenteIncompletoOuForaDaArea_Recusa(string caso)
    {
        var x = caso switch
        {
            "sem" => Conferencia(semEndereco: true),
            "incompleto" => Conferencia(Paulista with { Numero = null }),
            _ => Conferencia(Paulista with { Cep = "20000000" }),
        };

        await x.UseCase.Invoking(u => u.ExecuteAsync(x.Input())).Should().ThrowAsync<RegraDeDominioVioladaException>();

        x.Checkout.PedidosAdicionados.Should().BeEmpty();
        x.Conversa.PedidoEmAndamentoId.Should().BeNull();
    }

    [Fact]
    public async Task Conferencia_ResolvidaEnquantoEsperaATrava_Recusa()
    {
        var x = Conferencia();
        var empresa = x.Checkout.Storefront.EmpresaId;
        x.Conversas.ObterPorIdComLockAsync(empresa, x.Conversa.Id, Arg.Any<CancellationToken>()).Returns(_ =>
        {
            x.Conversa.CorrigirVinculoCliente(Guid.NewGuid(), x.Conversa.VinculoRevisao);
            return x.Conversa;
        });

        await x.UseCase.Invoking(u => u.ExecuteAsync(x.Input()))
            .Should().ThrowAsync<ContextoPedidoAtendimentoAlteradoException>();

        x.Checkout.PedidosAdicionados.Should().BeEmpty();
    }

    [Fact]
    public async Task Conferencia_EnderecoValidadoDepoisSemConfirmar_Recusa()
    {
        var x = Conferencia();
        ContextoConversaJson.Gravar(x.Conversa, ContextoConversaJson.EnderecoPendente, Paulista);

        await x.UseCase.Invoking(u => u.ExecuteAsync(x.Input())).Should().ThrowAsync<RegraDeDominioVioladaException>();
    }

    [Fact]
    public async Task Conferencia_WhatsAppEmRevisao_SegueRecusado()
    {
        var x = Conferencia(canal: CanalConversa.WhatsApp);

        await x.UseCase.Invoking(u => u.ExecuteAsync(x.Input())).Should().ThrowAsync<RegraDeDominioVioladaException>();

        x.Checkout.PedidosAdicionados.Should().BeEmpty();
        x.Checkout.ClientesSite.ReceivedCalls().Should().BeEmpty();
    }

    [Fact]
    public async Task Conferencia_ClienteRetiradoPeloConsole_SegueBarrado()
    {
        var x = Conferencia();
        x.Conversa.CorrigirVinculoCliente(Guid.NewGuid(), x.Conversa.VinculoRevisao);
        x.Conversa.CorrigirVinculoCliente(null, x.Conversa.VinculoRevisao);

        await x.UseCase.Invoking(u => u.ExecuteAsync(x.Input())).Should().ThrowAsync<RegraDeDominioVioladaException>();

        x.Checkout.PedidosAdicionados.Should().BeEmpty();
    }

    [Fact]
    public async Task SemClienteNoInput_ConversaComCliente_Recusa()
    {
        var x = Conferencia();
        x.Conversa.CorrigirVinculoCliente(Guid.NewGuid(), x.Conversa.VinculoRevisao);

        await x.UseCase.Invoking(u => u.ExecuteAsync(x.Input())).Should().ThrowAsync<RegraDeDominioVioladaException>();

        x.Checkout.PedidosAdicionados.Should().BeEmpty();
    }
}
