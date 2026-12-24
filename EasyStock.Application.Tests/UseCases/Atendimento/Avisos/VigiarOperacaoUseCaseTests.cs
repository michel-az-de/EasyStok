using EasyStock.Application.Ports.Output.Persistence;
using System.Text.Json;
using EasyStock.Application.Ports.Output.Notifications;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Services.Notifications;
using EasyStock.Application.UseCases.Atendimento.Avisos;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Notifications;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace EasyStock.Application.Tests.UseCases.Atendimento.Avisos;

/// <summary>#2096: a vigia avisa uma vez cada coisa que nenhum fato do sistema avisa sozinho.</summary>
public class VigiarOperacaoUseCaseTests
{
    // 15:00 UTC = 12:00 de Brasília: depois da hora do resumo do freezer.
    private static readonly DateTime Agora = new(2026, 10, 27, 15, 0, 0, DateTimeKind.Utc);

    private readonly Guid _empresaId = Guid.NewGuid();
    private readonly IConfiguracaoAtendimentoRepository _configuracoes = Substitute.For<IConfiguracaoAtendimentoRepository>();
    private readonly IVigiaOperacaoQuery _consultas = Substitute.For<IVigiaOperacaoQuery>();
    private readonly IEventoNotificacaoRepository _eventos = Substitute.For<IEventoNotificacaoRepository>();
    private readonly INotificadorService _notificador = Substitute.For<INotificadorService>();
    private readonly IUnitOfWork _uow = Substitute.For<IUnitOfWork>();
    private readonly INotificacaoRepository _notificacoes = Substitute.For<INotificacaoRepository>();
    private readonly PrazosOptions _prazos = new();

    public VigiarOperacaoUseCaseTests()
    {
        _consultas.ListarProntosSemEntregadorAsync(default, default, default, default).ReturnsForAnyArgs([]);
        _consultas.ListarEncomendasAsync(default, default, default, default).ReturnsForAnyArgs([]);
        _consultas.ListarFreezerParaConferirAsync(default, default, default, default).ReturnsForAnyArgs([]);
        _consultas.ListarPedidosAbertosComClienteAsync(default, default, default).ReturnsForAnyArgs([]);
        _consultas.ContarPedidosParadosAsync(default, default).ReturnsForAnyArgs(new PedidosParados(0, null));
        _consultas.ObterSituacaoDoCaixaAsync(default).ReturnsForAnyArgs(new SituacaoDoCaixa(false, null));
        Avisos(AvisosOperacao.Padrao);
    }

    private void Avisos(AvisosOperacao avisos)
    {
        var c = ConfiguracaoAtendimento.CriarPadrao(_empresaId);
        c.DefinirAvisos(avisos);
        _configuracoes.GetOrDefaultAsync(_empresaId).Returns(c);
    }

    private VigiarOperacaoUseCase Criar() => new(_configuracoes, _consultas, _eventos, _notificador, _notificacoes, _uow,
        Options.Create(_prazos), NullLogger<VigiarOperacaoUseCase>.Instance);

    private List<(TipoEventoNotificacao Tipo, JsonElement Payload, string Correlacao)> Enfileirados() =>
        _notificador.ReceivedCalls()
            .Where(c => c.GetMethodInfo().Name == nameof(INotificadorService.EnfileirarEventoAsync))
            .Select(c => c.GetArguments())
            .Select(a => ((TipoEventoNotificacao)a[0]!, JsonDocument.Parse((string)a[2]!).RootElement, (string)a[5]!))
            .ToList();

