using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.UseCases.Integracoes;
using EasyStock.Domain.Integration;
using Microsoft.Extensions.Time.Testing;

namespace EasyStock.Application.Tests.UseCases.Integracoes;

/// <summary>F1.1 (#3857): conectar e desconectar a loja do iFood, com auditoria e sem revelar de quem é um merchant.</summary>
public class ConexaoIntegracaoUseCasesTests
{
    private const string Merchant = "merchant-da-loja-123";
    private readonly Guid _empresa = Guid.NewGuid();
    private readonly Guid _usuarioId = Guid.NewGuid();
    private readonly IConexaoIntegracaoRepository _conexoes = Substitute.For<IConexaoIntegracaoRepository>();
    private readonly IAuditLogRepository _auditoria = Substitute.For<IAuditLogRepository>();
    private readonly ICurrentUserAccessor _usuario = Substitute.For<ICurrentUserAccessor>();
    private readonly IUnitOfWork _uow = Substitute.For<IUnitOfWork>();
    private readonly FakeTimeProvider _relogio = new(new DateTimeOffset(2026, 12, 16, 12, 0, 0, TimeSpan.Zero));
    private readonly List<AuditLog> _linhas = [];

    public ConexaoIntegracaoUseCasesTests()
    {
        _usuario.UsuarioId.Returns(_usuarioId);
        _auditoria.AddAsync(Arg.Do<AuditLog>(_linhas.Add)).Returns(Task.CompletedTask);
    }

    private DateTime Agora => _relogio.GetUtcNow().UtcDateTime;
    private ConectarConexaoIntegracaoUseCase Conectar() => new(_conexoes, _auditoria, _usuario, _uow, _relogio);
    private DesconectarConexaoIntegracaoUseCase Desconectar() => new(_conexoes, _auditoria, _usuario, _uow, _relogio);

    [Fact]
    public async Task Merchant_ja_vinculado_a_outra_empresa_e_recusado()
    {
        var violacao = new InvalidOperationException("23505 ix_conexao_integracao_provedor_identificador_ativa (merchant-da-loja-123)");
        _uow.CommitAsync().Returns<int>(_ => throw violacao);
        _uow.EhViolacaoDeUnicidade(violacao).Returns(true);

        var act = () => Conectar().ExecuteAsync(new(_empresa, "ifood", Merchant));

        var erro = (await act.Should().ThrowAsync<UseCaseValidationException>()).Which;
        erro.Message.Should().NotContain(Merchant).And.NotContain("23505").And.NotContain("ix_");
        _uow.Received(1).DescartarAlteracoesPendentes();
    }

    [Fact]
    public async Task Conectar_grava_ativa_sem_teste_e_fora_do_polling()
    {
        ConexaoIntegracao? gravada = null;
        await _conexoes.AdicionarAsync(Arg.Do<ConexaoIntegracao>(c => gravada = c), Arg.Any<CancellationToken>());

        var modo = await Conectar().ExecuteAsync(new(_empresa, " iFood ", $" {Merchant} "));

        modo.Should().Be(ModoConexaoIntegracao.Producao);
        gravada.Should().NotBeNull();
        gravada!.EmpresaId.Should().Be(_empresa);
        gravada.Provedor.Should().Be("ifood");
        gravada.IdentificadorExterno.Should().Be(Merchant);
        gravada.Saude.Should().Be(SaudeConexaoIntegracao.SemTeste);
        gravada.EntraNoPolling.Should().BeFalse();
    }

