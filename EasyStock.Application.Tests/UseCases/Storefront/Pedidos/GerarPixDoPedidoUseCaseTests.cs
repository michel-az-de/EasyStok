using EasyStock.Application.Ports.Output.Pagamentos;
using EasyStock.Application.Tests.Helpers;
using EasyStock.Application.Tests.UseCases.Pedidos.Cobranca;
using EasyStock.Application.UseCases.Pedidos.Cobranca;
using EasyStock.Application.UseCases.Storefront.Pedidos;
using EasyStock.Domain.Entities.Pagamentos;
using EasyStock.Domain.Exceptions.Storefront;
using EasyStock.Domain.Sales;
using Microsoft.Extensions.Logging.Abstractions;
using StorefrontEntity = EasyStock.Domain.Entities.Storefront.Storefront;

namespace EasyStock.Application.Tests.UseCases.Storefront.Pedidos;

public class GerarPixDoPedidoUseCaseTests
{
    private const string Slug = "casa-da-baba";
    private static readonly DateTime Agora = CobrancaPedidoFixture.Agora;

    private static (CobrancaPedidoFixture F, GerarPixDoPedidoUseCase Uc, List<CriarPixCommand> Chamadas) Montar(
        string status = StatusPedidoMapper.AguardandoPagamento)
    {
        var f = new CobrancaPedidoFixture(status);
        var storefront = StorefrontEntity.Criar(f.EmpresaId, Slug, "Casa da Baba", 0m);
        storefront.Ativar();
        f.StorefrontRepo.GetBySlugAsync(Slug, Arg.Any<CancellationToken>()).Returns(storefront);
        f.Uow.SetupExecuteInTransactionSemRetry<GeracaoPix>();
        var chamadas = new List<CriarPixCommand>();
        f.MpClient.CriarPagamentoPixAsync(Arg.Any<CriarPixCommand>(), Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                var c = ci.Arg<CriarPixCommand>();
                chamadas.Add(c);
                return new PixCriadoResult("pay-1", "00020126copia", "QkFTRTY0", c.ExpiraEm);
            });
        var uc = new GerarPixDoPedidoUseCase(f.StorefrontRepo, f.PedidoRepo, f.CobrancaRepo, f.MpClient, f.Uow,
            f.Relogio, NullLogger<GerarPixDoPedidoUseCase>.Instance);
        return (f, uc, chamadas);
    }

    // Cobrança como o GerarCobranca cria: criada um minuto antes de Agora, expira em 30 min dela.
    private static CobrancaPedido NovaOnline(CobrancaPedidoFixture f) =>
        f.AdicionarOnline(expiraEm: Agora.AddMinutes(29));

    // Prazo determinístico: CriadaEm (Agora - 1 min) + validade da cobrança (30) + 31 min.
    private static readonly DateTime Prazo = Agora.AddMinutes(-1) + GerarCobrancaPedidoUseCase.Validade + TimeSpan.FromMinutes(31);

    [Fact]
    public async Task PrimeiraChamada_ProrrogaParaPrazoDaCriacaoComChaveDaCobranca()
    {
        var (f, uc, chamadas) = Montar();
        f.Relogio.Agora = Agora.AddMilliseconds(789);
        var cobranca = NovaOnline(f);

        var r = await uc.ExecuteAsync(Slug, f.Pedido.Id);

        r.Should().Be(new PixDoPedidoResult("00020126copia", "QkFTRTY0", Prazo, cobranca.Valor));
        var cmd = chamadas.Should().ContainSingle().Subject;
        cmd.IdempotencyKey.Should().Be($"pix-{cobranca.Id:N}");
        cmd.ExpiraEm.Should().Be(Prazo);
        cmd.Valor.Should().Be(cobranca.Valor);
        cmd.PedidoId.Should().Be(f.Pedido.Id);
        cmd.EmailPagador.Should().BeNull();
        cmd.Descricao.Should().Contain("Casa da Baba");
        cobranca.ExpiraEm.Should().Be(Prazo);
        (Prazo - f.Relogio.Agora).Should().BeGreaterThanOrEqualTo(TimeSpan.FromMinutes(30));
        await f.PedidoRepo.Received(1).TravarAsync(f.EmpresaId, f.Pedido.Id, Arg.Any<CancellationToken>());
        await f.Uow.Received(1).CommitAsync();
    }

    [Fact]
    public async Task PrimeiraChamadaNaBordaDaValidade_Manda30MinOuMaisAFrente()
    {
        var (f, uc, chamadas) = Montar();
        f.Relogio.Agora = Agora.AddMinutes(28).AddSeconds(59);
        NovaOnline(f);

        var r = await uc.ExecuteAsync(Slug, f.Pedido.Id);

        r.ExpiraEm.Should().Be(Prazo);
        chamadas.Should().ContainSingle().Which.ExpiraEm.Should().Be(Prazo);
        (r.ExpiraEm - f.Relogio.Agora).Should().BeGreaterThanOrEqualTo(TimeSpan.FromMinutes(30));
    }

    [Fact]
    public async Task PrimeiraChamada_EstendeAPreferenciaDoCheckoutProAoMesmoPrazo()
    {
        var (f, uc, _) = Montar();
        NovaOnline(f);

        await uc.ExecuteAsync(Slug, f.Pedido.Id);

        await f.MpClient.Received(1).ExpirarPreferenciaAsync("pref-antiga", Prazo, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task FalhaAoEstenderAPreferencia_SoLoga_ERespondeOPix()
    {
        var (f, uc, _) = Montar();
        NovaOnline(f);
        f.MpClient.ExpirarPreferenciaAsync(Arg.Any<string>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException(new HttpRequestException("500")));

        var r = await uc.ExecuteAsync(Slug, f.Pedido.Id);

        r.ExpiraEm.Should().Be(Prazo);
        await f.Uow.Received(1).CommitAsync();
    }

    [Fact]
    public async Task CommitDaTransacaoFalha_NaoEstendeAPreferencia()
    {
        var (f, uc, _) = Montar();
        NovaOnline(f);
        f.Uow.ExecuteInTransactionSemRetryAsync(Arg.Any<Func<CancellationToken, Task<GeracaoPix>>>(), Arg.Any<CancellationToken>())
            .Returns<Task<GeracaoPix>>(call => FalharNoCommit(call.Arg<Func<CancellationToken, Task<GeracaoPix>>>()));

        var act = () => uc.ExecuteAsync(Slug, f.Pedido.Id);

        await act.Should().ThrowAsync<InvalidOperationException>();
        await f.MpClient.DidNotReceive().ExpirarPreferenciaAsync(Arg.Any<string>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>());

        static async Task<GeracaoPix> FalharNoCommit(Func<CancellationToken, Task<GeracaoPix>> acao)
        {
            await acao(CancellationToken.None);
            throw new InvalidOperationException("commit falhou");
        }
    }

    [Fact]
    public async Task SegundaChamada_ReusaOPrazoEAChaveSemReestenderAPreferencia()
    {
        var (f, uc, chamadas) = Montar();
        NovaOnline(f);

        var primeira = await uc.ExecuteAsync(Slug, f.Pedido.Id);
        f.Relogio.Agora = Agora.AddMinutes(2);
        var segunda = await uc.ExecuteAsync(Slug, f.Pedido.Id);

        chamadas.Should().HaveCount(2);
        chamadas[1].Should().Be(chamadas[0]);
        segunda.ExpiraEm.Should().Be(primeira.ExpiraEm);
        await f.Uow.Received(1).CommitAsync();
        await f.MpClient.Received(1).ExpirarPreferenciaAsync(Arg.Any<string>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task FalhaNoMpSeguidaDeNovaChamada_MandaOMesmoCorpoEAMesmaChave()
    {
        var (f, uc, chamadas) = Montar();
        NovaOnline(f);
        var falhas = 1;
        f.MpClient.CriarPagamentoPixAsync(Arg.Any<CriarPixCommand>(), Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                var c = ci.Arg<CriarPixCommand>();
                chamadas.Add(c);
                if (falhas-- > 0) throw new TimeoutException("mp");
                return new PixCriadoResult("pay-1", "00020126copia", "QkFTRTY0", c.ExpiraEm);
            });

        var falhou = () => uc.ExecuteAsync(Slug, f.Pedido.Id);
        await falhou.Should().ThrowAsync<MercadoPagoIndisponivelException>();
        f.Relogio.Agora = Agora.AddSeconds(40);
        await uc.ExecuteAsync(Slug, f.Pedido.Id);

        chamadas.Should().HaveCount(2);
        chamadas[1].Should().Be(chamadas[0]);
        chamadas[1].ExpiraEm.Should().Be(Prazo);
    }

    [Fact]
    public async Task PedidoPago_SemPix()
    {
        var (f, uc, chamadas) = Montar(StatusPedidoMapper.Preparando);
        NovaOnline(f);

        var act = () => uc.ExecuteAsync(Slug, f.Pedido.Id);

        (await act.Should().ThrowAsync<CobrancaPedidoConflitoException>()).Which.Codigo.Should().Be("sem_pix");
        chamadas.Should().BeEmpty();
    }

    [Fact]
    public async Task SemCobrancaOnline_SemPix()
    {
        var (f, uc, _) = Montar();
        f.AdicionarNaEntrega();

        var act = () => uc.ExecuteAsync(Slug, f.Pedido.Id);

        (await act.Should().ThrowAsync<CobrancaPedidoConflitoException>()).Which.Codigo.Should().Be("sem_pix");
    }

    [Fact]
    public async Task CobrancaVencida_SemPix()
    {
        var (f, uc, chamadas) = Montar();
        f.AdicionarOnline(expiraEm: Agora.AddMinutes(29));
        f.Relogio.Agora = Agora.AddMinutes(30);

        var act = () => uc.ExecuteAsync(Slug, f.Pedido.Id);

        (await act.Should().ThrowAsync<CobrancaPedidoConflitoException>()).Which.Codigo.Should().Be("sem_pix");
        chamadas.Should().BeEmpty();
    }

    [Fact]
    public async Task StorefrontInexistente_Lanca()
    {
        var (f, uc, _) = Montar();
        f.StorefrontRepo.GetBySlugAsync("outra", Arg.Any<CancellationToken>()).Returns((StorefrontEntity?)null);

        var act = () => uc.ExecuteAsync("outra", f.Pedido.Id);

        await act.Should().ThrowAsync<StorefrontNaoEncontradoException>();
    }

    [Theory]
    [MemberData(nameof(Falhas))]
    public async Task FalhaNoMp_Indisponivel_SemGravar(Exception falha)
    {
        var (f, uc, _) = Montar();
        var cobranca = NovaOnline(f);
        var expiraAntes = cobranca.ExpiraEm;
        f.MpClient.CriarPagamentoPixAsync(Arg.Any<CriarPixCommand>(), Arg.Any<CancellationToken>())
            .Returns<PixCriadoResult>(_ => throw falha);

        var act = () => uc.ExecuteAsync(Slug, f.Pedido.Id);

        await act.Should().ThrowAsync<MercadoPagoIndisponivelException>();
        cobranca.ExpiraEm.Should().Be(expiraAntes);
        await f.Uow.DidNotReceive().CommitAsync();
    }

    public static TheoryData<Exception> Falhas() => new()
    {
        new HttpRequestException("400"),
        new MercadoPagoNaoConfiguradoException(),
        new InvalidOperationException("sem qr"),
    };
}
