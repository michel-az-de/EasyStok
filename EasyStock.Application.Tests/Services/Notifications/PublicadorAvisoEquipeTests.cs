using System.Text.Json;
using EasyStock.Application.Ports.Output.Notifications;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Services.Notifications;
using EasyStock.Application.Tests.Services.Auth;
using EasyStock.Domain.Enums.Notifications;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace EasyStock.Application.Tests.Services.Notifications;

/// <summary>#2917: o template do WhatsApp já fecha a frase com ponto; texto livre com ponto final saía com "..".</summary>
public class PublicadorAvisoEquipeTests
{
    private readonly INotificadorService _notificador = Substitute.For<INotificadorService>();

    private string Campo(string nome)
    {
        var chamada = _notificador.ReceivedCalls()
            .Single(c => c.GetMethodInfo().Name == nameof(INotificadorService.EnfileirarEventoAsync));
        return JsonDocument.Parse((string)chamada.GetArguments()[2]!).RootElement.GetProperty(nome).GetString()!;
    }

    [Theory]
    [InlineData("Novo contato pelo chat do site.", "Novo contato pelo chat do site")]
    [InlineData(" pediu desconto. ", "pediu desconto")]
    [InlineData("pediu para falar com uma pessoa", "pediu para falar com uma pessoa")]
    public async Task MotivoChegaAoTemplateSemPontoFinal(string motivo, string esperado)
    {
        await new PublicadorAvisoEquipe(_notificador).AtencaoNoAtendimentoAsync(Guid.NewGuid(), Guid.NewGuid(), "Teste", motivo);

        Campo("motivo").Should().Be(esperado);
    }

    [Fact]
    public async Task ProblemaDoPagamentoChegaAoTemplateSemPontoFinal()
    {
        await new PublicadorAvisoEquipe(_notificador).ProblemaNoPagamentoAsync(
            Guid.NewGuid(), Guid.NewGuid(), "Teste", "Pagamento recusado.", "chave-1");

        Campo("problema").Should().Be("Pagamento recusado");
    }

    /// <summary>#4106: sem nome, o campo não vai no payload; nulo vira texto vazio e o "??" do modelo não troca (saía "()").</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public async Task ProblemaDoPagamentoSemNomeNaoMandaOCampoVazio(string? cliente)
    {
        await new PublicadorAvisoEquipe(_notificador).ProblemaNoPagamentoAsync(Guid.NewGuid(), Guid.NewGuid(), cliente, "Pagamento recusado", "chave-1");

        var chamada = _notificador.ReceivedCalls().Single();
        JsonDocument.Parse((string)chamada.GetArguments()[2]!).RootElement.TryGetProperty("cliente", out _).Should().BeFalse();
    }

    /// <summary>#4106: a chave vira o CorrelationId, coluna de 64 caracteres; maior que isso, o alerta nunca era gravado.</summary>
    [Theory]
    [InlineData(41, true)]
    [InlineData(42, false)]
    public async Task ChaveDoProblemaCabeNaColunaDoEvento(int tamanho, bool cabe)
    {
        var publicar = () => new PublicadorAvisoEquipe(_notificador).ProblemaNoPagamentoAsync(
            Guid.NewGuid(), Guid.NewGuid(), "Teste", "Pagamento recusado", new string('x', tamanho));

        if (cabe) await publicar.Should().NotThrowAsync();
        else await publicar.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task AlertaDepoisDoCommitDescartaOPendenteAntesDeGravar()
    {
        var uow = Substitute.For<IUnitOfWork>();
        var passos = new List<string>();
        uow.When(u => u.DescartarAlteracoesPendentes()).Do(_ => passos.Add("descartar"));
        uow.When(u => u.CommitAsync()).Do(_ => passos.Add("gravar"));
        _notificador.When(n => n.EnfileirarEventoAsync(Arg.Any<TipoEventoNotificacao>(), Arg.Any<Guid>(), Arg.Any<string>(),
                Arg.Any<Guid?>(), Arg.Any<CancellationToken>(), Arg.Any<string?>()))
            .Do(_ => passos.Add("enfileirar"));

        await new PublicadorAvisoEquipe(_notificador).ProblemaNoPagamentoDepoisDoCommitAsync(
            uow, NullLogger.Instance, Guid.NewGuid(), Guid.NewGuid(), "Teste", "Pagamento recusado", "chave-1");

        passos.Should().Equal("descartar", "enfileirar", "gravar");
    }

    [Fact]
    public async Task FalhaDoAlertaDepoisDoCommitViraLogENaoDerrubaQuemChamou()
    {
        var uow = Substitute.For<IUnitOfWork>();
        uow.CommitAsync().Returns(Task.FromException<int>(new InvalidOperationException("banco fora")));
        var logger = new LoggerQueGuarda<PublicadorAvisoEquipeTests>();

        await new PublicadorAvisoEquipe(_notificador).ProblemaNoPagamentoDepoisDoCommitAsync(
            uow, logger, Guid.NewGuid(), Guid.NewGuid(), "Teste", "Pagamento recusado", "chave-1");

        logger.Eventos.Should().ContainSingle(e => e.Nivel == LogLevel.Error);
        uow.Received(2).DescartarAlteracoesPendentes();
    }

    [Theory]
    [InlineData("av:abc:1:2:eq")]
    [InlineData(null)]
    public async Task AtencaoNoAtendimento_RepassaAChaveDeDeduplicacaoComoCorrelacaoDoEvento(string? chave)
    {
        // #3682: o aviso repetido na janela usa a mesma chave; sem chave (escalada) o evento nasce sem correlação própria.
        await new PublicadorAvisoEquipe(_notificador).AtencaoNoAtendimentoAsync(Guid.NewGuid(), Guid.NewGuid(), "Teste", "pediu desconto", default, chave);

        var chamada = _notificador.ReceivedCalls()
            .Single(c => c.GetMethodInfo().Name == nameof(INotificadorService.EnfileirarEventoAsync));
        chamada.GetArguments().Should().Contain(chave is null ? [(object?)null] : [(object?)chave]);
    }
}
