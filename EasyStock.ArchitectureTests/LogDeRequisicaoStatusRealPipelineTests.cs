using FluentAssertions;

namespace EasyStock.ArchitectureTests;

/// <summary>
/// Guard (#3621): o Serilog grava 500 fixo quando uma exceção atravessa o log de requisição. Com o único
/// <c>UseExceptionHandler</c> por fora do log, a exceção tratada (senha errada, corpo inválido) saía no log
/// como "responded 500 (0 bytes)" enquanto o cliente recebia 401 ou 400. Um segundo handler logo abaixo do
/// log trata a exceção antes de ela chegar ao Serilog, e o log registra o status que o cliente recebeu.
///
/// É leitura de texto pelo mesmo motivo do <see cref="RequisicaoAbortadaPipelineTests"/>: a Api só sobe com Postgres.
/// </summary>
[Trait("Category", "Architecture")]
public class LogDeRequisicaoStatusRealPipelineTests
{
    private const string PipelinePath = "EasyStock.Api/Hosting/PipelineExtensions.cs";

    [Fact]
    public void Deve_Haver_Um_ExceptionHandler_Logo_Abaixo_Do_Log_De_Requisicao()
    {
        var path = Path.Combine(RepoPaths.FindRepoRoot(), PipelinePath.Replace('/', Path.DirectorySeparatorChar));
        var linhas = File.ReadAllLines(path)
            .Select(l => l.Trim())
            .Where(l => !l.StartsWith("//"))
            .ToList();

        var log = linhas.FindIndex(l => l.StartsWith("app.UseSerilogRequestLogging("));
        var abortada = linhas.FindIndex(l => l == "app.UseMiddleware<RequisicaoAbortadaMiddleware>();");
        var handlers = linhas
            .Select((l, i) => (l, i))
            .Where(x => x.l == "app.UseExceptionHandler();")
            .Select(x => x.i)
            .ToList();

        log.Should().BeGreaterThanOrEqualTo(0, "UseSerilogRequestLogging sumiu de " + PipelinePath + "; atualize este teste.");
        handlers.Should().Contain(i => i < log, "o handler de fora cobre os middlewares acima do log.");
        handlers.Should().Contain(i => i > log && i < abortada,
            "sem um handler abaixo do log, a exceção tratada sai no log como 500 enquanto o cliente recebe 401 ou 400 (#3621).");
    }
}
