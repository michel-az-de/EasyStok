using EasyStock.Infra.Postgre.Data;
using Microsoft.EntityFrameworkCore;

namespace EasyStock.Infra.Postgre.IntegrationTests.Workflows;

// #2763: a trava do Caixa vista de fora, para os testes de quem deve esperar o fechamento.
//   TomarComoOFechamentoAsync(db, empresaId, lojaId): dentro de transação já aberta em db, toma a chave da empresa
//     e, se houver loja, a da loja, na ordem de CaixaRepository.TravarSaidasAsync.
//   EsperamATravaAsync(fixture, empresaId, operacoes, vigiadas): true quando operacoes ou mais estão na fila da chave
//     da EMPRESA (sondagem por conexão superusuário); false se alguma tarefa vigiada terminar antes ou passar de 30 s.
//   SegurarDuranteAsync(fixture, empresaId, operacao, gravar): faz o papel do fechamento. Segura a trava, põe a operação
//     para rodar, grava o que `gravar` mudou no meio da espera e dá commit. Diz se ela esperou e se esperou já segurando
//     linha: pedido ou estoque preso antes do Caixa é a ordem invertida do #4032, que vira deadlock.
internal static class TravaDoCaixaTeste
{
    public static async Task TomarComoOFechamentoAsync(EasyStockDbContext db, Guid empresaId, Guid? lojaId)
    {
        await TravarAsync(db, $"caixa-saida:{empresaId:N}:");
        if (lojaId is { } loja) await TravarAsync(db, $"caixa-saida:{empresaId:N}:{loja:N}");
    }

    // pg_locks guarda a chave de 64 bits partida em classid (alta) e objid (baixa).
    public static async Task<bool> EsperamATravaAsync(
        PostgreSqlDatabaseFixture fixture, Guid empresaId, int operacoes, params Task[] vigiadas)
    {
        var chave = $"caixa-saida:{empresaId:N}:";
        await using var db = fixture.CreateDbContext();
        var limite = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < limite)
        {
            var esperando = await db.Database.SqlQuery<int>($@"SELECT count(*)::int AS ""Value"" FROM pg_locks
                WHERE locktype = 'advisory' AND NOT granted
                  AND objid::bigint = (hashtext({chave})::bigint & 4294967295)").SingleAsync();
            if (esperando >= operacoes) return true;
            if (vigiadas.Any(t => t.IsCompleted)) return false;
            await Task.Delay(50); // respiro da sonda, não é a sincronização
        }
        return false;
    }

    public sealed record Espera(Task Operacao, bool Esperou, bool SeguravaLinha);

    public static async Task<Espera> SegurarDuranteAsync(
        PostgreSqlDatabaseFixture fixture, Guid empresaId, Func<Task> operacao, Action<EasyStockDbContext> gravar)
    {
        await using var segura = fixture.CreateDbContext();
        segura.SetMobileTenantContext(empresaId);
        await using var tx = await segura.Database.BeginTransactionAsync();
        await TomarComoOFechamentoAsync(segura, empresaId, null);
        var emCurso = Task.Run(operacao);
        var esperou = await EsperamATravaAsync(fixture, empresaId, 1, emCurso);
        var seguravaLinha = await EsperaSegurandoLinhaAsync(fixture, empresaId);
        gravar(segura);
        await segura.SaveChangesAsync();
        await tx.CommitAsync();
        return new(emCurso, esperou, seguravaLinha);
    }

    // Só a transação que gravou ou fez FOR UPDATE tem transactionid próprio; a trava consultiva não dá um.
    private static async Task<bool> EsperaSegurandoLinhaAsync(PostgreSqlDatabaseFixture fixture, Guid empresaId)
    {
        var chave = $"caixa-saida:{empresaId:N}:";
        await using var db = fixture.CreateDbContext();
        return await db.Database.SqlQuery<bool>($@"SELECT EXISTS (
                SELECT 1 FROM pg_locks fila JOIN pg_locks propria ON propria.pid = fila.pid
                WHERE fila.locktype = 'advisory' AND NOT fila.granted
                  AND fila.objid::bigint = (hashtext({chave})::bigint & 4294967295)
                  AND propria.locktype = 'transactionid' AND propria.granted) AS ""Value""").SingleAsync();
    }

    private static Task TravarAsync(EasyStockDbContext db, string chave) =>
        db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtext({chave}))");
}
