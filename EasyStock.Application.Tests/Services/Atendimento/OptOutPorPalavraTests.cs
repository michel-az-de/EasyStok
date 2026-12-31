using EasyStock.Application.Ports.Output.Atendimento;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Services.Atendimento;
using EasyStock.Application.Tests.Helpers;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;
using Microsoft.Extensions.Logging.Abstractions;

namespace EasyStock.Application.Tests.Services.Atendimento;

/// <summary>#3882: a confirmação do opt-out já saiu; a requisição cancelada não pode descartar o registro dela.</summary>
public class OptOutPorPalavraTests
{
    private static readonly DateTime Agora = new(2026, 12, 17, 15, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task RequisicaoCanceladaDepoisDoEnvio_AindaGravaAConfirmacao()
    {
        var empresa = Guid.NewGuid();
        var conversa = Conversa.Abrir(empresa, "5511987654321", Agora.AddMinutes(-5), "Maria");
        var canal = Substitute.For<ICanalMensageria>();
        canal.Canal.Returns(CanalConversa.WhatsApp);
        var conversas = Substitute.For<IConversaRepository>();
        var gravadas = new List<Mensagem>();
        conversas.When(r => r.AddMensagemAsync(Arg.Any<Mensagem>(), Arg.Any<CancellationToken>())).Do(ci => gravadas.Add(ci.Arg<Mensagem>()));
        var uow = Substitute.For<IUnitOfWork>().SetupExecuteInTransactionSemRetry<bool>();
        using var cts = new CancellationTokenSource();
        canal.EnviarTextoAsync(Arg.Any<string>(), OptOutPorPalavra.Confirmacao, Arg.Any<CancellationToken>())
            .Returns(_ => { cts.Cancel(); return "wamid.sair"; });
        var optOut = new OptOutPorPalavra(Substitute.For<IConsentimentoContatoRepository>(), conversas, new ResolvedorCanal([canal]), uow,
            NullLogger<OptOutPorPalavra>.Instance);

        await optOut.ConfirmarAsync(empresa, conversa, Agora, cts.Token);

        gravadas.Should().ContainSingle().Which.Status.Should().Be(StatusMensagem.Enviada);
    }
}
