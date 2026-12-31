using EasyStock.Application.Tests.Helpers;
using EasyStock.Application.Common;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.UseCases.AbrirCaixa;
using EasyStock.Application.UseCases.Caixa;
using EasyStock.Application.UseCases.EstornarMovimentoCaixa;
using EasyStock.Application.UseCases.FecharCaixa;
using EasyStock.Application.UseCases.ObterCaixaDia;
using EasyStock.Application.UseCases.RegistrarMovimentoCaixa;
using EasyStock.Domain.ValueObjects;
using Microsoft.Extensions.Logging;

namespace EasyStock.Application.Tests.UseCases;

/// <summary>
/// Cobertura para os UCs do ciclo financeiro Caixa: Abrir, Fechar,
/// RegistrarMovimento, EstornarMovimento. Regressão aqui = inconsistência
/// financeira por tenant (alta gravidade).
/// </summary>
public class CaixaUseCasesTests
{
    private readonly ICaixaRepository _repo = Substitute.For<ICaixaRepository>();
    private readonly IUnitOfWork _uow = Substitute.For<IUnitOfWork>();

    // #1547: a saída interativa roda dentro de ExecuteInTransactionSemRetryAsync.
    public CaixaUseCasesTests() => _uow.SetupExecuteInTransactionSemRetry<MovimentoCaixaResult>()
        .SetupExecuteInTransactionSemRetry<FechamentoCaixaResult>();

    // ════════════════════════════════════════════════════════════════════
    // AbrirCaixa
    // ════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task AbrirCaixa_DeveLancarValidation_QuandoEmpresaIdVazio()
    {
        var useCase = new AbrirCaixaUseCase(_repo, _uow,
            Substitute.For<ILogger<AbrirCaixaUseCase>>());

        var act = () => useCase.ExecuteAsync(new AbrirCaixaCommand(Guid.Empty, 100m));

        await act.Should().ThrowAsync<UseCaseValidationException>();
    }

    // #2343 (R2-API-8): loja que nao e da empresa vira 400, nao DbUpdateException de FK (500).
    [Fact]
    public async Task AbrirCaixa_DeveLancarValidation_QuandoLojaNaoEhDaEmpresa()
    {
        var lojas = Substitute.For<ILojaRepository>();
        lojas.GetByIdAsync(Arg.Any<Guid>(), Arg.Any<Guid>()).Returns((EasyStock.Domain.Entities.Loja?)null);
        var useCase = new AbrirCaixaUseCase(_repo, _uow,
            Substitute.For<ILogger<AbrirCaixaUseCase>>(), null, lojas);

        var act = () => useCase.ExecuteAsync(new AbrirCaixaCommand(Guid.NewGuid(), 100m, LojaId: Guid.NewGuid()));

        await act.Should().ThrowAsync<UseCaseValidationException>().WithMessage("*encontrada*");
    }

    [Fact]
    public async Task AbrirCaixa_LojaExistenteNaEmpresa_NaoEhRecusada()
    {
        var empresaId = Guid.NewGuid();
        var lojaId = Guid.NewGuid();
        var lojas = Substitute.For<ILojaRepository>();
        lojas.GetByIdAsync(empresaId, lojaId).Returns(EasyStock.Domain.Entities.Loja.Criar(empresaId, "Centro"));
        var useCase = new AbrirCaixaUseCase(_repo, _uow,
            Substitute.For<ILogger<AbrirCaixaUseCase>>(), null, lojas);

        var ex = await Record.ExceptionAsync(() => useCase.ExecuteAsync(new AbrirCaixaCommand(empresaId, 100m, LojaId: lojaId)));

        (ex is UseCaseValidationException { Message: var msg } && msg.Contains("encontrada")).Should().BeFalse();
        await lojas.Received(1).GetByIdAsync(empresaId, lojaId);
    }

    [Fact]
    public async Task AbrirCaixa_DeveLancarValidation_QuandoSaldoInicialNegativo()
    {
        var useCase = new AbrirCaixaUseCase(_repo, _uow,
            Substitute.For<ILogger<AbrirCaixaUseCase>>());

        var act = () => useCase.ExecuteAsync(new AbrirCaixaCommand(Guid.NewGuid(), -1m));

        await act.Should().ThrowAsync<UseCaseValidationException>()
            .WithMessage("*negativo*");
    }

    [Fact]
    public async Task AbrirCaixa_DeveLancarValidation_QuandoCaixaJaFechadoNoMesmoDia()
    {
        var empresaId = Guid.NewGuid();
        // Dia operacional em Brasilia: alinha com a producao (HorarioBrasil pos BUG-09).
        // Sem isto, na janela 00h-03h UTC o dia UTC != dia BRT e o mock nao casa (flaky).
        var data = EasyStock.Application.Common.HorarioBrasil.Hoje();
        _repo.GetFechamentoDoDiaAsync(empresaId, data, null)
            .Returns(FechamentoCaixa.Criar(empresaId, data, 0, 0, 0, 0, 0));

        var useCase = new AbrirCaixaUseCase(_repo, _uow,
            Substitute.For<ILogger<AbrirCaixaUseCase>>());

        var act = () => useCase.ExecuteAsync(new AbrirCaixaCommand(empresaId, 100m));

        await act.Should().ThrowAsync<UseCaseValidationException>()
            .WithMessage("*já foi fechado*");
        await _repo.DidNotReceive().AddMovimentoAsync(Arg.Any<MovimentoCaixa>());
    }

    // #378: a abertura lê o dia atrás da trava do caixa. O fechamento que terminou enquanto ela esperava já vale.
    [Fact]
    public async Task AbrirCaixa_DeveLancarValidation_QuandoOCaixaFechouDuranteAEsperaDaTrava()
    {
        var empresaId = Guid.NewGuid();
        var data = HorarioBrasil.Hoje();
        FechamentoCaixa? fechamento = null;
        _repo.GetFechamentoDoDiaAsync(empresaId, data, null).Returns(_ => fechamento);
        _repo.When(r => r.TravarSaidasAsync(empresaId, null, Arg.Any<CancellationToken>()))
            .Do(_ => fechamento = FechamentoCaixa.Criar(empresaId, data, 0, 0, 0, 0, 0));

        var useCase = new AbrirCaixaUseCase(_repo, _uow, Substitute.For<ILogger<AbrirCaixaUseCase>>());

        var act = () => useCase.ExecuteAsync(new AbrirCaixaCommand(empresaId, 100m));

        await act.Should().ThrowAsync<UseCaseValidationException>().WithMessage("*já foi fechado*");
        await _repo.DidNotReceive().AddMovimentoAsync(Arg.Any<MovimentoCaixa>());
    }

    [Fact]
    public async Task AbrirCaixa_DeveLancarValidation_QuandoCaixaDeDiaAnteriorFicouAberto()
    {
        // #1506: abrir hoje por cima de uma sessao de ontem deixava ontem sem fechamento.
        var empresaId = Guid.NewGuid();
        _repo.GetFechamentoDoDiaAsync(empresaId, Arg.Any<DateOnly>(), null).Returns((FechamentoCaixa?)null);
        _repo.GetAberturaPendenteAsync(empresaId, null)
            .Returns(MovimentoCaixa.Criar(empresaId, "abertura", 80m, DateTime.UtcNow.AddDays(-1), null));

        var useCase = new AbrirCaixaUseCase(_repo, _uow, Substitute.For<ILogger<AbrirCaixaUseCase>>());

        var act = () => useCase.ExecuteAsync(new AbrirCaixaCommand(empresaId, 100m));

        await act.Should().ThrowAsync<UseCaseValidationException>().WithMessage("*ficou aberto*");
        await _repo.DidNotReceive().AddMovimentoAsync(Arg.Any<MovimentoCaixa>());
    }

    [Fact]
    public async Task AbrirCaixa_DeveCriarMovimentoAberturaECommitar_QuandoSucesso()
    {
        var empresaId = Guid.NewGuid();
        _repo.GetFechamentoDoDiaAsync(empresaId, Arg.Any<DateOnly>(), null)
            .Returns((FechamentoCaixa?)null);

        var useCase = new AbrirCaixaUseCase(_repo, _uow,
            Substitute.For<ILogger<AbrirCaixaUseCase>>());

        var result = await useCase.ExecuteAsync(new AbrirCaixaCommand(empresaId, 250m,
            RegistradoPorNome: "Operador X"));

        result.Tipo.Should().Be("abertura");
        result.Valor.Should().Be(250m);
        result.EmpresaId.Should().Be(empresaId);
        result.RegistradoPorNome.Should().Be("Operador X");
        await _repo.Received(1).AddMovimentoAsync(Arg.Is<MovimentoCaixa>(m =>
            m.Tipo == "abertura" && m.Valor == 250m && m.EmpresaId == empresaId));
        await _uow.Received(1).CommitAsync();
    }

    // ════════════════════════════════════════════════════════════════════
    // FecharCaixa
    // ════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task FecharCaixa_DeveSerIdempotente_QuandoFechamentoJaExiste()
    {
        var empresaId = Guid.NewGuid();
        var data = DateOnly.FromDateTime(DateTime.UtcNow);
        var existente = FechamentoCaixa.Criar(empresaId, data, 100, 500, 0, 0, 0);
        _repo.GetFechamentoDoDiaAsync(empresaId, data, null).Returns(existente);

        var useCase = new FecharCaixaUseCase(_repo, _uow,
            Substitute.For<ILogger<FecharCaixaUseCase>>());

        var result = await useCase.ExecuteAsync(new FecharCaixaCommand(empresaId, data));

        result.Id.Should().Be(existente.Id);
        result.SaldoFinal.Should().Be(existente.SaldoFinal);
        result.JaEstavaFechado.Should().BeTrue();
        await _repo.DidNotReceive().AddFechamentoAsync(Arg.Any<FechamentoCaixa>());
        await _uow.DidNotReceive().CommitAsync();
    }

    [Fact]
    public async Task FecharCaixa_DeveCalcularSaldoFinal_SomandoAberturaVendasEntradasMenosSaidas()
    {
        var empresaId = Guid.NewGuid();
        // Dia operacional em Brasilia: o UC resolve o dia a partir da abertura pendente.
        var data = EasyStock.Application.Common.HorarioBrasil.Hoje();

        var movimentos = new[]
        {
            MovimentoCaixa.Criar(empresaId, "abertura", 100m),
            MovimentoCaixa.Criar(empresaId, "entrada", 50m),
            MovimentoCaixa.Criar(empresaId, "entrada", 30m),
            MovimentoCaixa.Criar(empresaId, "saida", 20m),
        };
        // Sessão aberta de hoje: GetAberturaPendenteAsync é a fonte de verdade do dia-alvo.
        _repo.GetAberturaPendenteAsync(empresaId, null)
            .Returns(MovimentoCaixa.Criar(empresaId, "abertura", 100m));
        _repo.GetFechamentoDoDiaAsync(empresaId, data, null).Returns((FechamentoCaixa?)null);
        _repo.GetMovimentosDoDiaAsync(empresaId, data, null).Returns(movimentos);
        _repo.GetTotalVendasDoDiaAsync(empresaId, data, null).Returns(500m);
        _repo.GetTotalPagamentosPedidosDoDiaAsync(empresaId, data, null).Returns(120m);

        var useCase = new FecharCaixaUseCase(_repo, _uow,
            Substitute.For<ILogger<FecharCaixaUseCase>>());

        var result = await useCase.ExecuteAsync(new FecharCaixaCommand(empresaId, data));

        // 100 abertura + 500 vendas + 120 pagamentos + 80 entradas - 20 saidas = 780
        result.SaldoInicial.Should().Be(100m);
        result.TotalVendas.Should().Be(500m);
        result.TotalPagamentosPedidos.Should().Be(120m);
        result.TotalEntradasExtras.Should().Be(80m);
        result.TotalSaidasExtras.Should().Be(20m);
        result.SaldoFinal.Should().Be(780m);
        result.JaEstavaFechado.Should().BeFalse("quem fechou foi este pedido");

        await _repo.Received(1).AddFechamentoAsync(Arg.Any<FechamentoCaixa>());
        await _repo.Received(1).AddMovimentoAsync(Arg.Is<MovimentoCaixa>(m => m.Tipo == "fechamento"));
        await _uow.Received(1).CommitAsync();
    }

