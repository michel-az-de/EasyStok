using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Notifications;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Services.Auth;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace EasyStock.Application.Tests.Services.Auth;

/// <summary>
/// #3761 (seguranca-2, refutado): o pedido de troca de e-mail apaga todo token de confirmação anterior do usuário
/// antes de emitir o do endereço novo. O link velho (enviado ao endereço X ou do cadastro) não existe mais quando
/// o pendente vira Y, então não aplica Y sem prova de posse de Y.
/// </summary>
public class TrocaDeEmailInvalidaLinksAnterioresTests
{
    [Fact]
    public async Task NovoPedidoApagaOsTokensAnterioresAntesDeEmitirOCorrente()
    {
        var tokens = Substitute.For<IEmailConfirmationTokenRepository>();
        var usuarios = Substitute.For<IUsuarioRepository>();
        var servico = new TrocaDeContatoService(
            usuarios, tokens, Substitute.For<INotificadorService>(), Substitute.For<IEmpresaPadraoResolver>(),
            Substitute.For<ITenantContextAccessor>(), Substitute.For<ICurrentUserAccessor>(), Substitute.For<IPasswordHasher>(),
            Substitute.For<IUnitOfWork>(),
            new ConfigurationBuilder().AddInMemoryCollection([new("Auth:TrustedLinkOrigins:0", "https://app.exemplo.test")]).Build(), TimeProvider.System,
            Substitute.For<ILogger<TrocaDeContatoService>>());
        var ana = Usuario.Criar("Ana", "ana@casadababa.com", "hash");

        await servico.SolicitarTrocaDeEmailAsync(ana, "y@casadababa.com", Guid.NewGuid());

        Received.InOrder(() =>
        {
            tokens.DeleteAllByUsuarioIdAsync(ana.Id);
            tokens.AddAsync(Arg.Is<EmailConfirmationToken>(t => t.UsuarioId == ana.Id));
        });
        ana.EmailPendente.Should().Be("y@casadababa.com");
    }
}
