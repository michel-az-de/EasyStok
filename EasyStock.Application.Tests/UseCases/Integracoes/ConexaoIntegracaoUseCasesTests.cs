using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.UseCases.Integracoes;
using EasyStock.Domain.Integration;
using Microsoft.Extensions.Time.Testing;

namespace EasyStock.Application.Tests.UseCases.Integracoes;

/// <summary>F1.1 (#3857): conectar e desconectar a loja do iFood, com auditoria e sem revelar de quem é um merchant.</summary>
public class ConexaoIntegracaoUseCasesTests
{
    private const string Merchant = "6f1d1f0e-3c1b-4c55-9a7e-0b8f3f6a1111";
    private const string Outro = "7a2e2a1f-4d2c-4d66-8b8f-1c9a4a7b2222";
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
        var violacao = new InvalidOperationException("23505 ix_conexao_integracao_provedor_identificador_ativa (6f1d1f0e-3c1b-4c55-9a7e-0b8f3f6a1111)");
        FalharSoNoPrimeiroCommit(violacao);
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

        var modo = await Conectar().ExecuteAsync(new(_empresa, " iFood ", $" {Merchant.ToUpperInvariant()} "));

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
        var existente = ConexaoIntegracao.Criar(_empresa, "ifood", Outro, Agora);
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
    [InlineData("ifood", "merchant-da-loja-123")]
    [InlineData("ifood", "00000000-0000-0000-0000-000000000000")]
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
        _linhas.Should().OnlyContain(l => l.Detalhes != null && l.Detalhes.Contains(Merchant));
        await _uow.Received(2).CommitAsync();
    }

    [Fact]
    public async Task Falha_do_commit_da_acao_e_da_auditoria_sobe_sem_virar_409_nem_recusa()
    {
        var falha = new InvalidOperationException("banco fora");
        _uow.CommitAsync().Returns<int>(_ => throw falha);
        _uow.EhViolacaoDeUnicidade(falha).Returns(false);

        var act = () => Conectar().ExecuteAsync(new(_empresa, "ifood", Merchant));

        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Should().BeSameAs(falha);
        _uow.DidNotReceive().DescartarAlteracoesPendentes();
        _linhas.Should().NotContain(l => l.Acao == "integracao.vinculo_recusado");
        await _uow.Received(1).CommitAsync();
    }

    [Fact]
    public async Task Falha_no_commit_da_linha_de_recusa_sobe_e_nao_vira_409()
    {
        var violacao = new InvalidOperationException("23505");
        var falha = new InvalidOperationException("banco fora na recusa");
        var chamadas = 0;
        _uow.CommitAsync().Returns<int>(_ => ++chamadas == 1 ? throw violacao : throw falha);
        _uow.EhViolacaoDeUnicidade(violacao).Returns(true);
        _uow.EhViolacaoDeUnicidade(falha).Returns(false);

        var act = () => Conectar().ExecuteAsync(new(_empresa, "ifood", Merchant));

        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Should().BeSameAs(falha);
        chamadas.Should().Be(2);
    }

    [Fact]
    public async Task Corrida_da_propria_empresa_com_outro_identificador_responde_conexao_alterada_sem_recusa()
    {
        var violacao = new InvalidOperationException("23505 ix_conexao_integracao_empresa_provedor");
        FalharSoNoPrimeiroCommit(violacao);
        _uow.EhViolacaoDeUnicidade(violacao).Returns(true);
        var daOutraAba = ConexaoIntegracao.Criar(_empresa, "ifood", Merchant, Agora);
        _conexoes.ObterAsync(_empresa, "ifood", Arg.Any<CancellationToken>()).Returns((ConexaoIntegracao?)null, daOutraAba);

        var act = () => Conectar().ExecuteAsync(new(_empresa, "ifood", Outro));

        var erro = (await act.Should().ThrowAsync<UseCaseValidationException>()).Which;
        erro.Code.Should().Be(ConexaoIntegracaoEntrada.CodigoConexaoAlterada);
        erro.Message.Should().Be("A conexão desta loja mudou enquanto você salvava. Recarregue e tente de novo.");
        _linhas.Should().NotContain(l => l.Acao == "integracao.vinculo_recusado");
        await _uow.Received(1).CommitAsync();
    }

    [Fact]
    public async Task Violacao_no_update_de_conexao_existente_e_merchant_de_outra_loja_e_recusa_neutra()
    {
        var existente = ConexaoIntegracao.Criar(_empresa, "ifood", Outro, Agora);
        existente.Desconectar(false, Agora);
        _conexoes.ObterAsync(_empresa, "ifood", Arg.Any<CancellationToken>()).Returns(existente);
        var violacao = new InvalidOperationException("23505 ix_conexao_integracao_provedor_identificador_ativa");
        FalharSoNoPrimeiroCommit(violacao);
        _uow.EhViolacaoDeUnicidade(violacao).Returns(true);

        var act = () => Conectar().ExecuteAsync(new(_empresa, "ifood", Merchant));

        (await act.Should().ThrowAsync<UseCaseValidationException>()).Which.Code.Should().Be(ConexaoIntegracaoEntrada.CodigoIndisponivel);
        _linhas.Last().Acao.Should().Be("integracao.vinculo_recusado");
    }

    [Fact]
    public async Task Desconectar_audita_o_modo_resultante()
    {
        var c = Existente();
        _conexoes.ExistePedidoAbertoDoCanalAsync(_empresa, "ifood", Arg.Any<CancellationToken>()).Returns(true, false);

        await Desconectar().ExecuteAsync(new(_empresa, "ifood"));
        await Desconectar().ExecuteAsync(new(_empresa, "ifood"));

        _linhas.Select(l => l.Detalhes).Should().SatisfyRespectively(
            d => d.Should().Contain("modo=somenteConsulta"),
            d => d.Should().Contain("modo=desconectado"));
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
        FalharSoNoPrimeiroCommit(violacao);
        _uow.EhViolacaoDeUnicidade(violacao).Returns(true);
        var indisponivel = await ((Func<Task>)(() => Conectar().ExecuteAsync(new(_empresa, "ifood", Merchant)))).Should().ThrowAsync<UseCaseValidationException>();
        indisponivel.Which.Code.Should().Be(ConexaoIntegracaoEntrada.CodigoIndisponivel);
    }

    private void FalharSoNoPrimeiroCommit(Exception erro)
    {
        var chamadas = 0;
        _uow.CommitAsync().Returns<int>(_ => ++chamadas == 1 ? throw erro : 1);
    }

    private ConexaoIntegracao Existente(string identificador = Merchant)
    {
        var c = ConexaoIntegracao.Criar(_empresa, "ifood", identificador, Agora);
        _conexoes.ObterAsync(_empresa, "ifood", Arg.Any<CancellationToken>()).Returns(c);
        return c;
    }

    [Fact]
    public async Task Maiusculas_e_minusculas_gravam_o_mesmo_identificador()
    {
        var gravadas = new List<ConexaoIntegracao>();
        await _conexoes.AdicionarAsync(Arg.Do<ConexaoIntegracao>(gravadas.Add), Arg.Any<CancellationToken>());

        await Conectar().ExecuteAsync(new(_empresa, "ifood", Merchant.ToUpperInvariant()));
        await Conectar().ExecuteAsync(new(_empresa, "ifood", Merchant));

        gravadas.Select(c => c.IdentificadorExterno).Should().OnlyContain(i => i == Merchant);
    }

    [Fact]
    public async Task Desconectar_ja_desconectada_nao_grava_auditoria_e_responde_como_sucesso()
    {
        var c = Existente();
        c.Desconectar(false, Agora);

        var modo = await Desconectar().ExecuteAsync(new(_empresa, "ifood"));

        modo.Should().Be(ModoConexaoIntegracao.Desconectado);
        _linhas.Should().BeEmpty();
        await _uow.DidNotReceive().CommitAsync();
    }

    [Fact]
    public async Task Desconectar_em_somente_consulta_com_pedido_aberto_nao_audita_de_novo()
    {
        var c = Existente();
        c.Desconectar(true, Agora);
        _conexoes.ExistePedidoAbertoDoCanalAsync(_empresa, "ifood", Arg.Any<CancellationToken>()).Returns(true);

        var modo = await Desconectar().ExecuteAsync(new(_empresa, "ifood"));

        modo.Should().Be(ModoConexaoIntegracao.SomenteConsulta);
        _linhas.Should().BeEmpty();
    }

    [Fact]
    public async Task Desconectar_em_somente_consulta_sem_pedido_aberto_conclui_com_auditoria()
    {
        var c = Existente();
        c.Desconectar(true, Agora);

        var modo = await Desconectar().ExecuteAsync(new(_empresa, "ifood"));

        modo.Should().Be(ModoConexaoIntegracao.Desconectado);
        _linhas.Should().ContainSingle().Which.Acao.Should().Be("integracao.desconectada");
    }

    [Fact]
    public async Task Trocar_de_loja_com_pedido_aberto_e_recusado()
    {
        var c = Existente();
        _conexoes.ExistePedidoAbertoDoCanalAsync(_empresa, "ifood", Arg.Any<CancellationToken>()).Returns(true);

        var act = () => Conectar().ExecuteAsync(new(_empresa, "ifood", Outro));

        var erro = (await act.Should().ThrowAsync<UseCaseValidationException>()).Which;
        erro.Code.Should().Be(ConexaoIntegracaoEntrada.CodigoPedidoAberto);
        erro.Message.Should().Be("Feche os pedidos abertos do iFood antes de trocar a loja.");
        c.IdentificadorExterno.Should().Be(Merchant);
        await _uow.DidNotReceive().CommitAsync();
    }

    [Fact]
    public async Task Trocar_de_loja_sem_pedido_aberto_audita_o_anterior_e_o_novo()
    {
        var c = Existente();

        await Conectar().ExecuteAsync(new(_empresa, "ifood", Outro));

        c.IdentificadorExterno.Should().Be(Outro);
        var linha = _linhas.Should().ContainSingle().Which;
        linha.Detalhes.Should().Contain($"identificador_anterior={Merchant}").And.Contain($"identificador={Outro}");
    }

    [Fact]
    public async Task Conectar_o_mesmo_identificador_em_producao_e_idempotente_mesmo_com_pedido_aberto()
    {
        Existente();
        _conexoes.ExistePedidoAbertoDoCanalAsync(_empresa, "ifood", Arg.Any<CancellationToken>()).Returns(true);

        var modo = await Conectar().ExecuteAsync(new(_empresa, "ifood", Merchant));

        modo.Should().Be(ModoConexaoIntegracao.Producao);
        _linhas.Should().BeEmpty();
        await _uow.DidNotReceive().CommitAsync();
    }

    [Fact]
    public async Task Conectar_e_desconectar_auditam_o_identificador()
    {
        Existente();
        await Desconectar().ExecuteAsync(new(_empresa, "ifood"));

        _linhas.Should().ContainSingle().Which.Detalhes.Should().Contain($"identificador={Merchant}");
    }

    [Fact]
    public async Task Duplo_clique_no_primeiro_conectar_responde_como_sucesso()
    {
        var violacao = new InvalidOperationException("23505 ix_conexao_integracao_empresa_provedor");
        FalharSoNoPrimeiroCommit(violacao);
        _uow.EhViolacaoDeUnicidade(violacao).Returns(true);
        var ja = ConexaoIntegracao.Criar(_empresa, "ifood", Merchant, Agora);
        _conexoes.ObterAsync(_empresa, "ifood", Arg.Any<CancellationToken>()).Returns((ConexaoIntegracao?)null, ja);

        var modo = await Conectar().ExecuteAsync(new(_empresa, "ifood", Merchant));

        modo.Should().Be(ModoConexaoIntegracao.Producao);
        _uow.Received(1).DescartarAlteracoesPendentes();
    }

    [Fact]
    public async Task Merchant_alheio_audita_o_vinculo_recusado_na_empresa_que_tentou()
    {
        var violacao = new InvalidOperationException("23505");
        var chamadas = 0;
        _uow.CommitAsync().Returns<int>(_ => ++chamadas == 1 ? throw violacao : 1);
        _uow.EhViolacaoDeUnicidade(violacao).Returns(true);
        _conexoes.ObterAsync(_empresa, "ifood", Arg.Any<CancellationToken>()).Returns((ConexaoIntegracao?)null);

        var act = () => Conectar().ExecuteAsync(new(_empresa, "ifood", Merchant));

        (await act.Should().ThrowAsync<UseCaseValidationException>()).Which.Code.Should().Be(ConexaoIntegracaoEntrada.CodigoIndisponivel);
        var recusa = _linhas.Last();
        recusa.Acao.Should().Be("integracao.vinculo_recusado");
        recusa.EmpresaId.Should().Be(_empresa);
        recusa.Sucesso.Should().BeFalse();
        recusa.Detalhes.Should().Contain("provedor=ifood").And.Contain($"identificador={Merchant}");
        chamadas.Should().Be(2);
    }

    // ---- #3876: PUT e DELETE em corrida (token xmin) ----

    private const string MensagemAlterada = "A conexão desta loja mudou enquanto você salvava. Recarregue e tente de novo.";

    private ConexaoIntegracao Relida(string identificador, bool desconectada = false)
    {
        var r = ConexaoIntegracao.Criar(_empresa, "ifood", identificador, Agora);
        if (desconectada) r.Desconectar(false, Agora);
        return r;
    }

    [Fact]
    public async Task Desconectar_perde_para_a_troca_de_loja_e_responde_conexao_alterada()
    {
        var c = Existente();
        var conflito = new InvalidOperationException("conflito xmin");
        FalharSoNoPrimeiroCommit(conflito);
        _uow.EhConflitoDeConcorrencia(conflito).Returns(true);
        _conexoes.ObterAsync(_empresa, "ifood", Arg.Any<CancellationToken>()).Returns(c, Relida(Outro));

        var act = () => Desconectar().ExecuteAsync(new(_empresa, "ifood"));

        var erro = (await act.Should().ThrowAsync<UseCaseValidationException>()).Which;
        erro.Code.Should().Be(ConexaoIntegracaoEntrada.CodigoConexaoAlterada);
        erro.Message.Should().Be(MensagemAlterada);
        Received.InOrder(() =>
        {
            _conexoes.ObterAsync(_empresa, "ifood", Arg.Any<CancellationToken>());
            _uow.DescartarAlteracoesPendentes();
            _conexoes.ObterAsync(_empresa, "ifood", Arg.Any<CancellationToken>());
        });
    }

    [Fact]
    public async Task Desconectar_duplo_com_a_relida_igual_a_desejada_responde_sucesso_sem_nova_auditoria()
    {
        var c = Existente();
        var conflito = new InvalidOperationException("conflito xmin");
        FalharSoNoPrimeiroCommit(conflito);
        _uow.EhConflitoDeConcorrencia(conflito).Returns(true);
        _conexoes.ObterAsync(_empresa, "ifood", Arg.Any<CancellationToken>()).Returns(c, Relida(Merchant, desconectada: true));

        var modo = await Desconectar().ExecuteAsync(new(_empresa, "ifood"));

        modo.Should().Be(ModoConexaoIntegracao.Desconectado);
        _linhas.Should().ContainSingle();
        _uow.Received(1).DescartarAlteracoesPendentes();
    }

    [Fact]
    public async Task Conectar_trocando_a_loja_perde_para_o_desconectar_e_responde_conexao_alterada()
    {
        var c = Existente();
        var conflito = new InvalidOperationException("conflito xmin");
        FalharSoNoPrimeiroCommit(conflito);
        _uow.EhConflitoDeConcorrencia(conflito).Returns(true);
        _conexoes.ObterAsync(_empresa, "ifood", Arg.Any<CancellationToken>()).Returns(c, Relida(Merchant, desconectada: true));

        var act = () => Conectar().ExecuteAsync(new(_empresa, "ifood", Outro));

        var erro = (await act.Should().ThrowAsync<UseCaseValidationException>()).Which;
        erro.Code.Should().Be(ConexaoIntegracaoEntrada.CodigoConexaoAlterada);
        erro.Message.Should().Be(MensagemAlterada);
        Received.InOrder(() =>
        {
            _conexoes.ObterAsync(_empresa, "ifood", Arg.Any<CancellationToken>());
            _uow.DescartarAlteracoesPendentes();
            _conexoes.ObterAsync(_empresa, "ifood", Arg.Any<CancellationToken>());
        });
    }

    [Fact]
    public async Task Conectar_duplo_com_o_mesmo_merchant_responde_sucesso()
    {
        var c = Existente(Outro);
        var conflito = new InvalidOperationException("conflito xmin");
        FalharSoNoPrimeiroCommit(conflito);
        _uow.EhConflitoDeConcorrencia(conflito).Returns(true);
        _conexoes.ObterAsync(_empresa, "ifood", Arg.Any<CancellationToken>()).Returns(c, Relida(Merchant));

        var modo = await Conectar().ExecuteAsync(new(_empresa, "ifood", Merchant));

        modo.Should().Be(ModoConexaoIntegracao.Producao);
        _linhas.Should().ContainSingle();
        _uow.Received(1).DescartarAlteracoesPendentes();
    }

    [Fact]
    public async Task Corrida_em_que_o_modo_coincide_e_o_identificador_nao_responde_conexao_alterada()
    {
        var c = Existente(Outro);
        var terceiro = "8b3f3b2a-5e3d-4e77-9c9a-2d0b5b8c3333";
        var conflito = new InvalidOperationException("conflito xmin");
        FalharSoNoPrimeiroCommit(conflito);
        _uow.EhConflitoDeConcorrencia(conflito).Returns(true);
        _conexoes.ObterAsync(_empresa, "ifood", Arg.Any<CancellationToken>()).Returns(c, Relida(terceiro));

        var act = () => Conectar().ExecuteAsync(new(_empresa, "ifood", Merchant));

        (await act.Should().ThrowAsync<UseCaseValidationException>()).Which.Code.Should().Be(ConexaoIntegracaoEntrada.CodigoConexaoAlterada);
    }

    [Fact]
    public async Task Corrida_em_que_o_identificador_coincide_e_o_modo_nao_responde_conexao_alterada()
    {
        var c = Existente();
        var conflito = new InvalidOperationException("conflito xmin");
        FalharSoNoPrimeiroCommit(conflito);
        _uow.EhConflitoDeConcorrencia(conflito).Returns(true);
        // O mesmo merchant, mas ainda em produção: a desconexão pedida não aconteceu.
        _conexoes.ObterAsync(_empresa, "ifood", Arg.Any<CancellationToken>()).Returns(c, Relida(Merchant));

        var act = () => Desconectar().ExecuteAsync(new(_empresa, "ifood"));

        (await act.Should().ThrowAsync<UseCaseValidationException>()).Which.Code.Should().Be(ConexaoIntegracaoEntrada.CodigoConexaoAlterada);
    }
}