    [Fact]
    public async Task Conectar_de_novo_a_conexao_desconectada_reativa_a_mesma_linha()
    {
        var existente = ConexaoIntegracao.Criar(_empresa, "ifood", "antigo", Agora);
        existente.Desconectar(false, Agora);
        _conexoes.ObterAsync(_empresa, "ifood", Arg.Any<CancellationToken>()).Returns(existente);

        await Conectar().ExecuteAsync(new(_empresa, "ifood", Merchant));

        existente.Modo.Should().Be(ModoConexaoIntegracao.Producao);
        existente.IdentificadorExterno.Should().Be(Merchant);
        await _conexoes.DidNotReceive().AdicionarAsync(Arg.Any<ConexaoIntegracao>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("", "m")]
    [InlineData("ifood", "  ")]
    public async Task Conectar_sem_provedor_ou_identificador_e_recusado(string provedor, string identificador)
    {
        var act = () => Conectar().ExecuteAsync(new(_empresa, provedor, identificador));
        await act.Should().ThrowAsync<UseCaseValidationException>();
        await _uow.DidNotReceive().CommitAsync();
    }

    [Fact]
    public async Task Desconectar_com_pedido_aberto_vira_somente_consulta()
    {
        var existente = ConexaoIntegracao.Criar(_empresa, "ifood", Merchant, Agora);
        _conexoes.ObterAsync(_empresa, "ifood", Arg.Any<CancellationToken>()).Returns(existente);
        _conexoes.ExistePedidoAbertoDoCanalAsync(_empresa, "ifood", Arg.Any<CancellationToken>()).Returns(true);

        var modo = await Desconectar().ExecuteAsync(new(_empresa, "ifood"));

        modo.Should().Be(ModoConexaoIntegracao.SomenteConsulta);
        existente.Modo.Should().Be(ModoConexaoIntegracao.SomenteConsulta);
    }

    [Fact]
    public async Task Desconectar_de_novo_com_pedidos_zerados_conclui_a_desconexao()
    {
        var existente = ConexaoIntegracao.Criar(_empresa, "ifood", Merchant, Agora);
        _conexoes.ObterAsync(_empresa, "ifood", Arg.Any<CancellationToken>()).Returns(existente);
        _conexoes.ExistePedidoAbertoDoCanalAsync(_empresa, "ifood", Arg.Any<CancellationToken>()).Returns(true, false);

        await Desconectar().ExecuteAsync(new(_empresa, "ifood"));
        existente.Modo.Should().Be(ModoConexaoIntegracao.SomenteConsulta);

        await Desconectar().ExecuteAsync(new(_empresa, "ifood"));
        existente.Modo.Should().Be(ModoConexaoIntegracao.Desconectado);
    }

    [Fact]
    public async Task Desconectar_conexao_inexistente_e_recusado()
    {
        var act = () => Desconectar().ExecuteAsync(new(_empresa, "ifood"));
        await act.Should().ThrowAsync<UseCaseValidationException>();
    }

    [Fact]
    public async Task Conectar_e_desconectar_geram_auditoria()
    {
        var existente = ConexaoIntegracao.Criar(_empresa, "ifood", Merchant, Agora);
        _conexoes.ObterAsync(_empresa, "ifood", Arg.Any<CancellationToken>()).Returns((ConexaoIntegracao?)null, existente);

        await Conectar().ExecuteAsync(new(_empresa, "ifood", Merchant));
        await Desconectar().ExecuteAsync(new(_empresa, "ifood"));

        _linhas.Select(l => l.Acao).Should().Equal("integracao.conectada", "integracao.desconectada");
        _linhas.Should().OnlyContain(l => l.UsuarioId == _usuarioId && l.EmpresaId == _empresa && l.Sucesso);
        _linhas.Should().OnlyContain(l => l.Detalhes != null && !l.Detalhes.Contains(Merchant));
        await _uow.Received(2).CommitAsync();
    }

    [Fact]
    public async Task Falha_ao_gravar_a_auditoria_falha_a_acao()
    {
        _auditoria.AddAsync(Arg.Any<AuditLog>()).Returns<Task>(_ => throw new InvalidOperationException("auditoria fora"));

        var act = () => Conectar().ExecuteAsync(new(_empresa, "ifood", Merchant));

        await act.Should().ThrowAsync<InvalidOperationException>();
        await _uow.DidNotReceive().CommitAsync();
    }
    [Fact]
    public async Task Consultar_sem_conexao_devolve_nulo_e_com_conexao_devolve_o_estado()
    {
        var consultar = new ConsultarConexaoIntegracaoUseCase(_conexoes);
        (await consultar.ExecuteAsync(_empresa, "ifood")).Should().BeNull();

        _conexoes.ObterAsync(_empresa, "ifood", Arg.Any<CancellationToken>())
            .Returns(ConexaoIntegracao.Criar(_empresa, "ifood", Merchant, Agora));
        var dto = await consultar.ExecuteAsync(_empresa, "ifood");

        dto.Should().Be(new ConexaoIntegracaoDto("producao", "semTeste", Merchant, null, 0));
    }

    [Fact]
    public async Task Erros_levam_codigo_estavel_para_a_api_mapear()
    {
        var naoEncontrada = await ((Func<Task>)(() => Desconectar().ExecuteAsync(new(_empresa, "ifood")))).Should().ThrowAsync<UseCaseValidationException>();
        naoEncontrada.Which.Code.Should().Be(ConexaoIntegracaoEntrada.CodigoNaoEncontrada);

        var violacao = new InvalidOperationException("23505");
        _uow.CommitAsync().Returns<int>(_ => throw violacao);
        _uow.EhViolacaoDeUnicidade(violacao).Returns(true);
        var indisponivel = await ((Func<Task>)(() => Conectar().ExecuteAsync(new(_empresa, "ifood", Merchant)))).Should().ThrowAsync<UseCaseValidationException>();
        indisponivel.Which.Code.Should().Be(ConexaoIntegracaoEntrada.CodigoIndisponivel);
    }
}
