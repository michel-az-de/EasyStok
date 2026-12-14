using EasyStock.Application.Ports.Output.Atendimento;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Application.UseCases.Atendimento.Inbox;

namespace EasyStock.Application.UseCases.Atendimento;

public sealed record ConfiguracaoAtendimentoResult(
    Guid EmpresaId,
    string MensagemForaArea,
    int RespiroMinutos,
    int TempoPreparoPadraoMinutos,
    DateTime? WebhookVerificadoEm,
    DateTime? UltimaMensagemRecebidaEm,
    string? ModeloRetomadaNome = null,
    string ModeloRetomadaIdioma = ConfiguracaoAtendimento.IdiomaModeloPadrao,
    int SlaRespostaMinutos = ConfiguracaoAtendimento.SlaRespostaPadraoMinutos,
    string? FraseFechoCanhoto = null);

public sealed record ObterConfiguracaoAtendimentoQuery(Guid EmpresaId);

public sealed class ObterConfiguracaoAtendimentoUseCase(IConfiguracaoAtendimentoRepository repository)
{
    public async Task<ConfiguracaoAtendimentoResult> ExecuteAsync(ObterConfiguracaoAtendimentoQuery query)
    {
        var config = await repository.GetOrDefaultAsync(query.EmpresaId);
        ValidarEmpresa(config, query.EmpresaId);
        return ToResult(config);
    }

    internal static void ValidarEmpresa(ConfiguracaoAtendimento? config, Guid empresaId)
    {
        if (empresaId == Guid.Empty || config is not null && config.EmpresaId != empresaId)
            throw new UseCaseValidationException("Configuração de atendimento inválida para a empresa.");
    }

    internal static ConfiguracaoAtendimentoResult ToResult(ConfiguracaoAtendimento c) => new(
        c.EmpresaId, c.MensagemForaArea, c.RespiroMinutos, c.TempoPreparoPadraoMinutos,
        c.WebhookVerificadoEm, c.UltimaMensagemRecebidaEm, c.ModeloRetomadaNome, c.ModeloRetomadaIdioma,
        c.SlaRespostaMinutos, c.FraseFechoCanhoto);
}

public sealed record AtualizarConfiguracaoAtendimentoCommand(
    Guid EmpresaId,
    string? MensagemForaArea,
    int? RespiroMinutos,
    int? TempoPreparoPadraoMinutos,
    int? SlaRespostaMinutos = null,
    string? FraseFechoCanhoto = null);

public sealed class AtualizarConfiguracaoAtendimentoUseCase(
    IConfiguracaoAtendimentoRepository repository, IUnitOfWork unitOfWork, ICacheService? cacheService = null,
    ILogger<AtualizarConfiguracaoAtendimentoUseCase>? logger = null)
{
    public async Task<ConfiguracaoAtendimentoResult> ExecuteAsync(AtualizarConfiguracaoAtendimentoCommand command)
    {
        var configuracao = await repository.GetByEmpresaIdAsync(command.EmpresaId);
        ObterConfiguracaoAtendimentoUseCase.ValidarEmpresa(configuracao, command.EmpresaId);
        var nova = configuracao is null;
        configuracao ??= ConfiguracaoAtendimento.CriarPadrao(command.EmpresaId);

        try
        {
            configuracao.Atualizar(
                command.MensagemForaArea,
                command.RespiroMinutos,
                command.TempoPreparoPadraoMinutos,
                command.SlaRespostaMinutos);
            configuracao.DefinirFraseFechoCanhoto(command.FraseFechoCanhoto);
        }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException or RegraDeDominioVioladaException)
        {
            throw new UseCaseValidationException(ex.Message);
        }

        if (nova) await repository.AddAsync(configuracao);
        else await repository.UpdateAsync(configuracao);

        await unitOfWork.CommitAsync();

        // #1566: a inbox guarda o SLA em cache; sem isto o prazo novo só apareceria depois do TTL. Melhor esforço: a
        // configuração já foi persistida, então a falha do cache vira aviso e o TTL cobre.
        if (cacheService is not null)
        {
            try { await cacheService.RemoveAsync(CacheKeys.AtendimentoSlaResposta(command.EmpresaId)); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger?.LogWarning(ex, "Configuracao do atendimento salva, mas o cache do SLA nao foi invalidado (empresa {EmpresaId})", command.EmpresaId);
            }
        }

        return ObterConfiguracaoAtendimentoUseCase.ToResult(configuracao);
    }
}

/// <summary>
/// S58 (#1391): define (ou limpa, com nome vazio) o modelo aprovado que reabre a conversa fora da janela de 24 h.
/// O nome tem de existir aprovado na Meta, com uma variável no corpo (o primeiro nome do cliente). #3415: na sessão web
/// o nome é conferido no catálogo da loja (mensagens padrão), que já está no banco; na Meta segue sem consulta.
/// </summary>
public sealed class DefinirModeloRetomadaUseCase(
    IConfiguracaoAtendimentoRepository repository, IUnitOfWork unitOfWork, ICatalogoModelosAtendimento catalogo)
{
    public async Task<ConfiguracaoAtendimentoResult> ExecuteAsync(Guid empresaId, string? nome, string? idioma)
    {
        var configuracao = await repository.GetByEmpresaIdAsync(empresaId);
        ObterConfiguracaoAtendimentoUseCase.ValidarEmpresa(configuracao, empresaId);
        var nova = configuracao is null;
        configuracao ??= ConfiguracaoAtendimento.CriarPadrao(empresaId);

        try
        {
            configuracao.DefinirModeloRetomada(nome, idioma);
        }
        catch (RegraDeDominioVioladaException ex)
        {
            throw new UseCaseValidationException(ex.Message);
        }
        // Conferido depois do domínio, com o idioma já normalizado (o Console não manda idioma).
        try
        {
            if (configuracao.ModeloRetomada is { } modelo && await catalogo.UsaModelosLocaisAsync(empresaId))
                await EnviarModeloConversaUseCase.ModeloDeRetomadaAsync(catalogo, empresaId, modelo, CancellationToken.None);
        }
        catch (CatalogoModelosException ex)
        {
            throw new UseCaseValidationException(ex.Message);
        }

        if (nova) await repository.AddAsync(configuracao);
        else await repository.UpdateAsync(configuracao);
        await unitOfWork.CommitAsync();

        return ObterConfiguracaoAtendimentoUseCase.ToResult(configuracao);
    }
}
