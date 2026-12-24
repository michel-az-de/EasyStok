namespace EasyStock.Application.Ports.Output.Persistence;

public interface IUnitOfWork
{
    Task<int> CommitAsync();

    /// <summary>
    /// Descarta o que está rastreado e ainda não foi gravado. Use depois de um
    /// <see cref="CommitAsync"/> que falhou quando o mesmo escopo continua gravando outras coisas
    /// (ex.: lote do webhook): sem isto o próximo commit reenvia os inserts inválidos e falha também.
    /// </summary>
    void DescartarAlteracoesPendentes();

    /// <summary>
    /// A falha do <see cref="CommitAsync"/> é violação de índice único (SQLSTATE 23505)? A Application não conhece o
    /// driver: o avaliador de notificações usa para tratar "já enfileirado" (a segunda linha do outbox com a mesma
    /// <c>IdempotencyKey</c>) como sucesso e não como veneno (N1).
    /// </summary>
    bool EhViolacaoDeUnicidade(Exception ex);

    /// <summary>Como <see cref="EhViolacaoDeUnicidade(Exception)"/>, mas só se a violação é da constraint <paramref name="nomeDaConstraint"/>: outra constraint não é a recusa que o chamador trata (B-4, #3985).</summary>
    bool EhViolacaoDeUnicidade(Exception ex, string nomeDaConstraint);

    /// <summary>
    /// A falha do <see cref="CommitAsync"/> é conflito de concorrência otimista (a linha mudou desde a leitura, token
    /// xmin)? A Application não conhece o EF: quem salva em corrida relê a linha e decide se a intenção já foi
    /// atendida ou se responde conflito (#3876).
    /// </summary>
    bool EhConflitoDeConcorrencia(Exception ex);

    /// <summary>
    /// Inicia transação explícita. Use quando precisar manter locks
    /// pessimistas (FOR UPDATE) entre múltiplas operações até o commit.
    /// Sem isso, EF abre transação implícita só no SaveChanges, e locks
    /// adquiridos antes (ex: GetByIdComLockAsync) já foram liberados.
    /// <para>
    /// O consumidor DEVE chamar <see cref="IDbTransactionScope.CommitAsync"/>
    /// antes do fim do <c>await using</c>; caso contrário o provedor faz
    /// rollback no <c>Dispose</c>.
    /// </para>
    /// </summary>
    Task<IDbTransactionScope> BeginTransactionAsync(CancellationToken ct = default);

    /// <summary>
    /// Executa <paramref name="action"/> dentro de uma transacao explicita,
    /// respeitando a retry strategy do provedor (Postgres EnableRetryOnFailure).
    /// O bloco inteiro pode ser reexecutado em falha transitoria — escreva
    /// <paramref name="action"/> de forma idempotente.
    /// <para>
    /// Use quando combinar <c>FOR UPDATE</c> + mutacao + <c>SaveChanges</c>
    /// num unico bloco atomico. <c>action</c> NAO deve abrir transacao
    /// propria — esta API ja faz Begin/Commit.
    /// </para>
    /// </summary>
    Task ExecuteInTransactionAsync(
        Func<CancellationToken, Task> action,
        CancellationToken ct = default);

    /// <summary>
    /// Versão com valor de retorno. Mesmas regras de
    /// <see cref="ExecuteInTransactionAsync(Func{CancellationToken, Task}, CancellationToken)"/>:
    /// idempotente porque pode reexecutar em falha transitoria.
    /// </summary>
    Task<T> ExecuteInTransactionAsync<T>(
        Func<CancellationToken, Task<T>> action,
        CancellationToken ct = default);

    /// <summary>
    /// Transacao explicita SEM retry (issue 822): para blocos NAO-idempotentes
    /// (creates com Guids novos, composicao de use cases) que nao podem ser
    /// reexecutados. Necessario porque o EnableRetryOnFailure do provedor
    /// rejeita <see cref="BeginTransactionAsync"/> user-initiated fora de uma
    /// execution strategy; esta API satisfaz o guard sem reexecutar nada.
    /// Falha transitoria propaga ao caller (rollback automatico).
    /// </summary>
    Task<T> ExecuteInTransactionSemRetryAsync<T>(
        Func<CancellationToken, Task<T>> action,
        CancellationToken ct = default);

    /// <summary>
    /// Roda <paramref name="acao"/> sob um ponto de salvamento da transação aberta: na falha volta a ele e relança, e a
    /// transação segue utilizável mesmo que uma consulta a tenha abortado no Postgres. O rastreador não é desfeito:
    /// quem engole o erro chama <see cref="DescartarAlteracoesPendentes"/>. Sem transação aberta, só roda.
    /// </summary>
    Task<T> ExecutarComPontoDeSalvamentoAsync<T>(string nome, Func<Task<T>> acao, CancellationToken ct = default);
}
