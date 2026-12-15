using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Notifications;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Services.Notifications;
using EasyStock.Application.UseCases.Financeiro.Pagamentos;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace EasyStock.Application.Tests.Helpers;

/// <summary>#3784: a remoção avisa a operação do Pix pago sem registro; quem não olha o aviso recebe substitutos.</summary>
internal static class RemocaoCobrancaPixTeste
{
    public static RemocaoCobrancaPix Criar(IEfiPixService pix, ILogger<RemocaoCobrancaPix>? log = null,
        INotificadorService? notificador = null, IUnitOfWork? uow = null) =>
        new(pix, notificador ?? Substitute.For<INotificadorService>(), Substitute.For<IEventoNotificacaoRepository>(),
            Options.Create(new PrazosOptions()), uow ?? Substitute.For<IUnitOfWork>(), log ?? NullLogger<RemocaoCobrancaPix>.Instance);
}