    [Fact]
    public async Task ProntoParadoSemEntregadorViraPrazoEstouradoComOTempo()
    {
        var pedido = Guid.NewGuid();
        _consultas.ListarProntosSemEntregadorAsync(_empresaId, Agora.AddHours(-24), Agora.AddMinutes(-15), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns([new PedidoProntoSemEntregador(pedido, "Maria Souza", Agora.AddMinutes(-20))]);

        var r = await Criar().ExecuteAsync(_empresaId, Agora);

        r.ProntosSemEntregador.Should().Be(1);
        var (tipo, payload, correlacao) = Enfileirados().Single();
        tipo.Should().Be(TipoEventoNotificacao.PrazoEstourado);
        correlacao.Should().Be($"prazo:pronto_sem_entregador:{pedido:N}");
        payload.GetProperty("aviso").GetString().Should().Be(CodigosAviso.ProntoSemEntregador);
        payload.GetProperty("atraso_texto").GetString().Should().Be("20 minutos");
        payload.GetProperty("cliente").GetString().Should().Be("Maria");
        await _uow.Received(1).CommitAsync();
    }

    [Fact]
    public async Task ProntoJaAvisadoNaoRepete()
    {
        var pedido = Guid.NewGuid();
        _consultas.ListarProntosSemEntregadorAsync(default, default, default, default).ReturnsForAnyArgs(
            [new PedidoProntoSemEntregador(pedido, "Maria", Agora.AddMinutes(-40))]);
        _eventos.ExisteCorrelacaoAsync(_empresaId, $"prazo:pronto_sem_entregador:{pedido:N}", Arg.Any<CancellationToken>()).Returns(true);

        var r = await Criar().ExecuteAsync(_empresaId, Agora);

        r.Total.Should().Be(0);
        Enfileirados().Should().BeEmpty();
        await _uow.DidNotReceive().CommitAsync();
    }

    [Fact]
    public async Task TempoZeroNemConsulta()
    {
        Avisos(new AvisosOperacao
        {
            ProntoSemEntregadorMinutos = 0, EncomendaProximaHoras = 0, EncomendaSemConfirmacaoHoras = 0,
            EstoqueVencendoDias = 0, EstoqueParadoDias = 0, CadastroComProblema = false,
            PedidoParado = false, CaixaSemAbertura = false,
        });

        await Criar().ExecuteAsync(_empresaId, Agora);

        // A sessão do caixa é lida mesmo com o aviso desligado: é ela que limpa o sino do aviso antigo.
        _consultas.ReceivedCalls().Should().OnlyContain(
            c => c.GetMethodInfo().Name == nameof(IVigiaOperacaoQuery.ObterSituacaoDoCaixaAsync));
    }

    [Fact]
    public async Task InterruptorGeralDesligadoNaoFazNada()
    {
        _prazos.Habilitado = false;

        await Criar().ExecuteAsync(_empresaId, Agora);

        _consultas.ReceivedCalls().Should().BeEmpty();
        _configuracoes.ReceivedCalls().Should().BeEmpty();
    }

    [Fact]
    public async Task EncomendaSemConfirmacaoAvisaAsDuasCoisasQuandoEstaPerto()
    {
        var pedido = Guid.NewGuid();
        var agendado = Agora.AddHours(1);
        _consultas.ListarEncomendasAsync(_empresaId, Agora, Agora.AddHours(24), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns([new EncomendaEmAberto(pedido, "João", agendado, null, Agora.AddDays(-2))]);

        var r = await Criar().ExecuteAsync(_empresaId, Agora);

        r.EncomendasProximas.Should().Be(1);
        r.EncomendasSemConfirmacao.Should().Be(1);
        var avisos = Enfileirados();
        avisos.Should().OnlyContain(a => a.Tipo == TipoEventoNotificacao.AlertaOperacao);
        avisos.Select(a => a.Correlacao).Should().BeEquivalentTo(
            $"av:ep:{pedido:N}:2610271600", $"av:ec:{pedido:N}:2610271600");
        avisos.Should().OnlyContain(a => a.Correlacao.Length <= 64);
        avisos[0].Payload.GetProperty("resumo_curto").GetString().Should().Be("João: encomenda 27/10 às 13:00");
    }

    [Fact]
    public async Task EncomendaConfirmadaLongeSoEntraNoSemConfirmacaoSeFaltarConfirmar()
    {
        _consultas.ListarEncomendasAsync(default, default, default, default).ReturnsForAnyArgs(
        [
            new EncomendaEmAberto(Guid.NewGuid(), "Ana", Agora.AddHours(10), null, Agora.AddDays(-3)),
            new EncomendaEmAberto(Guid.NewGuid(), "Bia", Agora.AddHours(10), Agora.AddDays(-1), Agora.AddDays(-3)),
        ]);

        var r = await Criar().ExecuteAsync(_empresaId, Agora);

        r.EncomendasProximas.Should().Be(0, "10 h passa das 2 h do aviso de encomenda chegando");
        r.EncomendasSemConfirmacao.Should().Be(1, "só a Ana falta confirmar");
    }

    [Fact]
    public async Task PedidoParaHojeNaoEhEncomenda()
    {
        // O site grava a data em todo pedido: o pedido de hoje para hoje já está na cozinha, não é encomenda.
        _consultas.ListarEncomendasAsync(default, default, default, default).ReturnsForAnyArgs(
            [new EncomendaEmAberto(Guid.NewGuid(), "Caio", Agora.AddHours(1), null, Agora.AddMinutes(-10))]);

        var r = await Criar().ExecuteAsync(_empresaId, Agora);

        r.Total.Should().Be(0);
        Enfileirados().Should().BeEmpty();
    }

    [Theory]
    [InlineData(2026, 10, 27, 2, 59, false)] // 23:59 de 26/10 em Brasília para 27/10: véspera
    [InlineData(2026, 10, 27, 3, 0, true)]   // 00:00 de 27/10 em Brasília: mesmo dia
    public void EncomendaUsaODiaDeBrasilia(int ano, int mes, int dia, int hora, int minuto, bool mesmoDia)
    {
        var criado = new DateTime(ano, mes, dia, hora, minuto, 0, DateTimeKind.Utc);
        var e = new EncomendaEmAberto(Guid.NewGuid(), null, new DateTime(2026, 10, 27, 15, 0, 0, DateTimeKind.Utc), null, criado);

        VigiarOperacaoUseCase.EhEncomenda(e).Should().Be(!mesmoDia);
    }

    [Fact]
    public async Task FalhaNoCommitNaoPerdeOFreezerDoDia()
    {
        _consultas.ListarFreezerParaConferirAsync(default, default, default, default).ReturnsForAnyArgs(
            [new ItemFreezerParaConferir("Lasanha", "L-1", Agora.AddDays(-20), null, 1)]);
        _uow.CommitAsync().Returns(_ => throw new InvalidOperationException("banco fora"), _ => Task.FromResult(1));
        var uc = Criar();

        await uc.Invoking(u => u.ExecuteAsync(_empresaId, Agora)).Should().ThrowAsync<InvalidOperationException>();
        var segunda = await uc.ExecuteAsync(_empresaId, Agora.AddMinutes(1));

        segunda.ResumosEstoque.Should().Be(1);
    }

    [Fact]
    public async Task FreezerSaiUmaVezPorDiaDepoisDas8()
    {
        _consultas.ListarFreezerParaConferirAsync(_empresaId, Agora.AddDays(2), Agora.AddDays(-10), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(
            [
                new ItemFreezerParaConferir("Lasanha", "L-101", Agora.AddDays(-5), Agora.AddDays(1), 3),
                new ItemFreezerParaConferir("Nhoque", "L-090", Agora.AddDays(-30), Agora.AddDays(60), 1),
            ]);
        var uc = Criar();

        var primeira = await uc.ExecuteAsync(_empresaId, Agora);
        var segunda = await uc.ExecuteAsync(_empresaId, Agora.AddMinutes(1));

        primeira.ResumosEstoque.Should().Be(1);
        segunda.ResumosEstoque.Should().Be(0);
        var (_, payload, correlacao) = Enfileirados().Single();
        correlacao.Should().Be($"av:es:{_empresaId:N}:20261027");
        payload.GetProperty("resumo_curto").GetString().Should().Be("1 item perto de vencer e 1 item para conferir no freezer");
        payload.GetProperty("texto").GetString().Should()
            .Contain("Lasanha (lote L-101): vence em 28/10, 3 unidades")
            .And.Contain("Nhoque (lote L-090): produzido em 27/09 e sem baixa, 1 unidade");
    }

    [Fact]
    public async Task FreezerAntesDas8NaoConsulta()
    {
        await Criar().ExecuteAsync(_empresaId, new DateTime(2026, 10, 27, 10, 0, 0, DateTimeKind.Utc)); // 07:00 de Brasília

        await _consultas.DidNotReceiveWithAnyArgs().ListarFreezerParaConferirAsync(default, default, default, default);
    }

    [Fact]
    public void TextoDoFreezerCortaNoLimiteEDizQuantosFaltam()
    {
        var itens = Enumerable.Range(1, 11)
            .Select(i => new ItemFreezerParaConferir($"Item {i}", $"L{i}", Agora.AddDays(-20), null, 1)).ToList();

        var texto = VigiarOperacaoUseCase.TextoFreezer(itens, Agora.AddDays(2), Agora);

        texto.Should().Contain("Item 8 (").And.NotContain("Item 9 (").And.EndWith("E mais 3 na tela de produção.");
    }

    // #2836: pedido em aberto de cliente com cadastro com problema avisa a dona e o gerente.
    private static PedidoAbertoComCliente PedidoOk(Guid? clienteId = null) => new(
        Guid.NewGuid(), "Maria Souza", clienteId ?? Guid.NewGuid(), "Maria Souza", "+5511999998888",
        "clientes/x/y.jpg", "Rua A, 10", Agora.AddHours(-1));

    private void Pedidos(params PedidoAbertoComCliente[] pedidos) =>
        _consultas.ListarPedidosAbertosComClienteAsync(_empresaId, Arg.Any<DateTime>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(pedidos);

    public static TheoryData<string, string> Problemas => new()
    {
        { "sem_cliente", "sem cadastro ligado" },
        { "sem_telefone", "sem telefone" },
        { "endereco", "endereço de entrega não confirmado" },
        { "provisorio", "cadastro provisório" },
    };

    [Theory]
    [MemberData(nameof(Problemas))]
    public async Task CadaProblemaDoCadastroViraAviso(string caso, string trecho)
    {
        var p = PedidoOk();
        p = caso switch
        {
            "sem_cliente" => p with { ClienteId = null, NomeCadastro = null, TelefoneCadastro = null, FotoChave = null },
            "sem_telefone" => p with { TelefoneCadastro = null },
            "endereco" => p with { EnderecoConfirmadoEm = null },
            _ => p with { NomeCadastro = "Cliente WhatsApp" },
        };
        Pedidos(p);

        var r = await Criar().ExecuteAsync(_empresaId, Agora);

        r.CadastrosComProblema.Should().Be(1);
        var (tipo, payload, correlacao) = Enfileirados().Single();
        tipo.Should().Be(TipoEventoNotificacao.AlertaOperacao);
        payload.GetProperty("aviso").GetString().Should().Be(CodigosAviso.CadastroComProblema);
        payload.GetProperty("texto").GetString().Should().Contain(trecho);
        correlacao.Should().StartWith($"av:cp:{(p.ClienteId ?? p.PedidoId):N}:");
        await _uow.Received(1).CommitAsync();
    }

    [Fact]
    public async Task CadastroCompletoNaoAvisa()
    {
        Pedidos(PedidoOk());

        var r = await Criar().ExecuteAsync(_empresaId, Agora);

        r.CadastrosComProblema.Should().Be(0);
        Enfileirados().Should().BeEmpty();
    }

    [Fact]
    public async Task RetiradaNaoPedeEndereco()
    {
        Pedidos(PedidoOk() with { EnderecoEntrega = null, EnderecoConfirmadoEm = null });

        (await Criar().ExecuteAsync(_empresaId, Agora)).CadastrosComProblema.Should().Be(0);
    }

    [Fact]
    public async Task DoisPedidosDoMesmoClienteViramUmAvisoSo()
    {
        var cliente = Guid.NewGuid();
        Pedidos(PedidoOk(cliente) with { TelefoneCadastro = null }, PedidoOk(cliente) with { TelefoneCadastro = null });

        (await Criar().ExecuteAsync(_empresaId, Agora)).CadastrosComProblema.Should().Be(1);
    }

    [Fact]
    public async Task ClienteJaAvisadoHojeNaoRepete()
    {
        var p = PedidoOk() with { TelefoneCadastro = null };
        Pedidos(p);
        _eventos.ExisteCorrelacaoAsync(_empresaId, Arg.Is<string>(c => c.StartsWith($"av:cp:{p.ClienteId:N}:")), Arg.Any<CancellationToken>())
            .Returns(true);

        (await Criar().ExecuteAsync(_empresaId, Agora)).CadastrosComProblema.Should().Be(0);
    }

    [Fact]
    public async Task DesligadoNaTelaNemConsulta()
    {
        Avisos(AvisosOperacao.Padrao with { CadastroComProblema = false });

        await Criar().ExecuteAsync(_empresaId, Agora);

        await _consultas.DidNotReceiveWithAnyArgs().ListarPedidosAbertosComClienteAsync(default, default, default);
    }

    // Revisão da #2840: quase todo cadastro está sem foto; sozinha ela só entra no texto de outro problema.
    [Fact]
    public async Task FotoSozinhaNaoAvisaMasEntraNoTextoDeOutroProblema()
    {
        Pedidos(PedidoOk() with { FotoChave = null });
        (await Criar().ExecuteAsync(_empresaId, Agora)).CadastrosComProblema.Should().Be(0);

        Pedidos(PedidoOk() with { FotoChave = null, TelefoneCadastro = null });
        (await Criar().ExecuteAsync(_empresaId, Agora.Add(VigiarOperacaoUseCase.IntervaloDoCadastro))).CadastrosComProblema.Should().Be(1);
        Enfileirados().Single().Payload.GetProperty("texto").GetString().Should().Contain("sem telefone").And.Contain("sem foto");
    }

    [Fact]
    public async Task BalcaoSemClienteNaoAvisa()
    {
        Pedidos(PedidoOk() with { ClienteId = null, NomeCadastro = null, TelefoneCadastro = null, FotoChave = null, Origem = "balcao" });

        (await Criar().ExecuteAsync(_empresaId, Agora)).CadastrosComProblema.Should().Be(0);
    }

    [Fact]
    public async Task FalhaNaConsultaNaoTravaAConferencia()
    {
        _consultas.ListarPedidosAbertosComClienteAsync(_empresaId, Arg.Any<DateTime>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns<IReadOnlyList<PedidoAbertoComCliente>>(_ => throw new TimeoutException(), _ => [PedidoOk() with { TelefoneCadastro = null }]);

        var falha = () => Criar().ExecuteAsync(_empresaId, Agora);
        await falha.Should().ThrowAsync<TimeoutException>();

        (await Criar().ExecuteAsync(_empresaId, Agora.AddMinutes(1))).CadastrosComProblema.Should().Be(1);
    }

    // #4048 e #4049. Hoje é 27/10/2026; horários de Brasília = UTC - 3.
    private static readonly DateTime InicioDeHoje = new(2026, 10, 27, 3, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime DesdeVinteDeOutubro = new(2026, 10, 20, 15, 0, 0, DateTimeKind.Utc);

    private void Parados(int total) =>
        _consultas.ContarPedidosParadosAsync(_empresaId, InicioDeHoje, Arg.Any<CancellationToken>())
            .Returns(new PedidosParados(total, total > 0 ? DesdeVinteDeOutubro : null));

    private void Caixa(bool aberto, DateTime? ultimaAbertura, int pedidos = 8)
    {
        _consultas.ObterSituacaoDoCaixaAsync(_empresaId, Arg.Any<CancellationToken>())
            .Returns(new SituacaoDoCaixa(aberto, ultimaAbertura));
        _consultas.ContarPedidosEmAndamentoAsync(_empresaId, Arg.Any<CancellationToken>()).Returns(pedidos);
    }

    private static DateTime Brasilia(int hora, int minuto) =>
        new DateTime(2026, 10, 27, hora, minuto, 0, DateTimeKind.Utc).AddHours(3);

    private string Texto() => Enfileirados().Single().Payload.GetProperty("texto").GetString()!;

    [Theory]
    [InlineData(4, "4 pedidos confirmados e sem horário estão na mesma etapa desde ontem ou antes. O mais antigo está parado desde 20/10. Confira em Pedidos.")]
    [InlineData(1, "1 pedido confirmado e sem horário está na mesma etapa desde 20/10. Confira em Pedidos.")]
    public async Task PedidoParadoAvisaComQuantidadeEData(int total, string texto)
    {
        Parados(total);

        var r = await Criar().ExecuteAsync(_empresaId, Brasilia(8, 0));

        r.PedidosParados.Should().Be(1);
        var (tipo, payload, correlacao) = Enfileirados().Single();
        tipo.Should().Be(TipoEventoNotificacao.AlertaOperacao);
        correlacao.Should().Be($"av:pd:{_empresaId:N}:20261027");
        payload.GetProperty("aviso").GetString().Should().Be(CodigosAviso.PedidoParado);
        payload.GetProperty("titulo").GetString().Should().Be("Pedido confirmado parado");
        payload.GetProperty("texto").GetString().Should().Be(texto);
        await _uow.Received(1).CommitAsync();
    }

    [Fact]
    public async Task SemPedidoParadoNaoAvisa()
    {
        Parados(0);

        (await Criar().ExecuteAsync(_empresaId, Agora)).Total.Should().Be(0);
        Enfileirados().Should().BeEmpty();
    }

    [Theory]
    [InlineData(7, 59, 0)]
    [InlineData(8, 0, 1)]
    [InlineData(19, 59, 1)]
    [InlineData(20, 0, 0)]
    [InlineData(23, 0, 0)]
    public async Task AvisosNovosSoSaemDas8AsAte20(int hora, int minuto, int esperado)
    {
        Parados(2);
        Caixa(aberto: false, ultimaAbertura: null);

        var r = await Criar().ExecuteAsync(_empresaId, Brasilia(hora, minuto));

        r.PedidosParados.Should().Be(esperado);
        r.CaixaSemAbertura.Should().Be(esperado);
    }

    [Fact]
    public async Task AvisosNovosDesligadosNaoContamNemAvisam()
    {
        Avisos(new AvisosOperacao { PedidoParado = false, CaixaSemAbertura = false });
        Parados(2);
        Caixa(aberto: false, ultimaAbertura: null);

        (await Criar().ExecuteAsync(_empresaId, Agora)).Total.Should().Be(0);

        await _consultas.DidNotReceiveWithAnyArgs().ContarPedidosParadosAsync(default, default);
        await _consultas.DidNotReceiveWithAnyArgs().ContarPedidosEmAndamentoAsync(default);
    }

    [Fact]
    public async Task AvisosNovosJaEnviadosHojeNaoConsultamDeNovo()
    {
        Parados(2);
        Caixa(aberto: false, ultimaAbertura: null);
        _eventos.ExisteCorrelacaoAsync(_empresaId, $"av:pd:{_empresaId:N}:20261027", Arg.Any<CancellationToken>()).Returns(true);
        _eventos.ExisteCorrelacaoAsync(_empresaId, $"av:ca:{_empresaId:N}:20261027", Arg.Any<CancellationToken>()).Returns(true);

        (await Criar().ExecuteAsync(_empresaId, Agora)).Total.Should().Be(0);

        Enfileirados().Should().BeEmpty();
        await _consultas.DidNotReceiveWithAnyArgs().ContarPedidosParadosAsync(default, default);
        await _consultas.DidNotReceiveWithAnyArgs().ContarPedidosEmAndamentoAsync(default);
    }

    [Theory]
    [InlineData(25, 8, "Sem abertura de caixa desde 25/10, com 8 pedidos em andamento. Abra o caixa para registrar os recebimentos.")]
    [InlineData(25, 1, "Sem abertura de caixa desde 25/10, com 1 pedido em andamento. Abra o caixa para registrar os recebimentos.")]
    [InlineData(null, 8, "Nenhuma abertura de caixa registrada, com 8 pedidos em andamento. Abra o caixa para registrar os recebimentos.")]
    public async Task CaixaSemAberturaAvisa(int? dia, int pedidos, string texto)
    {
        Caixa(aberto: false, dia is { } d ? new DateTime(2026, 10, d, 15, 0, 0, DateTimeKind.Utc) : null, pedidos);

        var r = await Criar().ExecuteAsync(_empresaId, Agora);

        r.CaixaSemAbertura.Should().Be(1);
        var (tipo, payload, correlacao) = Enfileirados().Single();
        tipo.Should().Be(TipoEventoNotificacao.AlertaOperacao);
        correlacao.Should().Be($"av:ca:{_empresaId:N}:20261027");
        payload.GetProperty("aviso").GetString().Should().Be(CodigosAviso.CaixaSemAbertura);
        payload.GetProperty("titulo").GetString().Should().Be("Caixa sem abertura");
        Texto().Should().Be(texto);
        await _notificacoes.DidNotReceiveWithAnyArgs().MarcarAvisosDaOperacaoComoLidosAsync(default, default!);
        await _uow.Received(1).CommitAsync();
    }

    [Theory]
    [InlineData("2026-10-26T15:00:00Z", 8)] // ontem
    [InlineData("2026-10-27T11:00:00Z", 8)] // hoje
    [InlineData("2026-10-26T02:00:00Z", 0)] // 25/10 às 23h de Brasília, mas sem pedido
    public async Task CaixaRecenteOuSemPedidoNaoAvisa(string ultimaAbertura, int pedidos)
    {
        Caixa(aberto: false, DateTime.Parse(ultimaAbertura).ToUniversalTime(), pedidos);

        (await Criar().ExecuteAsync(_empresaId, Agora)).Total.Should().Be(0);
        Enfileirados().Should().BeEmpty();
    }

    [Theory]
    [InlineData(12, true)]
    [InlineData(23, true)]
    [InlineData(12, false)]
    public async Task CaixaAbertoNaoAvisaELimpaOSino(int hora, bool ligado)
    {
        Avisos(new AvisosOperacao { CaixaSemAbertura = ligado });
        Caixa(aberto: true, DesdeVinteDeOutubro);

        (await Criar().ExecuteAsync(_empresaId, Brasilia(hora, 0))).Total.Should().Be(0);

        Enfileirados().Should().BeEmpty();
        await _notificacoes.Received(1).MarcarAvisosDaOperacaoComoLidosAsync(
            _empresaId, CodigosAviso.CaixaSemAbertura, Arg.Any<CancellationToken>());
    }

    private void ProntoParado() =>
        _consultas.ListarProntosSemEntregadorAsync(default, default, default, default).ReturnsForAnyArgs(
            [new PedidoProntoSemEntregador(Guid.NewGuid(), "Maria", Agora.AddMinutes(-20))]);

    [Fact]
    public async Task FalhaNosAvisosNovosNaoDescartaOsAntigos()
    {
        ProntoParado();
        _consultas.ContarPedidosParadosAsync(default, default).ReturnsForAnyArgs<Task<PedidosParados>>(
            _ => throw new InvalidOperationException("consulta nova fora"));

        await Criar().Invoking(u => u.ExecuteAsync(_empresaId, Agora))
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("consulta nova fora");

        await _uow.Received(1).CommitAsync();
    }

    [Theory]
    [InlineData(true, 2, 2)]
    [InlineData(true, 0, 1)]
    [InlineData(false, 2, 1)]
    [InlineData(false, 0, 0)]
    public async Task UmCommitParaOsAntigosEOutroSoQuandoHaAvisoNovo(bool antigo, int parados, int commits)
    {
        if (antigo) ProntoParado();
        Parados(parados);

        await Criar().ExecuteAsync(_empresaId, Agora);

        await _uow.Received(commits).CommitAsync();
    }

    [Fact]
    public async Task CaixaContaOsDiasPeloCalendarioDeBrasilia()
    {
        // 25/10 às 23h de Brasília já é 26/10 em UTC: pelo dia de Brasília são 2 dias, pelo UTC seria 1.
        Caixa(aberto: false, new DateTime(2026, 10, 26, 2, 0, 0, DateTimeKind.Utc));

        (await Criar().ExecuteAsync(_empresaId, Agora)).CaixaSemAbertura.Should().Be(1);
        Texto().Should().StartWith("Sem abertura de caixa desde 25/10");
    }
}
