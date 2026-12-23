using EasyStock.Application.Ports.Output;
using EasyStock.Application.Ports.Output.Integration.Conexao;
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
    private readonly ILojasDoMarketplace _lojas = Substitute.For<ILojasDoMarketplace>();
    private readonly IAuditLogRepository _auditoria = Substitute.For<IAuditLogRepository>();
    private readonly ICurrentUserAccessor _usuario = Substitute.For<ICurrentUserAccessor>();
    private readonly IUnitOfWork _uow = Substitute.For<IUnitOfWork>();
    private readonly FakeTimeProvider _relogio = new(new DateTimeOffset(2026, 12, 16, 12, 0, 0, TimeSpan.Zero));
    private readonly List<AuditLog> _linhas = [];

    public ConexaoIntegracaoUseCasesTests()
    {
        _usuario.UsuarioId.Returns(_usuarioId);
        _auditoria.AddAsync(Arg.Do<AuditLog>(_linhas.Add)).Returns(Task.CompletedTask);
        Autorizadas(null);
        // O Desconectar roda na transação que trava a linha (V-1): o fake executa a ação como o banco faria.
        _uow.ExecuteInTransactionSemRetryAsync(Arg.Any<Func<CancellationToken, Task<ConexaoIntegracaoDto>>>(), Arg.Any<CancellationToken>())
            .Returns(ci => ci.Arg<Func<CancellationToken, Task<ConexaoIntegracaoDto>>>()(ci.Arg<CancellationToken>()));
    }

    /// <summary>Nulo = sem como conferir (cliente desligado), o padrão dos testes que não tratam da conferência.</summary>
    private void Autorizadas(params string[]? ids) =>
        _lojas.ListarAsync("ifood", Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<LojaDoMarketplace>?>(
            ids?.Select(i => new LojaDoMarketplace(i, null)).ToList()));

    private DateTime Agora => _relogio.GetUtcNow().UtcDateTime;
    private ConectarConexaoIntegracaoUseCase Conectar() => new(_conexoes, _lojas, _auditoria, _usuario, _uow, _relogio);
    private DesconectarConexaoIntegracaoUseCase Desconectar() => new(_conexoes, _auditoria, _usuario, _uow, _relogio);

    [Fact]
    public async Task Merchant_ja_vinculado_a_outra_empresa_e_recusado()
    {
        var violacao = new InvalidOperationException("23505 ix_conexao_integracao_provedor_identificador_ativa (6f1d1f0e-3c1b-4c55-9a7e-0b8f3f6a1111)");
        FalharSoNoPrimeiroCommit(violacao);
        _uow.EhViolacaoDeUnicidade(violacao, ConexaoIntegracao.IndiceIdentificadorAtivo).Returns(true);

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

        var dto = await Conectar().ExecuteAsync(new(_empresa, " iFood ", $" {Merchant.ToUpperInvariant()} "));

        dto.Modo.Should().Be("producao");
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
    public async Task Desconectar_trava_a_linha_antes_de_olhar_pedido_aberto_dentro_da_transacao()
    {
        var existente = ConexaoIntegracao.Criar(_empresa, "ifood", Merchant, Agora);
        _conexoes.ObterAsync(_empresa, "ifood", Arg.Any<CancellationToken>()).Returns(existente);

        await Desconectar().ExecuteAsync(new(_empresa, "ifood"));

        await _uow.Received(1).ExecuteInTransactionSemRetryAsync(Arg.Any<Func<CancellationToken, Task<ConexaoIntegracaoDto>>>(), Arg.Any<CancellationToken>());
        Received.InOrder(() =>
        {
            _conexoes.TravarAsync(existente, Arg.Any<CancellationToken>());
            _conexoes.ExistePedidoAbertoDoCanalAsync(_empresa, "ifood", Arg.Any<CancellationToken>());
        });
    }

    [Fact]
    public async Task Violacao_do_indice_da_empresa_com_linha_existente_sobe_sem_virar_recusa()
    {
        var violacao = new InvalidOperationException("23505 ix_conexao_integracao_empresa_provedor");
        FalharSoNoPrimeiroCommit(violacao);
        _uow.EhViolacaoDeUnicidade(violacao, ConexaoIntegracao.IndiceEmpresaProvedor).Returns(true);
        var existente = Existente();
        _conexoes.ObterAsync(_empresa, "ifood", Arg.Any<CancellationToken>()).Returns(existente);

        var act = () => Conectar().ExecuteAsync(new(_empresa, "ifood", Outro));

        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Should().BeSameAs(violacao);
        _linhas.Should().NotContain(l => l.Acao == "integracao.vinculo_recusado");
    }

    [Fact]
    public async Task Desconectar_com_pedido_aberto_vira_somente_consulta()
    {
        var existente = ConexaoIntegracao.Criar(_empresa, "ifood", Merchant, Agora);
        _conexoes.ObterAsync(_empresa, "ifood", Arg.Any<CancellationToken>()).Returns(existente);
        _conexoes.ExistePedidoAbertoDoCanalAsync(_empresa, "ifood", Arg.Any<CancellationToken>()).Returns(true);

        var dto = await Desconectar().ExecuteAsync(new(_empresa, "ifood"));

        dto.Modo.Should().Be("somenteConsulta");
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
        _uow.EhViolacaoDeUnicidade(falha, ConexaoIntegracao.IndiceIdentificadorAtivo).Returns(false);

        var act = () => Conectar().ExecuteAsync(new(_empresa, "ifood", Merchant));

        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Should().BeSameAs(falha);
        _uow.Received().EhViolacaoDeUnicidade(falha, ConexaoIntegracao.IndiceIdentificadorAtivo); // so a constraint do merchant vira recusa (B-4)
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
        _uow.EhViolacaoDeUnicidade(violacao, ConexaoIntegracao.IndiceIdentificadorAtivo).Returns(true);
        _uow.EhViolacaoDeUnicidade(falha, ConexaoIntegracao.IndiceIdentificadorAtivo).Returns(false);

        var act = () => Conectar().ExecuteAsync(new(_empresa, "ifood", Merchant));

        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Should().BeSameAs(falha);
        chamadas.Should().Be(2);
    }

    [Fact]
    public async Task Corrida_da_propria_empresa_com_outro_identificador_responde_conexao_alterada_sem_recusa()
    {
        var violacao = new InvalidOperationException("23505 ix_conexao_integracao_empresa_provedor");
        FalharSoNoPrimeiroCommit(violacao);
        _uow.EhViolacaoDeUnicidade(violacao, ConexaoIntegracao.IndiceEmpresaProvedor).Returns(true);
        var daOutraAba = ConexaoIntegracao.Criar(_empresa, "ifood", Merchant, Agora);
        _conexoes.ObterAsync(_empresa, "ifood", Arg.Any<CancellationToken>()).Returns((ConexaoIntegracao?)null, daOutraAba);

        var act = () => Conectar().ExecuteAsync(new(_empresa, "ifood", Outro));

        var erro = (await act.Should().ThrowAsync<UseCaseValidationException>()).Which;
        erro.Code.Should().Be(ConexaoIntegracaoErros.ConexaoAlterada);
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
        _uow.EhViolacaoDeUnicidade(violacao, ConexaoIntegracao.IndiceIdentificadorAtivo).Returns(true);

        var act = () => Conectar().ExecuteAsync(new(_empresa, "ifood", Merchant));

        (await act.Should().ThrowAsync<UseCaseValidationException>()).Which.Code.Should().Be(ConexaoIntegracaoErros.Indisponivel);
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
        naoEncontrada.Which.Code.Should().Be(ConexaoIntegracaoErros.NaoEncontrada);

        var violacao = new InvalidOperationException("23505");
        FalharSoNoPrimeiroCommit(violacao);
        _uow.EhViolacaoDeUnicidade(violacao, ConexaoIntegracao.IndiceIdentificadorAtivo).Returns(true);
        var indisponivel = await ((Func<Task>)(() => Conectar().ExecuteAsync(new(_empresa, "ifood", Merchant)))).Should().ThrowAsync<UseCaseValidationException>();
        indisponivel.Which.Code.Should().Be(ConexaoIntegracaoErros.Indisponivel);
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

        var dto = await Desconectar().ExecuteAsync(new(_empresa, "ifood"));

        dto.Modo.Should().Be("desconectado");
        _linhas.Should().BeEmpty();
        await _uow.DidNotReceive().CommitAsync();
    }

    [Fact]
    public async Task Desconectar_em_somente_consulta_com_pedido_aberto_nao_audita_de_novo()
    {
        var c = Existente();
        c.Desconectar(true, Agora);
        _conexoes.ExistePedidoAbertoDoCanalAsync(_empresa, "ifood", Arg.Any<CancellationToken>()).Returns(true);

        var dto = await Desconectar().ExecuteAsync(new(_empresa, "ifood"));

        dto.Modo.Should().Be("somenteConsulta");
        _linhas.Should().BeEmpty();
    }

    [Fact]
    public async Task Desconectar_em_somente_consulta_sem_pedido_aberto_conclui_com_auditoria()
    {
        var c = Existente();
        c.Desconectar(true, Agora);

        var dto = await Desconectar().ExecuteAsync(new(_empresa, "ifood"));

        dto.Modo.Should().Be("desconectado");
        _linhas.Should().ContainSingle().Which.Acao.Should().Be("integracao.desconectada");
    }

    [Fact]
    public async Task Trocar_de_loja_com_pedido_aberto_e_recusado()
    {
        var c = Existente();
        _conexoes.ExistePedidoAbertoDoCanalAsync(_empresa, "ifood", Arg.Any<CancellationToken>()).Returns(true);

        var act = () => Conectar().ExecuteAsync(new(_empresa, "ifood", Outro));

        var erro = (await act.Should().ThrowAsync<UseCaseValidationException>()).Which;
        erro.Code.Should().Be(ConexaoIntegracaoErros.PedidoAberto);
        erro.Message.Should().Be("Feche os pedidos abertos desta integração antes de trocar a loja.");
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

        var dto = await Conectar().ExecuteAsync(new(_empresa, "ifood", Merchant));

        dto.Modo.Should().Be("producao");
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
        _uow.EhViolacaoDeUnicidade(violacao, ConexaoIntegracao.IndiceEmpresaProvedor).Returns(true);
        var ja = ConexaoIntegracao.Criar(_empresa, "ifood", Merchant, Agora);
        _conexoes.ObterAsync(_empresa, "ifood", Arg.Any<CancellationToken>()).Returns((ConexaoIntegracao?)null, ja);

        var dto = await Conectar().ExecuteAsync(new(_empresa, "ifood", Merchant));

        dto.Modo.Should().Be("producao");
        _uow.Received(1).DescartarAlteracoesPendentes();
    }

    [Fact]
    public async Task Merchant_alheio_audita_o_vinculo_recusado_na_empresa_que_tentou()
    {
        var violacao = new InvalidOperationException("23505");
        var chamadas = 0;
        _uow.CommitAsync().Returns<int>(_ => ++chamadas == 1 ? throw violacao : 1);
        _uow.EhViolacaoDeUnicidade(violacao, ConexaoIntegracao.IndiceIdentificadorAtivo).Returns(true);
        _conexoes.ObterAsync(_empresa, "ifood", Arg.Any<CancellationToken>()).Returns((ConexaoIntegracao?)null);

        var act = () => Conectar().ExecuteAsync(new(_empresa, "ifood", Merchant));

        (await act.Should().ThrowAsync<UseCaseValidationException>()).Which.Code.Should().Be(ConexaoIntegracaoErros.Indisponivel);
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
        erro.Code.Should().Be(ConexaoIntegracaoErros.ConexaoAlterada);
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

        var dto = await Desconectar().ExecuteAsync(new(_empresa, "ifood"));

        dto.Modo.Should().Be("desconectado");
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
        erro.Code.Should().Be(ConexaoIntegracaoErros.ConexaoAlterada);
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

        var dto = await Conectar().ExecuteAsync(new(_empresa, "ifood", Merchant));

        dto.Modo.Should().Be("producao");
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

        (await act.Should().ThrowAsync<UseCaseValidationException>()).Which.Code.Should().Be(ConexaoIntegracaoErros.ConexaoAlterada);
    }

    [Fact]
    public async Task Desconectar_com_escrita_de_saude_concorrente_conclui()
    {
        var c = Existente();
        var conflito = new InvalidOperationException("conflito xmin");
        FalharSoNoPrimeiroCommit(conflito);
        _uow.EhConflitoDeConcorrencia(conflito).Returns(true);
        // O Worker gravou só a saúde: modo e merchant seguem os mesmos, então a desconexão é reaplicada.
        var relida = Relida(Merchant);
        relida.RegistrarTeste(false, Agora);
        _conexoes.ObterAsync(_empresa, "ifood", Arg.Any<CancellationToken>()).Returns(c, relida);

        var dto = await Desconectar().ExecuteAsync(new(_empresa, "ifood"));

        dto.Modo.Should().Be("desconectado");
        relida.Modo.Should().Be(ModoConexaoIntegracao.Desconectado);
        // A primeira auditoria foi descartada com o resto pendente (o mock não modela o descarte): a segunda é a que vale.
        _linhas.Last().Acao.Should().Be("integracao.desconectada");
        _uow.Received(1).DescartarAlteracoesPendentes();
        await _uow.Received(2).CommitAsync();
    }

    [Fact]
    public async Task Desconectar_com_conflito_repetido_depois_da_reaplicacao_responde_conexao_alterada()
    {
        var c = Existente();
        var conflito = new InvalidOperationException("conflito xmin");
        _uow.CommitAsync().Returns<int>(_ => throw conflito);
        _uow.EhConflitoDeConcorrencia(conflito).Returns(true);
        _conexoes.ObterAsync(_empresa, "ifood", Arg.Any<CancellationToken>()).Returns(c, Relida(Merchant));

        var act = () => Desconectar().ExecuteAsync(new(_empresa, "ifood"));

        (await act.Should().ThrowAsync<UseCaseValidationException>()).Which.Code.Should().Be(ConexaoIntegracaoErros.ConexaoAlterada);
    }

    // ---- B-2: conferência do merchant no provedor ----

    [Fact]
    public async Task Merchant_nao_autorizado_e_recusado()
    {
        Autorizadas(Outro);

        var act = () => Conectar().ExecuteAsync(new(_empresa, "ifood", Merchant));

        (await act.Should().ThrowAsync<UseCaseValidationException>()).Which.Code.Should().Be(ConexaoIntegracaoErros.MerchantNaoAutorizado);
        await _conexoes.DidNotReceive().AdicionarAsync(Arg.Any<ConexaoIntegracao>(), Arg.Any<CancellationToken>());
        _linhas.Should().ContainSingle().Which.Acao.Should().Be("integracao.vinculo_recusado");
        _linhas[0].Sucesso.Should().BeFalse();
    }

    [Fact]
    public async Task Merchant_autorizado_nasce_verificado_e_saudavel()
    {
        Autorizadas(Merchant.ToUpperInvariant());
        ConexaoIntegracao? gravada = null;
        await _conexoes.AdicionarAsync(Arg.Do<ConexaoIntegracao>(c => gravada = c), Arg.Any<CancellationToken>());

        var dto = await Conectar().ExecuteAsync(new(_empresa, "ifood", Merchant));

        dto.Saude.Should().Be("saudavel");
        gravada!.VerificadaEm.Should().Be(Agora);
        gravada.EntraNoPolling.Should().BeTrue();
    }

    [Fact]
    public async Task Cliente_desligado_grava_sem_teste_fora_do_indice_e_sem_erro()
    {
        Autorizadas(null);
        ConexaoIntegracao? gravada = null;
        await _conexoes.AdicionarAsync(Arg.Do<ConexaoIntegracao>(c => gravada = c), Arg.Any<CancellationToken>());

        var dto = await Conectar().ExecuteAsync(new(_empresa, "ifood", Merchant));

        dto.Saude.Should().Be("semTeste");
        gravada!.VerificadaEm.Should().BeNull();
        await _uow.Received(1).CommitAsync();
    }

    [Fact]
    public async Task Conferencia_fora_do_ar_recusa_sem_gravar()
    {
        _lojas.ListarAsync("ifood", Arg.Any<CancellationToken>()).Returns<IReadOnlyList<LojaDoMarketplace>?>(_ => throw new LojasIndisponiveisException("fora"));

        var act = () => Conectar().ExecuteAsync(new(_empresa, "ifood", Merchant));

        (await act.Should().ThrowAsync<UseCaseValidationException>()).Which.Code.Should().Be(ConexaoIntegracaoErros.ConferenciaIndisponivel);
        await _conexoes.DidNotReceive().AdicionarAsync(Arg.Any<ConexaoIntegracao>(), Arg.Any<CancellationToken>());
        await _uow.DidNotReceive().CommitAsync();
    }

    [Fact]
    public async Task Religar_a_mesma_loja_em_somente_consulta_nao_confere_de_novo_e_mantem_a_saude()
    {
        var c = Existente();
        c.RegistrarTeste(true, Agora);
        c.Desconectar(true, Agora);
        Autorizadas(Outro);

        var dto = await Conectar().ExecuteAsync(new(_empresa, "ifood", Merchant));

        dto.Modo.Should().Be("producao");
        dto.Saude.Should().Be("saudavel");
        await _lojas.DidNotReceive().ListarAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    // ---- B-1: testar a conexão ----

    private TestarConexaoIntegracaoUseCase Testar() => new(_conexoes, _lojas, _auditoria, _usuario, _uow, _relogio);

    [Fact]
    public async Task Testar_com_o_merchant_autorizado_marca_saudavel_e_audita()
    {
        var c = Existente();
        Autorizadas(Merchant);

        var dto = await Testar().ExecuteAsync(new(_empresa, "ifood"));

        dto.Saude.Should().Be("saudavel");
        c.VerificadaEm.Should().Be(Agora);
        _linhas.Should().ContainSingle().Which.Acao.Should().Be("integracao.testada");
    }

    [Fact]
    public async Task Merchant_com_dono_falhando_continua_preso()
    {
        var c = Existente();
        c.RegistrarTeste(true, Agora);
        Autorizadas(Outro);

        var dto = await Testar().ExecuteAsync(new(_empresa, "ifood"));

        dto.Saude.Should().Be("falhando");
        dto.FalhasSeguidas.Should().Be(1);
        c.VerificadaEm.Should().NotBeNull("a verificação que prende o merchant no índice não depende da saúde atual");
    }

    [Fact]
    public async Task Testar_sem_como_conferir_ou_sem_conexao_nao_grava()
    {
        var semConexao = await ((Func<Task>)(() => Testar().ExecuteAsync(new(_empresa, "ifood")))).Should().ThrowAsync<UseCaseValidationException>();
        semConexao.Which.Code.Should().Be(ConexaoIntegracaoErros.NaoEncontrada);

        Existente();
        Autorizadas(null);
        var desligado = await ((Func<Task>)(() => Testar().ExecuteAsync(new(_empresa, "ifood")))).Should().ThrowAsync<UseCaseValidationException>();
        desligado.Which.Code.Should().Be(ConexaoIntegracaoErros.ConferenciaIndisponivel);
        await _uow.DidNotReceive().CommitAsync();
    }

    [Fact]
    public async Task Testar_que_verifica_merchant_ja_dono_de_outra_empresa_e_recusa_neutra()
    {
        Existente();
        Autorizadas(Merchant);
        var violacao = new InvalidOperationException("23505");
        FalharSoNoPrimeiroCommit(violacao);
        _uow.EhViolacaoDeUnicidade(violacao, ConexaoIntegracao.IndiceIdentificadorAtivo).Returns(true);

        var act = () => Testar().ExecuteAsync(new(_empresa, "ifood"));

        (await act.Should().ThrowAsync<UseCaseValidationException>()).Which.Code.Should().Be(ConexaoIntegracaoErros.Indisponivel);
        _linhas.Last().Acao.Should().Be("integracao.vinculo_recusado");
    }

    [Fact]
    public async Task Testar_com_escrita_de_saude_concorrente_reaplica_o_teste()
    {
        var c = Existente();
        Autorizadas(Merchant);
        var conflito = new InvalidOperationException("conflito xmin");
        FalharSoNoPrimeiroCommit(conflito);
        _uow.EhConflitoDeConcorrencia(conflito).Returns(true);
        var relida = Relida(Merchant);
        _conexoes.ObterAsync(_empresa, "ifood", Arg.Any<CancellationToken>()).Returns(c, relida);

        var dto = await Testar().ExecuteAsync(new(_empresa, "ifood"));

        dto.Saude.Should().Be("saudavel");
        relida.Saude.Should().Be(SaudeConexaoIntegracao.Saudavel);
    }
}
