using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.UseCases.Atendimento.Assistente;
using EasyStock.Application.UseCases.Atendimento.Inbox;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;
using Microsoft.Extensions.Time.Testing;

namespace EasyStock.Application.Tests.UseCases.Atendimento.Assistente;

/// <summary>#3900: ver e descartar o rascunho da assistente. O envio usa o endpoint de mensagens que já existe.</summary>
public class RascunhoAssistenteUseCasesTests
{
    private static readonly DateTime Agora = new(2026, 12, 21, 13, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Empresa = Guid.NewGuid();
    private static readonly Guid Conversa = Guid.NewGuid();
    private static readonly DateTime InicioDoTurno = Agora.AddMinutes(-5);

    private readonly IConversaRepository _conversas = Substitute.For<IConversaRepository>();
    private readonly IEstadoAssistenteConversaRepository _estados = Substitute.For<IEstadoAssistenteConversaRepository>();
    private readonly IConfiguracaoAtendimentoRepository _config = Substitute.For<IConfiguracaoAtendimentoRepository>();
    private readonly IUnitOfWork _uow = Substitute.For<IUnitOfWork>();
    private readonly FakeTimeProvider _tempo = new(new DateTimeOffset(Agora));
    private readonly EstadoAssistenteConversa _estado = EstadoAssistenteConversa.Criar(Empresa, Conversa, InicioDoTurno.AddMinutes(-1));

    public RascunhoAssistenteUseCasesTests()
    {
        _conversas.ObterSituacaoAsync(Empresa, Conversa, Arg.Any<CancellationToken>()).Returns(SituacaoConversa.Assumida);
        _config.GetOrDefaultAsync(Empresa).Returns(ConfiguracaoAtendimento.CriarPadrao(Empresa));
        _estados.ObterAsync(Empresa, Conversa, Arg.Any<CancellationToken>()).Returns(_estado);
        _estado.GuardarRascunho("Oi! Temos lasanha.", InicioDoTurno);
    }

    private void UltimaMensagemDePessoaEm(DateTime? instante) =>
        _conversas.ObterInstanteDaUltimaMensagemDePessoaAsync(Empresa, Conversa, Arg.Any<CancellationToken>()).Returns(instante);

    private Task<RascunhoAssistenteResult> Obter() =>
        new ObterRascunhoAssistenteUseCase(_conversas, _estados, _config).ExecuteAsync(Empresa, Conversa);

    private Task Descartar(DateTime? em = null) =>
        new DescartarRascunhoAssistenteUseCase(_conversas, _estados, _uow, _tempo).ExecuteAsync(Empresa, Conversa, em);

    [Fact]
    public async Task Rascunho_posterior_a_ultima_mensagem_aparece_com_a_persona()
    {
        UltimaMensagemDePessoaEm(InicioDoTurno.AddSeconds(-30));

        var r = await Obter();

        r.Texto.Should().Be("Oi! Temos lasanha.");
        r.Em.Should().Be(InicioDoTurno);
        r.Persona.Should().Be("Baba");
    }

    [Fact]
    public async Task Rascunho_sem_nenhuma_mensagem_de_pessoa_aparece()
    {
        UltimaMensagemDePessoaEm(null);

        (await Obter()).Texto.Should().Be("Oi! Temos lasanha.");
    }

    [Fact]
    public async Task Equipe_respondeu_depois_do_inicio_do_turno_esconde_o_rascunho()
    {
        UltimaMensagemDePessoaEm(InicioDoTurno.AddSeconds(20));

        var r = await Obter();

        r.Texto.Should().BeNull();
        r.Em.Should().BeNull();
        r.Persona.Should().Be("Baba");
    }

    [Fact]
    public async Task Cliente_falou_de_novo_depois_do_rascunho_esconde()
    {
        UltimaMensagemDePessoaEm(Agora);

        (await Obter()).Texto.Should().BeNull();
    }

    [Fact]
    public async Task Mensagem_no_mesmo_instante_do_rascunho_esconde_porque_so_o_estritamente_posterior_vale()
    {
        UltimaMensagemDePessoaEm(InicioDoTurno);

        (await Obter()).Texto.Should().BeNull();
    }

    [Fact]
    public async Task Sem_estado_devolve_vazio_com_a_persona_configurada()
    {
        var config = ConfiguracaoAtendimento.CriarPadrao(Empresa);
        config.DefinirAssistente("Duda", config.HumanoDas, config.HumanoAte, Agora);
        _config.GetOrDefaultAsync(Empresa).Returns(config);
        _estados.ObterAsync(Empresa, Conversa, Arg.Any<CancellationToken>()).Returns((EstadoAssistenteConversa?)null);

        var r = await Obter();

        r.Should().Be(new RascunhoAssistenteResult(null, null, "Duda"));
    }

    [Fact]
    public async Task Estado_sem_rascunho_devolve_vazio_sem_consultar_mensagens()
    {
        _estado.DescartarRascunho(Agora);

        (await Obter()).Texto.Should().BeNull();
        await _conversas.DidNotReceiveWithAnyArgs().ObterInstanteDaUltimaMensagemDePessoaAsync(default, default, default);
    }

    [Fact]
    public async Task Conversa_inexistente_ou_de_outra_loja_lanca_nao_encontrada()
    {
        var outra = Guid.NewGuid();

        var obter = () => new ObterRascunhoAssistenteUseCase(_conversas, _estados, _config).ExecuteAsync(outra, Conversa);
        var descartar = () => new DescartarRascunhoAssistenteUseCase(_conversas, _estados, _uow, _tempo).ExecuteAsync(outra, Conversa);

        await obter.Should().ThrowAsync<ConversaNaoEncontradaException>();
        await descartar.Should().ThrowAsync<ConversaNaoEncontradaException>();
        await _estados.DidNotReceiveWithAnyArgs().ObterAsync(default, default, default);
        await _uow.DidNotReceive().CommitAsync();
    }

    [Fact]
    public async Task Descartar_limpa_o_rascunho_e_grava()
    {
        await Descartar();

        _estado.RascunhoTexto.Should().BeNull();
        _estado.RascunhoEm.Should().BeNull();
        _estado.AlteradoEm.Should().Be(Agora);
        await _uow.Received(1).CommitAsync();
    }

    [Fact]
    public async Task Descartar_duas_vezes_e_sem_estado_nao_falha_nem_grava_de_novo()
    {
        await Descartar();
        await Descartar();
        await _uow.Received(1).CommitAsync();

        _estados.ObterAsync(Empresa, Conversa, Arg.Any<CancellationToken>()).Returns((EstadoAssistenteConversa?)null);
        await Descartar();
        await _uow.Received(1).CommitAsync();
    }

    [Fact]
    public async Task Descartar_com_em_igual_ao_do_rascunho_descarta()
    {
        await Descartar(InicioDoTurno);

        _estado.RascunhoTexto.Should().BeNull();
        await _uow.Received(1).CommitAsync();
    }

    [Fact]
    public async Task Descartar_com_em_de_outro_rascunho_nao_descarta_nem_grava()
    {
        await Descartar(InicioDoTurno.AddSeconds(-30));

        _estado.RascunhoTexto.Should().Be("Oi! Temos lasanha.");
        _estado.RascunhoEm.Should().Be(InicioDoTurno);
        await _uow.DidNotReceive().CommitAsync();
    }

    [Fact]
    public async Task Descartar_com_em_diferente_por_menos_de_1ms_descarta()
    {
        await Descartar(InicioDoTurno.AddTicks(5000));

        _estado.RascunhoTexto.Should().BeNull();
        await _uow.Received(1).CommitAsync();
    }
}
