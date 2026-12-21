using EasyStock.Domain.Integration;

namespace EasyStock.Application.UseCases.Integracoes;

public sealed record ConectarConexaoIntegracaoCommand(Guid EmpresaId, string Provedor, string IdentificadorExterno);

public sealed record DesconectarConexaoIntegracaoCommand(Guid EmpresaId, string Provedor);

/// <summary>
/// Conecta a loja a um provedor (F1.1, #3857). Grava Producao e sem teste (religar a mesma loja em somente consulta mantém a saúde): fica fora do polling até a F1.2 conferir o
/// identificador. O merchant que já é de outra empresa é detectado pela violação do índice único global (o RLS
/// esconde a linha alheia) e vira um erro neutro, sem dizer de quem é; a recusa fica na auditoria da empresa que
/// tentou. Trocar de loja com pedido aberto é recusado. A auditoria entra no mesmo commit: se ela falhar, a ação
/// falha (fail-closed). O merchant não é segredo (ADR-0075 D1), então a auditoria guarda o identificador.
/// </summary>
public sealed class ConectarConexaoIntegracaoUseCase(
    IConexaoIntegracaoRepository conexoes,
    IAuditLogRepository auditoria,
    ICurrentUserAccessor usuario,
    IUnitOfWork unitOfWork,
    TimeProvider relogio)
{
    public async Task<ModoConexaoIntegracao> ExecuteAsync(ConectarConexaoIntegracaoCommand command, CancellationToken ct = default)
    {
        var provedor = ConexaoIntegracaoEntrada.Provedor(command.Provedor);
        var identificador = ConexaoIntegracaoEntrada.Identificador(command.IdentificadorExterno);
        var agora = relogio.GetUtcNow().UtcDateTime;

        var detalhes = $"identificador={identificador}";
        var conexao = await conexoes.ObterAsync(command.EmpresaId, provedor, ct);
        var existia = conexao is not null;
        if (conexao is null)
        {
            conexao = ConexaoIntegracao.Criar(command.EmpresaId, provedor, identificador, agora);
            await conexoes.AdicionarAsync(conexao, ct);
        }
        else
        {
            var anterior = conexao.IdentificadorExterno;
            var troca = conexao.Modo != ModoConexaoIntegracao.Desconectado && anterior != identificador;
            if (troca && await conexoes.ExistePedidoAbertoDoCanalAsync(command.EmpresaId, provedor, ct))
                throw new UseCaseValidationException(ConexaoIntegracaoEntrada.CodigoPedidoAberto,
                    "Feche os pedidos abertos do iFood antes de trocar a loja.");
            if (!conexao.Reconectar(identificador, agora)) return conexao.Modo;
            if (troca) detalhes = $"identificador_anterior={anterior};{detalhes}";
        }

        await auditoria.AddAsync(ConexaoIntegracaoEntrada.Linha(usuario, command.EmpresaId, "integracao.conectada", provedor, detalhes));
        try
        {
            await unitOfWork.CommitAsync();
        }
        catch (Exception ex) when (unitOfWork.EhViolacaoDeUnicidade(ex))
        {
            unitOfWork.DescartarAlteracoesPendentes();
            // Sem linha da empresa no início, achar uma agora é corrida da própria empresa (duas abas no primeiro
            // Conectar, índice empresa e provedor). Com linha, o UPDATE só viola o índice global: merchant alheio.
            var atual = existia ? null : await conexoes.ObterAsync(command.EmpresaId, provedor, ct);
            if (atual is not null)
            {
                if (ConexaoIntegracaoEntrada.MesmoEstado(atual, conexao)) return atual.Modo;
                throw ConexaoIntegracaoEntrada.ConexaoAlterada();
            }

            await auditoria.AddAsync(ConexaoIntegracaoEntrada.Linha(usuario, command.EmpresaId, "integracao.vinculo_recusado", provedor, detalhes, sucesso: false));
            await unitOfWork.CommitAsync();
            throw new UseCaseValidationException(ConexaoIntegracaoEntrada.CodigoIndisponivel, "Não foi possível vincular esta conexão a esta loja.");
        }
        catch (Exception ex) when (unitOfWork.EhConflitoDeConcorrencia(ex))
        {
            return await ConexaoIntegracaoEntrada.ResolverConflitoAsync(conexoes, unitOfWork, conexao, command.EmpresaId, provedor, ct);
        }

        return conexao.Modo;
    }
}

/// <summary>
/// Desconecta a loja (F1.1, #3857). Com pedido aberto do canal vira <see cref="ModoConexaoIntegracao.SomenteConsulta"/>
/// e só conclui, liberando o identificador, quando chamada de novo sem pedido aberto. Repetir sem mudança de estado
/// responde como sucesso, sem nova auditoria.
/// </summary>
public sealed class DesconectarConexaoIntegracaoUseCase(
    IConexaoIntegracaoRepository conexoes,
    IAuditLogRepository auditoria,
    ICurrentUserAccessor usuario,
    IUnitOfWork unitOfWork,
    TimeProvider relogio)
{
    public async Task<ModoConexaoIntegracao> ExecuteAsync(DesconectarConexaoIntegracaoCommand command, CancellationToken ct = default)
    {
        var provedor = ConexaoIntegracaoEntrada.Provedor(command.Provedor);
        var conexao = await conexoes.ObterAsync(command.EmpresaId, provedor, ct)
            ?? throw new UseCaseValidationException(ConexaoIntegracaoEntrada.CodigoNaoEncontrada, "Conexão não encontrada.");

        var temPedidoAberto = await conexoes.ExistePedidoAbertoDoCanalAsync(command.EmpresaId, provedor, ct);
        if (!conexao.Desconectar(temPedidoAberto, relogio.GetUtcNow().UtcDateTime)) return conexao.Modo;

        await auditoria.AddAsync(ConexaoIntegracaoEntrada.Linha(usuario, command.EmpresaId, "integracao.desconectada", provedor, $"identificador={conexao.IdentificadorExterno};modo={ConexaoIntegracaoEntrada.Camel(conexao.Modo.ToString())}"));
        try
        {
            await unitOfWork.CommitAsync();
        }
        catch (Exception ex) when (unitOfWork.EhConflitoDeConcorrencia(ex))
        {
            return await ConexaoIntegracaoEntrada.ResolverConflitoAsync(conexoes, unitOfWork, conexao, command.EmpresaId, provedor, ct);
        }

        return conexao.Modo;
    }
}