    [Fact]
    public async Task FecharCaixa_ResolveOsAvisosDoSinoDoCaixaQueFechou()
    {
        // #2258 (F1): fechou o caixa, o sino não pode seguir dizendo que ele está aberto.
        var empresaId = Guid.NewGuid();
        var data = EasyStock.Application.Common.HorarioBrasil.Hoje();
        var avisos = Substitute.For<INotificacaoRepository>();
        _repo.GetAberturaPendenteAsync(empresaId, null).Returns(MovimentoCaixa.Criar(empresaId, "abertura", 100m));
        _repo.GetFechamentoDoDiaAsync(empresaId, data, null).Returns((FechamentoCaixa?)null);
        _repo.GetMovimentosDoDiaAsync(empresaId, data, null)
            .Returns(new[] { MovimentoCaixa.Criar(empresaId, "abertura", 100m) });

        var useCase = new FecharCaixaUseCase(_repo, _uow, Substitute.For<ILogger<FecharCaixaUseCase>>(), null, avisos);
        await useCase.ExecuteAsync(new FecharCaixaCommand(empresaId, data));

        await avisos.Received(1).ResolverAvisosDeCaixaFechadoAsync(empresaId, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task FecharCaixa_FalhaAoResolverAvisosNaoDesfazOFechamento()
    {
        var empresaId = Guid.NewGuid();
        var data = EasyStock.Application.Common.HorarioBrasil.Hoje();
        var avisos = Substitute.For<INotificacaoRepository>();
        avisos.ResolverAvisosDeCaixaFechadoAsync(Arg.Any<Guid?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<int>(new InvalidOperationException("banco")));
        _repo.GetAberturaPendenteAsync(empresaId, null).Returns(MovimentoCaixa.Criar(empresaId, "abertura", 100m));
        _repo.GetFechamentoDoDiaAsync(empresaId, data, null).Returns((FechamentoCaixa?)null);
        _repo.GetMovimentosDoDiaAsync(empresaId, data, null)
            .Returns(new[] { MovimentoCaixa.Criar(empresaId, "abertura", 100m) });

        var useCase = new FecharCaixaUseCase(_repo, _uow, Substitute.For<ILogger<FecharCaixaUseCase>>(), null, avisos);
        var result = await useCase.ExecuteAsync(new FecharCaixaCommand(empresaId, data));

        result.EmpresaId.Should().Be(empresaId);
        await _uow.Received(1).CommitAsync();
    }

    [Fact]
    public async Task FecharCaixa_Idempotente_NaoMexeNosAvisos()
    {
        var empresaId = Guid.NewGuid();
        var data = DateOnly.FromDateTime(DateTime.UtcNow);
        var avisos = Substitute.For<INotificacaoRepository>();
        _repo.GetFechamentoDoDiaAsync(empresaId, data, null)
            .Returns(FechamentoCaixa.Criar(empresaId, data, 100, 500, 0, 0, 0));

        var useCase = new FecharCaixaUseCase(_repo, _uow, Substitute.For<ILogger<FecharCaixaUseCase>>(), null, avisos);
        await useCase.ExecuteAsync(new FecharCaixaCommand(empresaId, data));

        await avisos.DidNotReceiveWithAnyArgs().ResolverAvisosDeCaixaFechadoAsync(default, default);
    }

    [Fact]
    public async Task FecharCaixa_MarcadorFechamento_DeveUsarDataMovimentoUtc()
    {
        // Regressao #615: data.ToDateTime(TimeOnly.MaxValue) gerava Kind=Unspecified, que o
        // Npgsql rejeita em coluna timestamptz, abortando o CommitAsync (o caixa nao fechava).
        // O marcador de fechamento deve gravar DataMovimento em UTC.
        var empresaId = Guid.NewGuid();
        var data = EasyStock.Application.Common.HorarioBrasil.Hoje();
        _repo.GetAberturaPendenteAsync(empresaId, null)
            .Returns(MovimentoCaixa.Criar(empresaId, "abertura", 100m));
        _repo.GetFechamentoDoDiaAsync(empresaId, data, null).Returns((FechamentoCaixa?)null);
        _repo.GetMovimentosDoDiaAsync(empresaId, data, null)
            .Returns(new[] { MovimentoCaixa.Criar(empresaId, "abertura", 100m) });
        _repo.GetTotalVendasDoDiaAsync(empresaId, data, null).Returns(0m);
        _repo.GetTotalPagamentosPedidosDoDiaAsync(empresaId, data, null).Returns(0m);

        var useCase = new FecharCaixaUseCase(_repo, _uow,
            Substitute.For<ILogger<FecharCaixaUseCase>>());

        await useCase.ExecuteAsync(new FecharCaixaCommand(empresaId, data));

        await _repo.Received(1).AddMovimentoAsync(Arg.Is<MovimentoCaixa>(m =>
            m.Tipo == "fechamento" && m.DataMovimento.Kind == DateTimeKind.Utc));
    }

    [Fact]
    public async Task FecharCaixa_DeveLancar_QuandoNaoHaSessaoAbertaNemSnapshot()
    {
        // Guard (#640): sem abertura pendente e sem snapshot, NÃO fabricar um fechamento
        // de hoje — isso reintroduziria o bug (bloquearia a abertura de hoje).
        var empresaId = Guid.NewGuid();
        _repo.GetAberturaPendenteAsync(empresaId, null).Returns((MovimentoCaixa?)null);
        _repo.GetFechamentoDoDiaAsync(empresaId, Arg.Any<DateOnly>(), null).Returns((FechamentoCaixa?)null);

        var useCase = new FecharCaixaUseCase(_repo, _uow,
            Substitute.For<ILogger<FecharCaixaUseCase>>());

        var act = () => useCase.ExecuteAsync(new FecharCaixaCommand(empresaId));

        await act.Should().ThrowAsync<UseCaseValidationException>()
            .WithMessage("*Não há caixa aberto*");
        await _repo.DidNotReceive().AddFechamentoAsync(Arg.Any<FechamentoCaixa>());
        await _uow.DidNotReceive().CommitAsync();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FecharCaixa_Repetido_DevolveAMesmaRespostaDaSessaoDeOutroDia(bool haLancamentoOrfao)
    {
        // O primeiro pedido acabou de fechar a sessão de três dias atrás. O segundo (toque duplo, outro aparelho) chega
        // sem data e sem sessão aberta: recebe o mesmo retrato, com o mesmo aviso, e não grava nada.
        var empresaId = Guid.NewGuid();
        var fechadoAgora = FechamentoCaixa.Criar(empresaId, HorarioBrasil.Hoje().AddDays(-3), 100, 500, 0, 0, 0);
        var esquecido = MovimentoCaixa.Criar(empresaId, "entrada", 20m, DateTime.UtcNow.AddDays(-2));
        _repo.GetUltimoFechamentoDaLojaAsync(empresaId, null).Returns(fechadoAgora);
        _repo.GetMovimentosNoIntervaloAsync(empresaId, Arg.Any<DateTime>(), Arg.Any<DateTime>(), null)
            .Returns(haLancamentoOrfao ? new[] { esquecido } : Array.Empty<MovimentoCaixa>());

        var useCase = new FecharCaixaUseCase(_repo, _uow,
            Substitute.For<ILogger<FecharCaixaUseCase>>());

        var result = await useCase.ExecuteAsync(new FecharCaixaCommand(empresaId));

        result.Id.Should().Be(fechadoAgora.Id);
        result.LancamentosForaDoFechamento.Should().Be(haLancamentoOrfao);
        result.JaEstavaFechado.Should().BeTrue();
        await _repo.DidNotReceive().AddFechamentoAsync(Arg.Any<FechamentoCaixa>());
        await _uow.DidNotReceive().CommitAsync();
    }

    /// <summary>#4146: a conexão cai na confirmação. O fechamento relido só "já estava fechado" se for de outro pedido.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FecharCaixa_ConexaoCaiNaConfirmacao_DizSeOFechamentoEraDeOutro(bool deOutro)
    {
        var empresaId = Guid.NewGuid();
        var dia = HorarioBrasil.Hoje();
        FechamentoCaixa? noBanco = null;
        _repo.GetAberturaPendenteAsync(empresaId, null).Returns(MovimentoCaixa.Criar(empresaId, "abertura", 100m, DateTime.UtcNow));
        _repo.GetFechamentoDoDiaAsync(empresaId, dia, null).Returns(_ => noBanco);
        await _repo.AddFechamentoAsync(Arg.Do<FechamentoCaixa>(novo =>
            noBanco = deOutro ? FechamentoCaixa.Criar(empresaId, dia, 100, 0, 0, 0, 0) : novo));
        _uow.ExecuteInTransactionSemRetryAsync(
                Arg.Any<Func<CancellationToken, Task<FechamentoCaixaResult>>>(), Arg.Any<CancellationToken>())
            .Returns(chamada => GravarEPerderAConfirmacaoAsync(chamada.Arg<Func<CancellationToken, Task<FechamentoCaixaResult>>>()));

        var result = await new FecharCaixaUseCase(_repo, _uow, Substitute.For<ILogger<FecharCaixaUseCase>>())
            .ExecuteAsync(new FecharCaixaCommand(empresaId));

        result.Id.Should().Be(noBanco!.Id);
        result.JaEstavaFechado.Should().Be(deOutro);

        static async Task<FechamentoCaixaResult> GravarEPerderAConfirmacaoAsync(Func<CancellationToken, Task<FechamentoCaixaResult>> gravar)
        {
            await gravar(CancellationToken.None);
            throw new TimeoutException();
        }
    }

    [Theory]
    [InlineData(-1, false)] // fechado ontem: não há o que repetir hoje
    [InlineData(0, true)]   // a data informada manda: o fechamento de outro dia não serve de resposta
    public async Task FecharCaixa_SemSessao_NaoDevolveUmFechamentoQueNaoEODoPedido(int diaDoFechamento, bool informaAData)
    {
        var empresaId = Guid.NewGuid();
        var hoje = HorarioBrasil.Hoje();
        var outro = FechamentoCaixa.Criar(empresaId, hoje.AddDays(-2), 100, 500, 0, 0, 0);
        outro.FechadoEm = DateTime.UtcNow.AddDays(diaDoFechamento);
        _repo.GetUltimoFechamentoDaLojaAsync(empresaId, null).Returns(outro);

        var useCase = new FecharCaixaUseCase(_repo, _uow,
            Substitute.For<ILogger<FecharCaixaUseCase>>());

        var act = () => useCase.ExecuteAsync(new FecharCaixaCommand(empresaId, informaAData ? hoje : null));

        await act.Should().ThrowAsync<UseCaseValidationException>()
            .WithMessage("*Não há caixa aberto*");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FecharCaixa_ComADataDeOutroCaixa_NuncaFechaOQueEstaAberto(bool jaFechado)
    {
        // Tela parada no caixa de ontem: outro aparelho já o fechou e abriu o de hoje.
        var empresaId = Guid.NewGuid();
        var ontem = HorarioBrasil.Hoje().AddDays(-1);
        var fechamentoDeOntem = FechamentoCaixa.Criar(empresaId, ontem, 100, 500, 0, 0, 0);
        _repo.GetAberturaPendenteAsync(empresaId, null)
            .Returns(MovimentoCaixa.Criar(empresaId, "abertura", 50m, DateTime.UtcNow));
        _repo.GetFechamentoDoDiaAsync(empresaId, ontem, null).Returns(jaFechado ? fechamentoDeOntem : null);

        var useCase = new FecharCaixaUseCase(_repo, _uow,
            Substitute.For<ILogger<FecharCaixaUseCase>>());

        var act = () => useCase.ExecuteAsync(new FecharCaixaCommand(empresaId, ontem));

        if (jaFechado)
            (await act()).Id.Should().Be(fechamentoDeOntem.Id);
        else
            await act.Should().ThrowAsync<UseCaseValidationException>().WithMessage("*não corresponde*");
        await _repo.DidNotReceive().AddFechamentoAsync(Arg.Any<FechamentoCaixa>());
        await _uow.DidNotReceive().CommitAsync();
    }

    [Fact]
    public async Task FecharCaixa_DeveDatarNoDiaDaAbertura_QuandoSessaoCrossDay()
    {
        // #640: fechar (sem data, como a UI faz) uma sessão aberta ontem grava o snapshot
        // datado em ONTEM — liberando o caixa de hoje. Mock prova a resolução do dia-alvo;
        // a integração em Postgres real prova que a sessão é vista como encerrada.
        var empresaId = Guid.NewGuid();
        var hoje = EasyStock.Application.Common.HorarioBrasil.Hoje();
        var ontem = hoje.AddDays(-1);
        var aberturaOntem = MovimentoCaixa.Criar(empresaId, "abertura", 100m, DateTime.UtcNow.AddDays(-1));

        _repo.GetAberturaPendenteAsync(empresaId, null).Returns(aberturaOntem);
        _repo.GetFechamentoDoDiaAsync(empresaId, ontem, null).Returns((FechamentoCaixa?)null);
        _repo.GetMovimentosDoDiaAsync(empresaId, ontem, null).Returns(new[] { aberturaOntem });
        _repo.GetTotalVendasDoDiaAsync(empresaId, ontem, null).Returns(0m);
        _repo.GetTotalPagamentosPedidosDoDiaAsync(empresaId, ontem, null).Returns(0m);

        var useCase = new FecharCaixaUseCase(_repo, _uow,
            Substitute.For<ILogger<FecharCaixaUseCase>>());

        var result = await useCase.ExecuteAsync(new FecharCaixaCommand(empresaId));

        result.Data.Should().Be(ontem);
        await _repo.Received(1).AddFechamentoAsync(Arg.Is<FechamentoCaixa>(f => f.Data == ontem));
        await _uow.Received(1).CommitAsync();
    }

    [Fact]
    public async Task FecharCaixa_AvisoDeDiasIntermediarios_DeveSairComAcentoESemCaixaAlta()
    {
        // #2256: o aviso fica gravado nas observações e aparece na tela do fechamento.
        var empresaId = Guid.NewGuid();
        var hoje = EasyStock.Application.Common.HorarioBrasil.Hoje();
        var dia = hoje.AddDays(-3);
        var abertura = MovimentoCaixa.Criar(empresaId, "abertura", 100m, DateTime.UtcNow.AddDays(-3));
        var esquecido = MovimentoCaixa.Criar(empresaId, "entrada", 20m, DateTime.UtcNow.AddDays(-2));

        _repo.GetAberturaPendenteAsync(empresaId, null).Returns(abertura);
        _repo.GetFechamentoDoDiaAsync(empresaId, dia, null).Returns((FechamentoCaixa?)null);
        _repo.GetMovimentosDoDiaAsync(empresaId, dia, null).Returns(new[] { abertura });
        _repo.GetMovimentosNoIntervaloAsync(empresaId, Arg.Any<DateTime>(), Arg.Any<DateTime>(), null)
            .Returns(new[] { esquecido });

        var useCase = new FecharCaixaUseCase(_repo, _uow,
            Substitute.For<ILogger<FecharCaixaUseCase>>());

        await useCase.ExecuteAsync(new FecharCaixaCommand(empresaId));

        var esperado = $"Atenção: há lançamentos entre {dia.AddDays(1):dd/MM/yyyy} e {hoje.AddDays(-1):dd/MM/yyyy} " +
                       "nesta sessão que não entraram neste fechamento. Revise e reconcilie manualmente.";
        await _repo.Received(1).AddFechamentoAsync(Arg.Is<FechamentoCaixa>(f => f.Observacoes == esperado));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FecharCaixa_ExpoeSinalTipadoDeLancamentosForaDoFechamento(bool haLancamentoOrfao)
    {
        // #2507 (N1): o Web decide o toast por este campo, não pela frase das observações. O teste trava o nome
        // que vai no JSON da API (camelCase, JsonSerializerDefaults.Web), o mesmo que CaixaFechamentoAvisoTests lê.
        var empresaId = Guid.NewGuid();
        var hoje = EasyStock.Application.Common.HorarioBrasil.Hoje();
        var dia = hoje.AddDays(-3);
        var abertura = MovimentoCaixa.Criar(empresaId, "abertura", 100m, DateTime.UtcNow.AddDays(-3));
        var esquecido = MovimentoCaixa.Criar(empresaId, "entrada", 20m, DateTime.UtcNow.AddDays(-2));

        _repo.GetAberturaPendenteAsync(empresaId, null).Returns(abertura);
        _repo.GetFechamentoDoDiaAsync(empresaId, dia, null).Returns((FechamentoCaixa?)null);
        _repo.GetMovimentosDoDiaAsync(empresaId, dia, null).Returns(new[] { abertura });
        _repo.GetMovimentosNoIntervaloAsync(empresaId, Arg.Any<DateTime>(), Arg.Any<DateTime>(), null)
            .Returns(haLancamentoOrfao ? new[] { esquecido } : Array.Empty<MovimentoCaixa>());

        var useCase = new FecharCaixaUseCase(_repo, _uow,
            Substitute.For<ILogger<FecharCaixaUseCase>>());

        var result = await useCase.ExecuteAsync(new FecharCaixaCommand(empresaId, Observacoes: "Nota do operador"));

        var json = System.Text.Json.JsonSerializer.Serialize(result,
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        json.Should().Contain($"\"lancamentosForaDoFechamento\":{(haLancamentoOrfao ? "true" : "false")}")
            .And.Contain("\"jaEstavaFechado\":false");
    }

    // ════════════════════════════════════════════════════════════════════
    // RegistrarMovimentoCaixa
    // ════════════════════════════════════════════════════════════════════

    [Theory]
    [InlineData("invalido")]
    [InlineData("abertura")]    // só o UC AbrirCaixa pode criar
    [InlineData("fechamento")]  // só o UC FecharCaixa pode criar
    [InlineData("")]
    public async Task RegistrarMovimento_DeveLancarValidation_QuandoTipoNaoEEntradaNemSaida(string tipo)
    {
        var useCase = new RegistrarMovimentoCaixaUseCase(_repo, _uow,
            new ObterCaixaDiaUseCase(new CaixaSaldoCalculator(_repo), _repo),
            Substitute.For<ILogger<RegistrarMovimentoCaixaUseCase>>());

        var act = () => useCase.ExecuteAsync(
            new RegistrarMovimentoCaixaCommand(Guid.NewGuid(), tipo, 50m));

        await act.Should().ThrowAsync<UseCaseValidationException>()
            .WithMessage("*entrada*saida*");
    }

    [Fact]
    public async Task RegistrarMovimento_RecusaMetodoIfood_NaOrigemWeb_SemGravar()
    {
        var act = () => UcRegistrar().ExecuteAsync(
            new RegistrarMovimentoCaixaCommand(Guid.NewGuid(), "entrada", 50m, Metodo: " iFood ", Origem: "web"));

        await act.Should().ThrowAsync<UseCaseValidationException>().WithMessage("*iFood*");
        await _repo.DidNotReceive().AddMovimentoAsync(Arg.Any<MovimentoCaixa>());
    }

    [Fact]
    public async Task RegistrarMovimento_MobileComMetodoIfood_GravaComoFatoJaOcorrido_SemRejeicaoPermanente()
    {
        var empresaId = Guid.NewGuid();

        await UcRegistrar().ExecuteAsync(new RegistrarMovimentoCaixaCommand(empresaId, "entrada", 50m,
            Metodo: "ifood", Origem: "mobile"));

        await _repo.Received(1).AddMovimentoAsync(Arg.Is<MovimentoCaixa>(m => m.Valor == 50m && m.Metodo == "ifood"));
    }

    [Fact]
    public async Task RegistrarMovimento_MobileComMetodoIfoodSujo_GravaOMetodoCanonico()
    {
        // C2-3: o texto cru ("iFood ") nao pode ir ao banco; vira o canonico que a gaveta e o relatorio reconhecem.
        await UcRegistrar().ExecuteAsync(new RegistrarMovimentoCaixaCommand(Guid.NewGuid(), "entrada", 50m,
            Metodo: " iFood ", Origem: "mobile"));

        await _repo.Received(1).AddMovimentoAsync(Arg.Is<MovimentoCaixa>(m => m.Metodo == "ifood"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-10)]
    public async Task RegistrarMovimento_DeveLancarValidation_QuandoValorMenorOuIgualAZero(decimal valor)
    {
        var useCase = new RegistrarMovimentoCaixaUseCase(_repo, _uow,
            new ObterCaixaDiaUseCase(new CaixaSaldoCalculator(_repo), _repo),
            Substitute.For<ILogger<RegistrarMovimentoCaixaUseCase>>());

        var act = () => useCase.ExecuteAsync(
            new RegistrarMovimentoCaixaCommand(Guid.NewGuid(), "entrada", valor));

        await act.Should().ThrowAsync<UseCaseValidationException>()
            .WithMessage("*maior que zero*");
    }

    // #2481: a loja vem do corpo do lançamento. Loja de outra empresa ou inexistente vira 400, não movimento com
    // loja alheia nem FK (500) no insert, como já faz a abertura (#2343).
    [Fact]
    public async Task RegistrarMovimento_DeveLancarValidation_QuandoLojaNaoEhDaEmpresa()
    {
        var lojas = Substitute.For<ILojaRepository>();
        lojas.GetByIdAsync(Arg.Any<Guid>(), Arg.Any<Guid>()).Returns((EasyStock.Domain.Entities.Loja?)null);
        var useCase = new RegistrarMovimentoCaixaUseCase(_repo, _uow,
            new ObterCaixaDiaUseCase(new CaixaSaldoCalculator(_repo), _repo),
            Substitute.For<ILogger<RegistrarMovimentoCaixaUseCase>>(), lojas);

        var act = () => useCase.ExecuteAsync(
            new RegistrarMovimentoCaixaCommand(Guid.NewGuid(), "entrada", 50m, LojaId: Guid.NewGuid()));

        await act.Should().ThrowAsync<UseCaseValidationException>().WithMessage("*encontrada*");
        await _repo.DidNotReceive().AddMovimentoAsync(Arg.Any<EasyStock.Domain.Entities.MovimentoCaixa>());
    }

    [Fact]
    public async Task RegistrarMovimento_DeveLancarValidation_QuandoCaixaJaFechado()
    {
        var empresaId = Guid.NewGuid();
        // Dia operacional em Brasilia: alinha com a producao (HorarioBrasil pos BUG-09).
        var data = EasyStock.Application.Common.HorarioBrasil.Hoje();
        _repo.GetFechamentoDoDiaAsync(empresaId, data, null)
            .Returns(FechamentoCaixa.Criar(empresaId, data, 0, 0, 0, 0, 0));

        var useCase = new RegistrarMovimentoCaixaUseCase(_repo, _uow,
            new ObterCaixaDiaUseCase(new CaixaSaldoCalculator(_repo), _repo),
            Substitute.For<ILogger<RegistrarMovimentoCaixaUseCase>>());

        var act = () => useCase.ExecuteAsync(
            new RegistrarMovimentoCaixaCommand(empresaId, "entrada", 50m));

        await act.Should().ThrowAsync<UseCaseValidationException>()
            .WithMessage("*já foi fechado*");
        await _repo.DidNotReceive().AddMovimentoAsync(Arg.Any<MovimentoCaixa>());
    }

    // 15h UTC = meio-dia em Brasília: o dia operacional não depende do fuso de quem roda o teste.
    private static readonly DateTime InstanteFixo = new(2026, 10, 5, 15, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly DiaFixo = HorarioBrasil.DataOperacional(InstanteFixo);

    // #1598: o fechamento sem loja é o da empresa e soma os movimentos de todas as lojas.
    [Fact]
    public async Task RegistrarMovimento_de_loja_e_recusado_quando_a_empresa_ja_fechou_o_dia()
    {
        var empresaId = Guid.NewGuid();
        var lojaId = Guid.NewGuid();
        _repo.GetFechamentoDoDiaAsync(empresaId, DiaFixo, null)
            .Returns(FechamentoCaixa.Criar(empresaId, DiaFixo, 0, 0, 0, 0, 0));

        var useCase = new RegistrarMovimentoCaixaUseCase(_repo, _uow,
            new ObterCaixaDiaUseCase(new CaixaSaldoCalculator(_repo), _repo),
            Substitute.For<ILogger<RegistrarMovimentoCaixaUseCase>>());

        var act = () => useCase.ExecuteAsync(
            new RegistrarMovimentoCaixaCommand(empresaId, "entrada", 50m, LojaId: lojaId, DataMovimento: InstanteFixo));

        await act.Should().ThrowAsync<UseCaseValidationException>()
            .WithMessage("*já foi fechado*");
        await _repo.DidNotReceive().AddMovimentoAsync(Arg.Any<MovimentoCaixa>());
    }

    // #1598, direção inversa: o fechamento de uma loja só soma o que é dela.
    [Fact]
    public async Task RegistrarMovimento_sem_loja_segue_livre_quando_so_uma_loja_fechou_o_dia()
    {
        var empresaId = Guid.NewGuid();
        var lojaId = Guid.NewGuid();
        _repo.GetFechamentoDoDiaAsync(empresaId, DiaFixo, lojaId)
            .Returns(FechamentoCaixa.Criar(empresaId, DiaFixo, 0, 0, 0, 0, 0, lojaId));

        var useCase = new RegistrarMovimentoCaixaUseCase(_repo, _uow,
            new ObterCaixaDiaUseCase(new CaixaSaldoCalculator(_repo), _repo),
            Substitute.For<ILogger<RegistrarMovimentoCaixaUseCase>>());

        await useCase.ExecuteAsync(
            new RegistrarMovimentoCaixaCommand(empresaId, "entrada", 50m, DataMovimento: InstanteFixo));

        await _repo.Received(1).AddMovimentoAsync(Arg.Is<MovimentoCaixa>(m => m.LojaId == null));
    }

    [Fact]
    public async Task RegistrarMovimento_DeveCommitarMovimento_QuandoEntradaValida()
    {
        var empresaId = Guid.NewGuid();
        _repo.GetFechamentoDoDiaAsync(empresaId, Arg.Any<DateOnly>(), null)
            .Returns((FechamentoCaixa?)null);

        var useCase = new RegistrarMovimentoCaixaUseCase(_repo, _uow,
            new ObterCaixaDiaUseCase(new CaixaSaldoCalculator(_repo), _repo),
            Substitute.For<ILogger<RegistrarMovimentoCaixaUseCase>>());

        var result = await useCase.ExecuteAsync(
            new RegistrarMovimentoCaixaCommand(empresaId, "ENTRADA", 75m,
                Descricao: "Reforço", Categoria: "Suprimento"));

        result.Tipo.Should().Be("entrada"); // case-insensitive
        result.Valor.Should().Be(75m);
        await _repo.Received(1).AddMovimentoAsync(Arg.Any<MovimentoCaixa>());
        await _uow.Received(1).CommitAsync();
    }

    // ─── FIN-003: caixa não pode ficar negativo + rastro de auditoria na saída ───

    [Fact]
    public async Task RegistrarMovimento_DeveBloquearSaida_QuandoMaiorQueSaldoDoDia()
    {
        var empresaId = Guid.NewGuid();
        _repo.GetFechamentoDoDiaAsync(empresaId, Arg.Any<DateOnly>(), null).Returns((FechamentoCaixa?)null);
        // Saldo do dia = abertura R$100 (sem vendas/entradas).
        _repo.GetMovimentosDoDiaAsync(empresaId, Arg.Any<DateOnly>(), null)
            .Returns(new[] { MovimentoCaixa.Criar(empresaId, "abertura", 100m) });
        _repo.GetTotalVendasDoDiaAsync(empresaId, Arg.Any<DateOnly>(), null).Returns(0m);
        _repo.GetTotalPagamentosPedidosDoDiaAsync(empresaId, Arg.Any<DateOnly>(), null).Returns(0m);

        var useCase = new RegistrarMovimentoCaixaUseCase(_repo, _uow,
            new ObterCaixaDiaUseCase(new CaixaSaldoCalculator(_repo), _repo),
            Substitute.For<ILogger<RegistrarMovimentoCaixaUseCase>>());

        // Saída de R$500 num caixa com R$100 → bloqueia (FIN-003).
        var act = () => useCase.ExecuteAsync(
            new RegistrarMovimentoCaixaCommand(empresaId, "saida", 500m,
                Descricao: "Sangria", Metodo: "dinheiro"));

        await act.Should().ThrowAsync<UseCaseValidationException>()
            .WithMessage("*gaveta*");
        await _repo.DidNotReceive().AddMovimentoAsync(Arg.Any<MovimentoCaixa>());
    }

    [Fact]
    public async Task RegistrarMovimento_DeveBloquearSaidaPorPix_QuandoMaiorQueSaldoDoDia()
    {
        var empresaId = Guid.NewGuid();
        _repo.GetFechamentoDoDiaAsync(empresaId, Arg.Any<DateOnly>(), null).Returns((FechamentoCaixa?)null);
        _repo.GetMovimentosDoDiaAsync(empresaId, Arg.Any<DateOnly>(), null)
            .Returns(new[] { MovimentoCaixa.Criar(empresaId, "abertura", 100m) });

        var useCase = new RegistrarMovimentoCaixaUseCase(_repo, _uow,
            new ObterCaixaDiaUseCase(new CaixaSaldoCalculator(_repo), _repo),
            Substitute.For<ILogger<RegistrarMovimentoCaixaUseCase>>());

        var act = () => useCase.ExecuteAsync(
            new RegistrarMovimentoCaixaCommand(empresaId, "saida", 500m, Descricao: "Fornecedor", Metodo: "pix"));

        await act.Should().ThrowAsync<UseCaseValidationException>().WithMessage("*saldo*");
        await _repo.DidNotReceive().AddMovimentoAsync(Arg.Any<MovimentoCaixa>());
    }

    // #1547: a saída interativa confere o saldo e grava atrás da trava do caixa, na mesma transação.
    // A corrida em si é provada contra Postgres em SangriaSimultaneaIntegrationTests.
    [Fact]
    public async Task RegistrarMovimento_SaidaInterativa_TravaOCaixaAntesDeLerOSaldo_EMobileTravaSemConferirSaldo()
    {
        var empresaId = Guid.NewGuid();
        var lojaId = Guid.NewGuid();
        _repo.GetFechamentoDoDiaAsync(empresaId, Arg.Any<DateOnly>(), lojaId).Returns((FechamentoCaixa?)null);
        _repo.GetMovimentosDoDiaAsync(empresaId, Arg.Any<DateOnly>(), lojaId)
            .Returns(new[] { MovimentoCaixa.Criar(empresaId, "abertura", 100m, null, lojaId) });
        var useCase = new RegistrarMovimentoCaixaUseCase(_repo, _uow,
            new ObterCaixaDiaUseCase(new CaixaSaldoCalculator(_repo), _repo),
            Substitute.For<ILogger<RegistrarMovimentoCaixaUseCase>>());

        await useCase.ExecuteAsync(new RegistrarMovimentoCaixaCommand(empresaId, "saida", 80m,
            Descricao: "Sangria", LojaId: lojaId, Metodo: "dinheiro"));

        Received.InOrder(() =>
        {
            _uow.ExecuteInTransactionSemRetryAsync(Arg.Any<Func<CancellationToken, Task<MovimentoCaixaResult>>>(), Arg.Any<CancellationToken>());
            _repo.TravarSaidasAsync(empresaId, lojaId, Arg.Any<CancellationToken>());
            _repo.GetMovimentosDoDiaAsync(empresaId, Arg.Any<DateOnly>(), lojaId);
            _repo.AddMovimentoAsync(Arg.Is<MovimentoCaixa>(m => m.Tipo == "saida" && m.Valor == 80m));
        });

        _repo.ClearReceivedCalls();
        await useCase.ExecuteAsync(new RegistrarMovimentoCaixaCommand(empresaId, "saida", 80m, LojaId: lojaId, Origem: "mobile"));
        // #2629: o sync do mobile também espera o fechamento em curso, mas não confere saldo (fato já ocorrido).
        await _repo.Received(1).TravarSaidasAsync(empresaId, lojaId, Arg.Any<CancellationToken>());
        await _repo.DidNotReceive().GetMovimentosDoDiaAsync(Arg.Any<Guid>(), Arg.Any<DateOnly>(), Arg.Any<Guid?>());
        await _repo.Received(1).AddMovimentoAsync(Arg.Any<MovimentoCaixa>());
    }

    // ─── #3592: o lançamento do aparelho entra uma vez no caixa ───

    private RegistrarMovimentoCaixaUseCase UcRegistrar() => new(_repo, _uow,
        new ObterCaixaDiaUseCase(new CaixaSaldoCalculator(_repo), _repo),
        Substitute.For<ILogger<RegistrarMovimentoCaixaUseCase>>());

    [Fact]
    public async Task RegistrarMovimento_MobileComReferenciaJaGravada_DevolveOExistenteSemGravar()
    {
        var empresaId = Guid.NewGuid();
        var existente = MovimentoCaixa.Criar(empresaId, "entrada", 30m);
        _repo.GetMovimentoAtivoPorReferenciaAsync(empresaId, "mobile:c1", Arg.Any<CancellationToken>()).Returns(existente);

        var r = await UcRegistrar().ExecuteAsync(new RegistrarMovimentoCaixaCommand(empresaId, "entrada", 30m,
            Origem: "mobile", Referencia: "mobile:c1"));

        r.Id.Should().Be(existente.Id);
        await _repo.DidNotReceive().AddMovimentoAsync(Arg.Any<MovimentoCaixa>());
    }

    [Fact]
    public async Task RegistrarMovimento_MobileCorridaBarradaPeloUnico_DevolveOGravadoPelaPrimeira()
    {
        var empresaId = Guid.NewGuid();
        var gravado = MovimentoCaixa.Criar(empresaId, "entrada", 30m);
        // as duas leram "nao existe"; a segunda gravacao estoura o unico (23505) e a transacao aborta.
        _uow.ExecuteInTransactionSemRetryAsync(Arg.Any<Func<CancellationToken, Task<MovimentoCaixaResult>>>(), Arg.Any<CancellationToken>())
            .Returns<Task<MovimentoCaixaResult>>(_ => throw new InvalidOperationException("23505"));
        _uow.EhViolacaoDeUnicidade(Arg.Any<Exception>()).Returns(true);
        _repo.GetMovimentoAtivoPorReferenciaAsync(empresaId, "mobile:c1", Arg.Any<CancellationToken>()).Returns(gravado);

        var r = await UcRegistrar().ExecuteAsync(new RegistrarMovimentoCaixaCommand(empresaId, "entrada", 30m,
            Origem: "mobile", Referencia: "mobile:c1"));

        r.Id.Should().Be(gravado.Id);
        _uow.Received(1).DescartarAlteracoesPendentes();
    }

    [Theory]
    [InlineData("mobile", "mobile:c1")] // estornado: o repositório não devolve movimento ativo
    [InlineData("mobile", "outra:c1")]
    [InlineData("manual", "mobile:c1")]
    public async Task RegistrarMovimento_SemMovimentoAtivoMobile_Grava(string origem, string referencia)
    {
        var empresaId = Guid.NewGuid();
        _repo.GetMovimentoAtivoPorReferenciaAsync(empresaId, Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(origem == "mobile" && referencia == "mobile:c1" ? null : MovimentoCaixa.Criar(empresaId, "entrada", 30m));

        await UcRegistrar().ExecuteAsync(new RegistrarMovimentoCaixaCommand(empresaId, "entrada", 30m,
            Origem: origem, Referencia: referencia));

        await _repo.Received(1).AddMovimentoAsync(Arg.Any<MovimentoCaixa>());
    }

    // ─── #1521: saída em dinheiro respeita a gaveta, não o saldo com Pix e cartão ───

    private RegistrarMovimentoCaixaUseCase UcComGavetaDe100EPixDe400(Guid empresaId)
    {
        _repo.GetFechamentoDoDiaAsync(empresaId, Arg.Any<DateOnly>(), null).Returns((FechamentoCaixa?)null);
        _repo.GetMovimentosDoDiaAsync(empresaId, Arg.Any<DateOnly>(), null)
            .Returns(new[] { MovimentoCaixa.Criar(empresaId, "abertura", 100m) });
        _repo.GetTotalVendasDoDiaAsync(empresaId, Arg.Any<DateOnly>(), null).Returns(0m);
        _repo.GetTotalPagamentosPedidosDoDiaAsync(empresaId, Arg.Any<DateOnly>(), null).Returns(400m);
        _repo.GetPagamentosPedidosListaNoIntervaloAsync(empresaId, Arg.Any<DateTime>(), Arg.Any<DateTime>(), null)
            .Returns(new[] { new PedidoPagamento { Id = Guid.NewGuid(), Metodo = "pix", Valor = 400m, PagoEm = DateTime.UtcNow } });
        return new RegistrarMovimentoCaixaUseCase(_repo, _uow,
            new ObterCaixaDiaUseCase(new CaixaSaldoCalculator(_repo), _repo),
            Substitute.For<ILogger<RegistrarMovimentoCaixaUseCase>>());
    }

    [Fact]
    public async Task RegistrarMovimento_DeveBloquearSangriaEmDinheiro_AcimaDoDinheiroNaGaveta()
    {
        // Gaveta: R$100 de abertura. Os R$400 recebidos em Pix não estão na gaveta, então uma
        // sangria de R$450 em dinheiro não existe fisicamente (antes passava: teto = R$500).
        var empresaId = Guid.NewGuid();
        var act = () => UcComGavetaDe100EPixDe400(empresaId).ExecuteAsync(
            new RegistrarMovimentoCaixaCommand(empresaId, "saida", 450m, Descricao: "Sangria", Metodo: "dinheiro"));

        await act.Should().ThrowAsync<UseCaseValidationException>().WithMessage("*gaveta*");
        await _repo.DidNotReceive().AddMovimentoAsync(Arg.Any<MovimentoCaixa>());
    }

    [Fact]
    public async Task RegistrarMovimento_DevePermitirSangriaEmDinheiro_DentroDaGaveta()
    {
        var empresaId = Guid.NewGuid();
        await UcComGavetaDe100EPixDe400(empresaId).ExecuteAsync(
            new RegistrarMovimentoCaixaCommand(empresaId, "saida", 80m, Descricao: "Sangria", Metodo: "Dinheiro"));

        await _repo.Received(1).AddMovimentoAsync(Arg.Is<MovimentoCaixa>(m => m.Tipo == "saida" && m.Valor == 80m));
    }

    [Fact]
    public async Task RegistrarMovimento_VendaSemMetodoContaComoPossivelDinheiro_NoTetoDaSangria()
    {
        // Venda sem forma de pagamento (legado, PWA antigo) pode ser dinheiro: não trava a sangria.
        var empresaId = Guid.NewGuid();
        var useCase = UcComGavetaDe100EPixDe400(empresaId);
        _repo.GetVendasNoIntervaloAsync(empresaId, Arg.Any<DateTime>(), Arg.Any<DateTime>(), null)
            .Returns(new[] { new Venda { Id = Guid.NewGuid(), EmpresaId = empresaId, DataVenda = DateTime.UtcNow,
                ValorTotal = Dinheiro.FromDecimal(300m), FormaPagamentoPrincipal = null } });

        await useCase.ExecuteAsync(
            new RegistrarMovimentoCaixaCommand(empresaId, "saida", 350m, Descricao: "Sangria", Metodo: "dinheiro"));

        await _repo.Received(1).AddMovimentoAsync(Arg.Is<MovimentoCaixa>(m => m.Valor == 350m));
    }

    [Fact]
    public async Task RegistrarMovimento_SaidaPorPix_ContinuaLimitadaPeloSaldoDoDia()
    {
        // Saída que não sai da gaveta (Pix) segue a regra do #686: teto = saldo esperado do dia.
        var empresaId = Guid.NewGuid();
        await UcComGavetaDe100EPixDe400(empresaId).ExecuteAsync(
            new RegistrarMovimentoCaixaCommand(empresaId, "saida", 450m, Descricao: "Pagamento fornecedor", Metodo: "pix"));

        await _repo.Received(1).AddMovimentoAsync(Arg.Is<MovimentoCaixa>(m => m.Valor == 450m));
    }

    [Fact]
    public async Task RegistrarMovimento_DevePermitirSaida_QuandoDentroDoSaldo()
    {
        var empresaId = Guid.NewGuid();
        _repo.GetFechamentoDoDiaAsync(empresaId, Arg.Any<DateOnly>(), null).Returns((FechamentoCaixa?)null);
        _repo.GetMovimentosDoDiaAsync(empresaId, Arg.Any<DateOnly>(), null)
            .Returns(new[] { MovimentoCaixa.Criar(empresaId, "abertura", 100m) });
        _repo.GetTotalVendasDoDiaAsync(empresaId, Arg.Any<DateOnly>(), null).Returns(0m);
        _repo.GetTotalPagamentosPedidosDoDiaAsync(empresaId, Arg.Any<DateOnly>(), null).Returns(0m);

        var useCase = new RegistrarMovimentoCaixaUseCase(_repo, _uow,
            new ObterCaixaDiaUseCase(new CaixaSaldoCalculator(_repo), _repo),
            Substitute.For<ILogger<RegistrarMovimentoCaixaUseCase>>());

        var result = await useCase.ExecuteAsync(
            new RegistrarMovimentoCaixaCommand(empresaId, "saida", 80m,
                Descricao: "Sangria", Metodo: "dinheiro"));

        result.Tipo.Should().Be("saida");
        result.Valor.Should().Be(80m);
        await _repo.Received(1).AddMovimentoAsync(Arg.Any<MovimentoCaixa>());
    }

    [Fact]
    public async Task RegistrarMovimento_DeveExigirMetodoEDescricao_NaSaidaInterativa()
    {
        var empresaId = Guid.NewGuid();
        _repo.GetFechamentoDoDiaAsync(empresaId, Arg.Any<DateOnly>(), null).Returns((FechamentoCaixa?)null);

        var useCase = new RegistrarMovimentoCaixaUseCase(_repo, _uow,
            new ObterCaixaDiaUseCase(new CaixaSaldoCalculator(_repo), _repo),
            Substitute.For<ILogger<RegistrarMovimentoCaixaUseCase>>());

        // Saída web sem método/descrição → bloqueia (rastro de auditoria, FIN-003).
        var act = () => useCase.ExecuteAsync(
            new RegistrarMovimentoCaixaCommand(empresaId, "saida", 10m));

        await act.Should().ThrowAsync<UseCaseValidationException>();
        await _repo.DidNotReceive().AddMovimentoAsync(Arg.Any<MovimentoCaixa>());
    }

    [Fact]
    public async Task RegistrarMovimento_NaoBloqueiaSaidaMobile_AindaQueEstoureSaldo()
    {
        var empresaId = Guid.NewGuid();
        _repo.GetFechamentoDoDiaAsync(empresaId, Arg.Any<DateOnly>(), null).Returns((FechamentoCaixa?)null);

        var useCase = new RegistrarMovimentoCaixaUseCase(_repo, _uow,
            new ObterCaixaDiaUseCase(new CaixaSaldoCalculator(_repo), _repo),
            Substitute.For<ILogger<RegistrarMovimentoCaixaUseCase>>());

        // Mobile promove fato já registrado no device — não passa pela guarda de saldo (FIN-003).
        var result = await useCase.ExecuteAsync(
            new RegistrarMovimentoCaixaCommand(empresaId, "saida", 500m, Origem: "mobile"));

        result.Tipo.Should().Be("saida");
        await _repo.Received(1).AddMovimentoAsync(Arg.Any<MovimentoCaixa>());
    }

    [Fact]
    public async Task RegistrarMovimento_PermiteSaida_QuandoSaldoVemDeSessaoCrossDay()
    {
        // #686/BUG-004: sessão aberta ONTEM (hoje não há abertura nem movimento). A exibição
        // (ObterCaixaDia) resolve cross-day e mostra saldo R$4.514; a validação ANTIGA só
        // olhava a janela civil de hoje (R$0) e bloqueava a saída legítima. Agora a validação
        // reusa ObterCaixaDia, então enxerga o mesmo R$4.514.
        var empresaId = Guid.NewGuid();
        _repo.GetFechamentoDoDiaAsync(empresaId, Arg.Any<DateOnly>(), null).Returns((FechamentoCaixa?)null);
        _repo.GetMovimentosDoDiaAsync(empresaId, Arg.Any<DateOnly>(), null)
            .Returns(Array.Empty<MovimentoCaixa>());
        var aberturaOntem = MovimentoCaixa.Criar(empresaId, "abertura", 100m, DateTime.UtcNow.AddDays(-1));
        _repo.GetAberturaPendenteAsync(empresaId, null).Returns(aberturaOntem);
        _repo.GetMovimentosNoIntervaloAsync(empresaId, Arg.Any<DateTime>(), Arg.Any<DateTime>(), null)
            .Returns(new[] { aberturaOntem });
        _repo.GetTotalVendasNoIntervaloAsync(empresaId, Arg.Any<DateTime>(), Arg.Any<DateTime>(), null).Returns(4414m);
        _repo.GetTotalPagamentosPedidosNoIntervaloAsync(empresaId, Arg.Any<DateTime>(), Arg.Any<DateTime>(), null).Returns(0m);
        // #1521: as vendas da sessão foram em dinheiro, então estão na gaveta.
        _repo.GetVendasNoIntervaloAsync(empresaId, Arg.Any<DateTime>(), Arg.Any<DateTime>(), null)
            .Returns(new[] { new Venda { Id = Guid.NewGuid(), EmpresaId = empresaId, DataVenda = DateTime.UtcNow,
                ValorTotal = Dinheiro.FromDecimal(4414m), FormaPagamentoPrincipal = "dinheiro" } });

        var useCase = new RegistrarMovimentoCaixaUseCase(_repo, _uow,
            new ObterCaixaDiaUseCase(new CaixaSaldoCalculator(_repo), _repo),
            Substitute.For<ILogger<RegistrarMovimentoCaixaUseCase>>());

        // Saída de R$500 contra saldo esperado R$4.514 (100 + 4414) → deve PERMITIR.
        var result = await useCase.ExecuteAsync(
            new RegistrarMovimentoCaixaCommand(empresaId, "saida", 500m,
                Descricao: "Sangria", Metodo: "dinheiro"));

        result.Tipo.Should().Be("saida");
        result.Valor.Should().Be(500m);
        await _repo.Received(1).AddMovimentoAsync(Arg.Any<MovimentoCaixa>());
    }

    // ════════════════════════════════════════════════════════════════════
    // EstornarMovimentoCaixa
    // ════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task EstornarMovimento_DeveRetornarNull_QuandoNaoEncontrado()
    {
        var empresaId = Guid.NewGuid();
        var movId = Guid.NewGuid();
        _repo.GetMovimentoAsync(empresaId, movId).Returns((MovimentoCaixa?)null);

        var useCase = NovoEstornar();

        var result = await useCase.ExecuteAsync(
            new EstornarMovimentoCaixaCommand(empresaId, movId));

        result.Should().BeNull();
        await _uow.DidNotReceive().CommitAsync();
    }

    [Theory]
    [InlineData("abertura")]
    [InlineData("fechamento")]
    public async Task EstornarMovimento_DeveRecusar_AberturaEFechamento(string tipo)
    {
        var empresaId = Guid.NewGuid();
        var mov = MovimentoCaixa.Criar(empresaId, tipo, 50m);
        _repo.GetMovimentoAsync(empresaId, mov.Id).Returns(mov);
        var useCase = NovoEstornar();

        var act = () => useCase.ExecuteAsync(new EstornarMovimentoCaixaCommand(empresaId, mov.Id));

        await act.Should().ThrowAsync<UseCaseValidationException>();
        await _uow.DidNotReceive().CommitAsync();
    }

    // #2687 (F2, homologação #1769): o lançamento que nasce do pagamento de uma parcela só sai junto com o
    // pagamento. Estornado pelo Caixa, a conta seguia paga e Extrato e Visão geral divergiam; estornar pela
    // conta já desfaz o Caixa (EstornarPagamentoParcelaUseCase).
    [Theory]
    [InlineData("cp", "saida")]
    [InlineData("cr", "entrada")]
    public async Task EstornarMovimento_recusa_lancamento_de_pagamento_de_parcela(string lado, string tipo)
    {
        var empresaId = Guid.NewGuid();
        var mov = MovimentoCaixa.Criar(empresaId, tipo, 100m);
        mov.Referencia = ReferenciaDeParcela.DoPagamento(lado, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        _repo.GetMovimentoAsync(empresaId, mov.Id).Returns(mov);
        var useCase = NovoEstornar();

        var act = () => useCase.ExecuteAsync(new EstornarMovimentoCaixaCommand(empresaId, mov.Id, Motivo: "teste"));

        (await act.Should().ThrowAsync<UseCaseValidationException>()).Which.Message.Should().Contain("pela conta");
        mov.EstornadoEm.Should().BeNull();
        await _repo.DidNotReceive().UpdateMovimentoAsync(Arg.Any<MovimentoCaixa>());
        await _uow.DidNotReceive().CommitAsync();
    }

    [Fact]
    public void Referencia_de_parcela_e_reconhecida_e_a_comum_nao()
    {
        ReferenciaDeParcela.EhDeParcela(ReferenciaDeParcela.DoPix("cr", Guid.NewGuid(), Guid.NewGuid(), "txid123")).Should().BeTrue();
        ReferenciaDeParcela.EhDeParcela("pedido:123").Should().BeFalse();
        ReferenciaDeParcela.EhDeParcela(null).Should().BeFalse();
    }

    [Fact]
    public async Task EstornarMovimento_DeveSerIdempotente_QuandoJaEstornado()
    {
        var empresaId = Guid.NewGuid();
        var mov = MovimentoCaixa.Criar(empresaId, "entrada", 50m);
        mov.Estornar(Guid.NewGuid(), "Operador A", "duplicado");
        _repo.GetMovimentoAsync(empresaId, mov.Id).Returns(mov);

        var useCase = NovoEstornar();

        var result = await useCase.ExecuteAsync(
            new EstornarMovimentoCaixaCommand(empresaId, mov.Id, Motivo: "tentativa nova"));

        result.Should().NotBeNull();
        result!.EstornadoEm.Should().NotBeNull();
        result.MotivoEstorno.Should().Be("duplicado"); // motivo original preservado
        await _repo.DidNotReceive().UpdateMovimentoAsync(Arg.Any<MovimentoCaixa>());
        await _uow.DidNotReceive().CommitAsync();
    }

    [Fact]
    public async Task EstornarMovimento_DeveLancarValidation_QuandoDiaJaFechado()
    {
        var empresaId = Guid.NewGuid();
        var mov = MovimentoCaixa.Criar(empresaId, "entrada", 100m);
        // #1478: mesma data do use case (operacional do Brasil); em UTC falhava entre 00h e 03h.
        var data = HorarioBrasil.DataOperacional(mov.DataMovimento);
        _repo.GetMovimentoAsync(empresaId, mov.Id).Returns(mov);
        _repo.GetFechamentoDoDiaAsync(empresaId, data, mov.LojaId)
            .Returns(FechamentoCaixa.Criar(empresaId, data, 0, 0, 0, 0, 0));

        var useCase = NovoEstornar();

        var act = () => useCase.ExecuteAsync(
            new EstornarMovimentoCaixaCommand(empresaId, mov.Id));

        await act.Should().ThrowAsync<UseCaseValidationException>()
            .WithMessage("*dia já fechado*");
        await _repo.DidNotReceive().UpdateMovimentoAsync(Arg.Any<MovimentoCaixa>());
    }

    [Fact]
    public async Task EstornarMovimento_de_loja_e_recusado_quando_a_empresa_ja_fechou_o_dia()
    {
        var empresaId = Guid.NewGuid();
        var mov = MovimentoCaixa.Criar(empresaId, "entrada", 100m, InstanteFixo, Guid.NewGuid());
        _repo.GetMovimentoAsync(empresaId, mov.Id).Returns(mov);
        _repo.GetFechamentoDoDiaAsync(empresaId, DiaFixo, null)
            .Returns(FechamentoCaixa.Criar(empresaId, DiaFixo, 0, 0, 0, 0, 0));

        var useCase = NovoEstornar();

        var act = () => useCase.ExecuteAsync(new EstornarMovimentoCaixaCommand(empresaId, mov.Id));

        await act.Should().ThrowAsync<UseCaseValidationException>()
            .WithMessage("*dia já fechado*");
        mov.EstornadoEm.Should().BeNull();
        await _repo.DidNotReceive().UpdateMovimentoAsync(Arg.Any<MovimentoCaixa>());
    }

    [Fact]
    public async Task EstornarMovimento_sem_loja_segue_livre_quando_so_uma_loja_fechou_o_dia()
    {
        var empresaId = Guid.NewGuid();
        var lojaId = Guid.NewGuid();
        var mov = MovimentoCaixa.Criar(empresaId, "entrada", 100m, InstanteFixo);
        _repo.GetMovimentoAsync(empresaId, mov.Id).Returns(mov);
        _repo.GetFechamentoDoDiaAsync(empresaId, DiaFixo, lojaId)
            .Returns(FechamentoCaixa.Criar(empresaId, DiaFixo, 0, 0, 0, 0, 0, lojaId));
        // #1623: o estorno da entrada confere a gaveta do dia dela, onde a própria entrada está.
        _repo.GetMovimentosDoDiaAsync(empresaId, DiaFixo, null).Returns(new[] { mov });

        var useCase = NovoEstornar();

        var result = await useCase.ExecuteAsync(new EstornarMovimentoCaixaCommand(empresaId, mov.Id));

        result!.EstornadoEm.Should().NotBeNull();
    }

    [Fact]
    public async Task EstornarMovimento_DeveEstornarERegistrarMotivo_QuandoSucesso()
    {
        var empresaId = Guid.NewGuid();
        var operadorId = Guid.NewGuid();
        var mov = MovimentoCaixa.Criar(empresaId, "saida", 30m);
        // #1478: mesma data do use case (operacional do Brasil); em UTC falhava entre 00h e 03h.
        var data = HorarioBrasil.DataOperacional(mov.DataMovimento);
        _repo.GetMovimentoAsync(empresaId, mov.Id).Returns(mov);
        _repo.GetFechamentoDoDiaAsync(empresaId, data, mov.LojaId).Returns((FechamentoCaixa?)null);

        var useCase = NovoEstornar();

        var result = await useCase.ExecuteAsync(
            new EstornarMovimentoCaixaCommand(empresaId, mov.Id,
                Motivo: "lançado errado", UsuarioId: operadorId, UsuarioNome: "Maria"));

        result.Should().NotBeNull();
        result!.EstornadoEm.Should().NotBeNull();
        result.MotivoEstorno.Should().Be("lançado errado");
        result.EstornadoPorUserId.Should().Be(operadorId);
        result.EstornadoPorNome.Should().Be("Maria");
        await _repo.Received(1).UpdateMovimentoAsync(mov);
        await _uow.Received(1).CommitAsync();
    }

    // ════════════════════════════════════════════════════════════════════
    // ObterCaixaDia — resolução cross-day (issue #596)
    // ════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task ObterCaixaDia_DeveResolverSessaoCrossDay_QuandoHojeSemAberturaMasComPendente()
    {
        var empresaId = Guid.NewGuid();
        var hoje = EasyStock.Application.Common.HorarioBrasil.Hoje();
        // Abertura de ontem (R$44) nunca fechada: sessão cross-day em aberto.
        var aberturaOntem = MovimentoCaixa.Criar(empresaId, "abertura", 44m, DateTime.UtcNow.AddDays(-1));

        _repo.GetFechamentoDoDiaAsync(empresaId, hoje, null).Returns((FechamentoCaixa?)null);
        _repo.GetMovimentosDoDiaAsync(empresaId, hoje, null).Returns(Array.Empty<MovimentoCaixa>());
        _repo.GetAberturaPendenteAsync(empresaId, null).Returns(aberturaOntem);
        _repo.GetMovimentosNoIntervaloAsync(empresaId, Arg.Any<DateTime>(), Arg.Any<DateTime>(), null)
            .Returns(new[] { aberturaOntem });
        _repo.GetTotalVendasNoIntervaloAsync(empresaId, Arg.Any<DateTime>(), Arg.Any<DateTime>(), null).Returns(0m);
        _repo.GetTotalPagamentosPedidosNoIntervaloAsync(empresaId, Arg.Any<DateTime>(), Arg.Any<DateTime>(), null).Returns(0m);

        var useCase = new ObterCaixaDiaUseCase(new CaixaSaldoCalculator(_repo), _repo);
        var result = await useCase.ExecuteAsync(new ObterCaixaDiaQuery(empresaId, hoje));

        result.Aberto.Should().BeTrue();
        result.AberturaPendenteCrossDay.Should().BeTrue();
        result.AbertoDesde.Should().Be(
            EasyStock.Application.Common.HorarioBrasil.DataOperacional(aberturaOntem.DataMovimento));
        result.SaldoInicial.Should().Be(44m);
        result.SaldoEsperado.Should().Be(44m);
        await _repo.Received(1).GetAberturaPendenteAsync(empresaId, null);
        // Cross-day agrega por intervalo, não pelo dia civil.
        await _repo.DidNotReceive().GetTotalVendasDoDiaAsync(empresaId, hoje, null);
    }

    [Fact]
    public async Task ObterCaixaDia_TrazOPagoNoIfoodDaJanelaDoDia_SemMexerNoSaldo()
    {
        var empresaId = Guid.NewGuid();
        var lojaId = Guid.NewGuid();
        var hoje = EasyStock.Application.Common.HorarioBrasil.Hoje();
        var (ini, fim) = EasyStock.Application.Common.HorarioBrasil.JanelaDiaUtc(hoje);
        _repo.GetFechamentoDoDiaAsync(empresaId, hoje, lojaId).Returns((FechamentoCaixa?)null);
        _repo.GetMovimentosDoDiaAsync(empresaId, hoje, lojaId)
            .Returns(new[] { MovimentoCaixa.Criar(empresaId, "abertura", 100m) });
        _repo.GetTotalVendasDoDiaAsync(empresaId, hoje, lojaId).Returns(0m);
        _repo.GetTotalPagamentosPedidosDoDiaAsync(empresaId, hoje, lojaId).Returns(0m);
        _repo.GetPagoNoIfoodNoIntervaloAsync(empresaId, ini, fim, lojaId).Returns(87.5m);

        var useCase = new ObterCaixaDiaUseCase(new CaixaSaldoCalculator(_repo), _repo);
        var result = await useCase.ExecuteAsync(new ObterCaixaDiaQuery(empresaId, hoje, lojaId));

        result.PagoNoIfood.Should().Be(87.5m);
        result.SaldoEsperado.Should().Be(100m);
    }

    [Fact]
    public async Task ObterCaixaDia_DiaFechado_PagoNoIfoodParaNoInstanteDoFechamento()
    {
        var empresaId = Guid.NewGuid();
        var lojaId = Guid.NewGuid();
        var dia = new DateOnly(2026, 11, 10);
        var (ini, _) = EasyStock.Application.Common.HorarioBrasil.JanelaDiaUtc(dia);
        var fechadoEm = ini.AddHours(18);
        var fechamento = FechamentoCaixa.Criar(empresaId, dia, 0, 0, 0, 0, 0);
        fechamento.FechadoEm = fechadoEm;
        _repo.GetFechamentoDoDiaAsync(empresaId, dia, lojaId).Returns(fechamento);
        _repo.GetMovimentosDoDiaAsync(empresaId, dia, lojaId).Returns(Array.Empty<MovimentoCaixa>());
        _repo.GetPagoNoIfoodNoIntervaloAsync(empresaId, ini, fechadoEm, lojaId).Returns(40m);

        var useCase = new ObterCaixaDiaUseCase(new CaixaSaldoCalculator(_repo), _repo);
        var result = await useCase.ExecuteAsync(new ObterCaixaDiaQuery(empresaId, dia, lojaId));

        result.PagoNoIfood.Should().Be(40m);
    }

    [Fact]
    public async Task ObterCaixaDia_SemPagamentoDoIfood_PagoNoIfoodEZero()
    {
        var empresaId = Guid.NewGuid();
        var hoje = EasyStock.Application.Common.HorarioBrasil.Hoje();
        _repo.GetFechamentoDoDiaAsync(empresaId, hoje, null).Returns((FechamentoCaixa?)null);
        _repo.GetMovimentosDoDiaAsync(empresaId, hoje, null).Returns(Array.Empty<MovimentoCaixa>());

        var result = await new ObterCaixaDiaUseCase(new CaixaSaldoCalculator(_repo), _repo)
            .ExecuteAsync(new ObterCaixaDiaQuery(empresaId, hoje));

        result.PagoNoIfood.Should().Be(0m);
    }

    [Fact]
    public async Task ObterCaixaDia_NaoResolveCrossDay_QuandoDiaTemAberturaPropria()
    {
        var empresaId = Guid.NewGuid();
        var hoje = EasyStock.Application.Common.HorarioBrasil.Hoje();
        _repo.GetFechamentoDoDiaAsync(empresaId, hoje, null).Returns((FechamentoCaixa?)null);
        _repo.GetMovimentosDoDiaAsync(empresaId, hoje, null)
            .Returns(new[] { MovimentoCaixa.Criar(empresaId, "abertura", 100m) });
        _repo.GetTotalVendasDoDiaAsync(empresaId, hoje, null).Returns(0m);
        _repo.GetTotalPagamentosPedidosDoDiaAsync(empresaId, hoje, null).Returns(0m);

        var useCase = new ObterCaixaDiaUseCase(new CaixaSaldoCalculator(_repo), _repo);
        var result = await useCase.ExecuteAsync(new ObterCaixaDiaQuery(empresaId, hoje));

        result.Aberto.Should().BeTrue();
        result.AberturaPendenteCrossDay.Should().BeFalse();
        result.AbertoDesde.Should().BeNull();
        result.SaldoInicial.Should().Be(100m);
        await _repo.DidNotReceive().GetAberturaPendenteAsync(Arg.Any<Guid>(), Arg.Any<Guid?>());
    }

    [Fact]
    public async Task ObterCaixaDia_NaoResolveCrossDay_QuandoDataNaoEHoje()
    {
        var empresaId = Guid.NewGuid();
        var ontem = EasyStock.Application.Common.HorarioBrasil.Hoje().AddDays(-1);
        _repo.GetFechamentoDoDiaAsync(empresaId, ontem, null).Returns((FechamentoCaixa?)null);
        _repo.GetMovimentosDoDiaAsync(empresaId, ontem, null).Returns(Array.Empty<MovimentoCaixa>());
        _repo.GetTotalVendasDoDiaAsync(empresaId, ontem, null).Returns(0m);
        _repo.GetTotalPagamentosPedidosDoDiaAsync(empresaId, ontem, null).Returns(0m);

        var useCase = new ObterCaixaDiaUseCase(new CaixaSaldoCalculator(_repo), _repo);
        var result = await useCase.ExecuteAsync(new ObterCaixaDiaQuery(empresaId, ontem));

        result.Aberto.Should().BeFalse();
        result.AberturaPendenteCrossDay.Should().BeFalse();
        // Dia histórico mantém semântica estrita: não puxa abertura anterior.
        await _repo.DidNotReceive().GetAberturaPendenteAsync(Arg.Any<Guid>(), Arg.Any<Guid?>());
    }

    [Fact]
    public async Task ObterCaixaDia_NaoResolveCrossDay_QuandoDiaJaFechado()
    {
        var empresaId = Guid.NewGuid();
        var hoje = EasyStock.Application.Common.HorarioBrasil.Hoje();
        _repo.GetFechamentoDoDiaAsync(empresaId, hoje, null)
            .Returns(FechamentoCaixa.Criar(empresaId, hoje, 0, 0, 0, 0, 0));
        _repo.GetMovimentosDoDiaAsync(empresaId, hoje, null).Returns(Array.Empty<MovimentoCaixa>());
        _repo.GetTotalVendasDoDiaAsync(empresaId, hoje, null).Returns(0m);
        _repo.GetTotalPagamentosPedidosDoDiaAsync(empresaId, hoje, null).Returns(0m);

        var useCase = new ObterCaixaDiaUseCase(new CaixaSaldoCalculator(_repo), _repo);
        var result = await useCase.ExecuteAsync(new ObterCaixaDiaQuery(empresaId, hoje));

        result.Fechado.Should().BeTrue();
        result.AberturaPendenteCrossDay.Should().BeFalse();
        await _repo.DidNotReceive().GetAberturaPendenteAsync(Arg.Any<Guid>(), Arg.Any<Guid?>());
    }

    [Fact]
    public async Task ObterCaixaDia_RetornaNaoAberto_QuandoHojeSemAberturaNemPendente()
    {
        var empresaId = Guid.NewGuid();
        var hoje = EasyStock.Application.Common.HorarioBrasil.Hoje();
        _repo.GetFechamentoDoDiaAsync(empresaId, hoje, null).Returns((FechamentoCaixa?)null);
        _repo.GetMovimentosDoDiaAsync(empresaId, hoje, null).Returns(Array.Empty<MovimentoCaixa>());
        _repo.GetAberturaPendenteAsync(empresaId, null).Returns((MovimentoCaixa?)null);
        _repo.GetTotalVendasDoDiaAsync(empresaId, hoje, null).Returns(0m);
        _repo.GetTotalPagamentosPedidosDoDiaAsync(empresaId, hoje, null).Returns(0m);

        var useCase = new ObterCaixaDiaUseCase(new CaixaSaldoCalculator(_repo), _repo);
        var result = await useCase.ExecuteAsync(new ObterCaixaDiaQuery(empresaId, hoje));

        result.Aberto.Should().BeFalse();
        result.AberturaPendenteCrossDay.Should().BeFalse();
        result.AbertoDesde.Should().BeNull();
        await _repo.Received(1).GetAberturaPendenteAsync(empresaId, null);
    }

    // ════════════════════════════════════════════════════════════════════
    // CaixaSaldoCalculator — fonte ÚNICA do saldo (BUG-1)
    // ════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task CaixaSaldoCalculator_SomaVendas_NoSaldoEsperado()
    {
        // Regressão BUG-1: o card "CAIXA" do Dashboard derivava o saldo SEM somar as Vendas
        // do período, divergindo da tela /caixa exatamente pelo total de vendas. Agora ambas
        // as telas consomem este calculator — as Vendas SEMPRE entram no saldo.
        var empresaId = Guid.NewGuid();
        var hoje = EasyStock.Application.Common.HorarioBrasil.Hoje();
        _repo.GetFechamentoDoDiaAsync(empresaId, hoje, null).Returns((FechamentoCaixa?)null);
        _repo.GetMovimentosDoDiaAsync(empresaId, hoje, null).Returns(new[]
        {
            MovimentoCaixa.Criar(empresaId, "abertura", 5454m),
            MovimentoCaixa.Criar(empresaId, "saida", 1000m),
        });
        _repo.GetTotalVendasDoDiaAsync(empresaId, hoje, null).Returns(60m);
        _repo.GetTotalPagamentosPedidosDoDiaAsync(empresaId, hoje, null).Returns(0m);

        var b = await new CaixaSaldoCalculator(_repo).CalcularAsync(empresaId, hoje);

        b.TotalVendas.Should().Be(60m);
        // abertura 5454 − saída 1000 + vendas 60 = 4514 (valor exibido em /caixa).
        // O bug fazia o Dashboard mostrar 4454 (4514 − 60), por omitir as vendas.
        b.SaldoEsperado.Should().Be(4514m);
    }

    [Fact]
    public async Task GetLinhasExtras_ListaVendasEPagamentos_OrdenadasPorHora_ComSomaIgualAoTotal()
    {
        // AC-4 (#755): as Vendas e os Pagamentos de pedido entram no saldo esperado mas viviam
        // fora da lista "Movimentos do dia" (que só listava MovimentoCaixa manuais). Resultado:
        // o total do caixa "não batia" com a lista visível. GetLinhasExtras traz essas linhas
        // do MESMO intervalo, para que a soma das linhas == total que entra no saldo.
        var empresaId = Guid.NewGuid();
        var ini = DateTime.UtcNow.Date;
        var fim = ini.AddDays(1);

        var venda = new Venda
        {
            Id = Guid.NewGuid(),
            EmpresaId = empresaId,
            DataVenda = ini.AddHours(15),
            ValorTotal = Dinheiro.FromDecimal(60m),
            FormaPagamentoPrincipal = "dinheiro",
            Observacoes = "Venda balcão",
        };
        var pagamento = new PedidoPagamento
        {
            Id = Guid.NewGuid(),
            PedidoId = Guid.NewGuid(),
            Metodo = "pix",
            Valor = 40m,
            PagoEm = ini.AddHours(10),   // mais cedo que a venda → deve aparecer primeiro
        };

        _repo.GetVendasNoIntervaloAsync(empresaId, ini, fim, null)
            .Returns(new[] { venda });
        _repo.GetPagamentosPedidosListaNoIntervaloAsync(empresaId, ini, fim, null)
            .Returns(new[] { pagamento });

        var linhas = await new CaixaSaldoCalculator(_repo).GetLinhasExtrasAsync(empresaId, ini, fim);

        linhas.Should().HaveCount(2);
        linhas[0].Tipo.Should().Be("pagamento");  // ordenado por hora: 10h antes de 15h
        linhas[1].Tipo.Should().Be("venda");
        linhas.Sum(l => l.Valor).Should().Be(100m); // 60 venda + 40 pagamento == total no saldo
        linhas.Single(l => l.Tipo == "venda").Metodo.Should().Be("dinheiro");
        linhas.Single(l => l.Tipo == "pagamento").Origem.Should().Be("Pedido");
    }

    // ════════════════════════════════════════════════════════════════════
    // #1630 e #1623: dia fechado, caixa esquecido aberto e estorno de entrada
    // ════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task ObterCaixaDia_DiaFechado_MostraORetratoDoFechamento_EOQueEntrouDepoisFicaAParte()
    {
        // #1630-2: fechou com 500 (100 de abertura + 400 em Pix); um Pix de 80 entrou depois de fechar.
        // O dia continua 500, o número do fechamento; os 80 aparecem como pós-fechamento.
        var empresaId = Guid.NewGuid();
        var dia = HorarioBrasil.Hoje().AddDays(-1);
        _repo.GetFechamentoDoDiaAsync(empresaId, dia, null)
            .Returns(FechamentoCaixa.Criar(empresaId, dia, 100m, 0m, 400m, 0m, 0m));
        _repo.GetMovimentosDoDiaAsync(empresaId, dia, null)
            .Returns(new[] { MovimentoCaixa.Criar(empresaId, "abertura", 100m) });
        _repo.GetTotalVendasDoDiaAsync(empresaId, dia, null).Returns(0m);
        _repo.GetTotalPagamentosPedidosDoDiaAsync(empresaId, dia, null).Returns(480m);

        var result = await new ObterCaixaDiaUseCase(new CaixaSaldoCalculator(_repo), _repo)
            .ExecuteAsync(new ObterCaixaDiaQuery(empresaId, dia));

        result.Fechado.Should().BeTrue();
        result.TotalPagamentosPedidos.Should().Be(400m);
        result.SaldoEsperado.Should().Be(500m, "o dia fechado mostra o número do fechamento");
        result.PosFechamento.Should().Be(80m, "o Pix que entrou depois de fechar fica à parte");
    }

    [Fact]
    public async Task ObterCaixaDia_DiaAberto_NaoTemPosFechamento()
    {
        var empresaId = Guid.NewGuid();
        var hoje = HorarioBrasil.Hoje();
        _repo.GetFechamentoDoDiaAsync(empresaId, hoje, null).Returns((FechamentoCaixa?)null);
        _repo.GetMovimentosDoDiaAsync(empresaId, hoje, null)
            .Returns(new[] { MovimentoCaixa.Criar(empresaId, "abertura", 100m) });
        _repo.GetTotalPagamentosPedidosDoDiaAsync(empresaId, hoje, null).Returns(480m);

        var result = await new ObterCaixaDiaUseCase(new CaixaSaldoCalculator(_repo), _repo)
            .ExecuteAsync(new ObterCaixaDiaQuery(empresaId, hoje));

        result.SaldoEsperado.Should().Be(580m);
        result.PosFechamento.Should().Be(0m);
    }

    [Fact]
    public async Task ObterCaixaDia_CaixaEsquecidoAberto_ContaODiaDaAberturaDesdeAMeiaNoiteDeBrasilia()
    {
        // #1630-3: entrega de 80 às 9h, caixa aberto às 11h de ontem e nunca fechado. A sessão começa
        // na meia-noite de Brasília do dia da abertura (ADR-0032), não às 11h: os 80 entram.
        var empresaId = Guid.NewGuid();
        var hoje = HorarioBrasil.Hoje();
        var ontem = hoje.AddDays(-1);
        var aberturaOntem = MovimentoCaixa.Criar(empresaId, "abertura", 100m,
            HorarioBrasil.InstanteUtc(ontem, new TimeOnly(11, 0)));
        var inicioDeOntem = HorarioBrasil.JanelaDiaUtc(ontem).IniUtc;
        var fimDeHoje = HorarioBrasil.JanelaDiaUtc(hoje).FimUtc;
        _repo.GetFechamentoDoDiaAsync(empresaId, hoje, null).Returns((FechamentoCaixa?)null);
        _repo.GetMovimentosDoDiaAsync(empresaId, hoje, null).Returns(Array.Empty<MovimentoCaixa>());
        _repo.GetAberturaPendenteAsync(empresaId, null).Returns(aberturaOntem);
        _repo.GetMovimentosNoIntervaloAsync(empresaId, inicioDeOntem, fimDeHoje, null).Returns(new[] { aberturaOntem });
        _repo.GetTotalPagamentosPedidosNoIntervaloAsync(empresaId, inicioDeOntem, fimDeHoje, null).Returns(80m);

        var result = await new ObterCaixaDiaUseCase(new CaixaSaldoCalculator(_repo), _repo)
            .ExecuteAsync(new ObterCaixaDiaQuery(empresaId, hoje));

        result.AberturaPendenteCrossDay.Should().BeTrue();
        result.AbertoDesde.Should().Be(ontem);
        result.TotalPagamentosPedidos.Should().Be(80m, "a entrega das 9h é do dia da abertura");
        result.SaldoEsperado.Should().Be(180m);
        await _repo.Received().GetPagamentosPedidosListaNoIntervaloAsync(empresaId, inicioDeOntem, fimDeHoje, null);
    }

    [Fact]
    public async Task GetLinhasExtras_VendaEstornada_EntraComoLinhaNegativaNaFormaDaVenda()
    {
        // #1630-4: venda de 50 em dinheiro estornada no dia. O total desconta; as linhas também.
        var empresaId = Guid.NewGuid();
        var ini = DateTime.UtcNow.Date;
        var fim = ini.AddDays(1);
        var venda = new Venda { Id = Guid.NewGuid(), EmpresaId = empresaId, DataVenda = ini.AddHours(13),
            ValorTotal = Dinheiro.FromDecimal(50m), FormaPagamentoPrincipal = "dinheiro" };
        _repo.GetVendasNoIntervaloAsync(empresaId, ini, fim, null).Returns(new[] { venda });
        _repo.GetVendasEstornadasNoIntervaloAsync(empresaId, ini, fim, null)
            .Returns(new[] { new VendaEstornadaCaixa(venda.Id, ini.AddHours(14), 50m, "dinheiro") });

        var linhas = await new CaixaSaldoCalculator(_repo).GetLinhasExtrasAsync(empresaId, ini, fim);

        linhas.Sum(l => l.Valor).Should().Be(0m);
        var estorno = linhas.Single(l => l.Tipo == "estorno");
        estorno.Valor.Should().Be(-50m);
        estorno.Metodo.Should().Be("dinheiro");
        estorno.Hora.Should().Be(ini.AddHours(14));
    }

    [Fact]
    public async Task GetLinhasExtras_VendaCancelada_LeVendaCanceladaEEstornoDeSaidaSegueEstorno()
    {
        var empresaId = Guid.NewGuid();
        var ini = DateTime.UtcNow.Date;
        var fim = ini.AddDays(1);
        _repo.GetVendasNoIntervaloAsync(empresaId, ini, fim, null).Returns(Array.Empty<Venda>());
        _repo.GetVendasEstornadasNoIntervaloAsync(empresaId, ini, fim, null).Returns(new[]
        {
            new VendaEstornadaCaixa(Guid.NewGuid(), ini.AddHours(14), 60m, "dinheiro", Cancelada: true),
            new VendaEstornadaCaixa(Guid.NewGuid(), ini.AddHours(15), 20m, "pix")
        });

        var linhas = await new CaixaSaldoCalculator(_repo).GetLinhasExtrasAsync(empresaId, ini, fim);

        linhas.Single(l => l.Valor == -60m).Descricao.Should().Be("Venda cancelada");
        linhas.Single(l => l.Valor == -20m).Descricao.Should().Be("Estorno de venda");
    }

    private EstornarMovimentoCaixaUseCase NovoEstornar() => new(_repo, _uow,
        new ObterCaixaDiaUseCase(new CaixaSaldoCalculator(_repo), _repo),
        Substitute.For<ILogger<EstornarMovimentoCaixaUseCase>>());

    private MovimentoCaixa GavetaComSuprimentoDe100ESangriaDe80(Guid empresaId)
    {
        var suprimento = MovimentoCaixa.Criar(empresaId, "entrada", 100m);
        suprimento.Metodo = "dinheiro";
        var sangria = MovimentoCaixa.Criar(empresaId, "saida", 80m);
        sangria.Metodo = "dinheiro";
        _repo.GetMovimentoAsync(empresaId, suprimento.Id).Returns(suprimento);
        _repo.GetFechamentoDoDiaAsync(empresaId, Arg.Any<DateOnly>(), null).Returns((FechamentoCaixa?)null);
        _repo.GetMovimentosDoDiaAsync(empresaId, Arg.Any<DateOnly>(), null)
            .Returns(new[] { MovimentoCaixa.Criar(empresaId, "abertura", 0m), suprimento, sangria });
        return suprimento;
    }

    [Fact]
    public async Task EstornarMovimento_RecusaEstornarSuprimento_QuandoAGavetaFicariaNegativa()
    {
        // #1623-d: abertura 0, suprimento de 100 e sangria de 80, tudo em dinheiro. Estornar o
        // suprimento deixaria a gaveta em −80: recusa como a sangria acima do saldo.
        var empresaId = Guid.NewGuid();
        var suprimento = GavetaComSuprimentoDe100ESangriaDe80(empresaId);

        var act = () => NovoEstornar().ExecuteAsync(new EstornarMovimentoCaixaCommand(empresaId, suprimento.Id));

        await act.Should().ThrowAsync<UseCaseValidationException>().WithMessage("A gaveta ficaria negativa em R$*80,00*");
        suprimento.EstornadoEm.Should().BeNull();
        await _uow.DidNotReceive().CommitAsync();
    }

    [Fact]
    public async Task EstornarMovimento_Suprimento_TravaOCaixaAntesDeConferirAGaveta()
    {
        var empresaId = Guid.NewGuid();
        var suprimento = MovimentoCaixa.Criar(empresaId, "entrada", 100m);
        suprimento.Metodo = "dinheiro";
        _repo.GetMovimentoAsync(empresaId, suprimento.Id).Returns(suprimento);
        _repo.GetMovimentosDoDiaAsync(empresaId, Arg.Any<DateOnly>(), null)
            .Returns(new[] { MovimentoCaixa.Criar(empresaId, "abertura", 0m), suprimento });

        await NovoEstornar().ExecuteAsync(new EstornarMovimentoCaixaCommand(empresaId, suprimento.Id));

        Received.InOrder(() =>
        {
            _repo.TravarSaidasAsync(empresaId, null, Arg.Any<CancellationToken>());
            _repo.GetMovimentosDoDiaAsync(empresaId, Arg.Any<DateOnly>(), null);
            _repo.UpdateMovimentoAsync(suprimento);
        });
        suprimento.EstornadoEm.Should().NotBeNull();
    }

    [Fact]
    public async Task EstornarMovimento_Suprimento_EstornadoPorOutraTelaNoMeioDoCaminho_NaoFalaDeGavetaNemEstornaDeNovo()
    {
        // Dois cliques: o outro estorno gravou entre a leitura e a trava. O caixa já não tem a entrada.
        var empresaId = Guid.NewGuid();
        var suprimento = MovimentoCaixa.Criar(empresaId, "entrada", 100m);
        suprimento.Metodo = "dinheiro";
        _repo.GetMovimentoAsync(empresaId, suprimento.Id).Returns(suprimento);
        _repo.GetMovimentosDoDiaAsync(empresaId, Arg.Any<DateOnly>(), null)
            .Returns(new[] { MovimentoCaixa.Criar(empresaId, "abertura", 0m) });

        var act = () => NovoEstornar().ExecuteAsync(new EstornarMovimentoCaixaCommand(empresaId, suprimento.Id));

        await act.Should().ThrowAsync<UseCaseValidationException>().WithMessage("*já foi estornado*");
        suprimento.EstornadoEm.Should().BeNull();
        await _repo.DidNotReceive().UpdateMovimentoAsync(Arg.Any<MovimentoCaixa>());
    }

    [Fact]
    public async Task EstornarMovimento_SuprimentoVindoDoPwa_NaoPassaPelaGuardaDaGaveta()
    {
        // O PWA promove a exclusão já feita no aparelho, como a sangria mobile (FIN-003).
        var empresaId = Guid.NewGuid();
        var suprimento = GavetaComSuprimentoDe100ESangriaDe80(empresaId);

        var result = await NovoEstornar().ExecuteAsync(
            new EstornarMovimentoCaixaCommand(empresaId, suprimento.Id, Origem: "mobile"));

        result!.EstornadoEm.Should().NotBeNull();
        // #2736: a trava vale para qualquer origem (o fechamento a toma); só a conferência da gaveta fica de fora.
        await _repo.Received(1).TravarSaidasAsync(empresaId, null, Arg.Any<CancellationToken>());
    }
}