/// <summary>A conexão como a tela a enxerga. Sem segredo; o identificador é da própria empresa.</summary>
public sealed record ConexaoIntegracaoDto(string Modo, string Saude, string IdentificadorExterno, DateTime? UltimoTesteEm, int FalhasSeguidas);

/// <summary>Consulta a conexão da loja com o provedor (F1.1, #3857). Null se a loja nunca conectou.</summary>
public sealed class ConsultarConexaoIntegracaoUseCase(IConexaoIntegracaoRepository conexoes)
{
    public async Task<ConexaoIntegracaoDto?> ExecuteAsync(Guid empresaId, string provedor, CancellationToken ct = default)
    {
        var c = await conexoes.ObterAsync(empresaId, ConexaoIntegracaoEntrada.Provedor(provedor), ct);
        return c is null ? null : ConexaoIntegracaoEntrada.Dto(c);
    }
}

public static class ConexaoIntegracaoEntrada
{
    // Maiúsculas com sublinhado, como os demais códigos estáveis da API (VITRINE_DESLIGADA, #2598).
    public const string CodigoIndisponivel = "CONEXAO_INDISPONIVEL";
    public const string CodigoNaoEncontrada = "CONEXAO_NAO_ENCONTRADA";
    public const string CodigoPedidoAberto = "CONEXAO_PEDIDO_ABERTO";
    public const string CodigoConexaoAlterada = "CONEXAO_ALTERADA";

    /// <summary>A conexão mudou durante o salvamento (corrida na mesma linha). 409 na API.</summary>
    internal static UseCaseValidationException ConexaoAlterada() =>
        new(CodigoConexaoAlterada, "A conexão desta loja mudou enquanto você salvava. Recarregue e tente de novo.");

    /// <summary>A linha relida já está no estado que a ação queria: a corrida teve a mesma intenção.</summary>
    internal static bool MesmoEstado(ConexaoIntegracao? relida, ConexaoIntegracao desejada) =>
        relida is not null && relida.Modo == desejada.Modo && relida.IdentificadorExterno == desejada.IdentificadorExterno;

    /// <summary>
    /// Conflito de xmin no commit (#3876). Descarta o que ficou pendente (sem limpar, o EF devolve a instância
    /// rastreada sem atualizar) e relê: mesma intenção responde o modo relido, sem nova auditoria; senão CONEXAO_ALTERADA.
    /// </summary>
    internal static async Task<ModoConexaoIntegracao> ResolverConflitoAsync(
        IConexaoIntegracaoRepository conexoes, IUnitOfWork unitOfWork, ConexaoIntegracao desejada,
        Guid empresaId, string provedor, CancellationToken ct)
    {
        unitOfWork.DescartarAlteracoesPendentes();
        var relida = await conexoes.ObterAsync(empresaId, provedor, ct);
        return MesmoEstado(relida, desejada) ? relida!.Modo : throw ConexaoAlterada();
    }

    public static ConexaoIntegracaoDto Dto(ConexaoIntegracao c) =>
        new(Camel(c.Modo.ToString()), Camel(c.Saude.ToString()), c.IdentificadorExterno, c.UltimoTesteEm, c.FalhasSeguidas);

    internal static string Camel(string nome) => char.ToLowerInvariant(nome[0]) + nome[1..];

    public static string Provedor(string? valor)
    {
        var p = (valor ?? "").Trim().ToLowerInvariant();
        if (p.Length is 0 or > ConexaoIntegracao.ProvedorMaximo)
            throw new UseCaseValidationException($"Provedor é obrigatório, até {ConexaoIntegracao.ProvedorMaximo} caracteres.");
        return p;
    }

    /// <summary>
    /// Só UUID, gravado em minúsculas (formato D): o índice global diferencia maiúsculas e o merchant do iFood é UUID,
    /// então a mesma loja digitada de outro jeito não pode virar duas linhas.
    /// </summary>
    public static string Identificador(string? valor)
    {
        if (!Guid.TryParse(valor?.Trim(), out var id) || id == Guid.Empty)
            throw new UseCaseValidationException("O identificador da loja deve ser um UUID válido.");
        return id.ToString("D");
    }

    public static AuditLog Linha(ICurrentUserAccessor usuario, Guid empresaId, string acao, string provedor, string detalhes, bool sucesso = true)
    {
        var linha = AuditLog.Criar(usuario.UsuarioId, acao, sucesso, $"provedor={provedor};{detalhes}", usuario.Ip, usuario.UserAgent);
        linha.EmpresaId = empresaId;
        return linha;
    }
}
