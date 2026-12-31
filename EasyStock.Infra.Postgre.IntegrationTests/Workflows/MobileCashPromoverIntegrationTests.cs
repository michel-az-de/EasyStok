using EasyStock.Api.Mobile.Controllers;
using EasyStock.Api.Mobile.Services.Linkers;
using EasyStock.Application.Ports.Output;
using EasyStock.Application.UseCases.Caixa;
using EasyStock.Application.UseCases.ObterCaixaDia;
using EasyStock.Application.UseCases.RegistrarMovimentoCaixa;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Mobile;
using EasyStock.Domain.Enums;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Infra.Postgre.Repositories;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace EasyStock.Infra.Postgre.IntegrationTests.Workflows;

/// <summary>
/// #1615: "desvincular" e "promover" de novo criava um segundo movimento ativo para o mesmo lançamento do PWA, e o
/// valor entrava duas vezes no caixa. A promoção manual usa a mesma referência do vínculo automático. Em Postgres
/// desde o #2629: a promoção toma a trava do caixa numa transação, o que o banco em memória não tem.
/// </summary>
[Collection("PostgreSqlTestCollection")]
public sealed class MobileCashPromoverIntegrationTests(PostgreSqlDatabaseFixture fixture)
{
    // A chave de mobile_cash_entries é global: um lançamento por teste.
    private readonly string Lancamento = $"cash-{Guid.NewGuid():N}";

    [SkippableFact]
    public async Task Promover_DepoisDeDesvincular_ReligaOMesmoMovimento()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var empresaId = await SemearAsync();
        await using var db = Contexto(empresaId);
        var controller = Controller(db, empresaId);

        await controller.Promover(Lancamento, null, default);
        var primeiro = (await MovimentosAsync(empresaId)).Should().ContainSingle().Subject;
        primeiro.Referencia.Should().Be($"mobile:{Lancamento}");

        await controller.Unlink(Lancamento, null, default);
        var resposta = await controller.Promover(Lancamento, null, default);

        resposta.Should().BeOfType<OkObjectResult>();
        (await MovimentosAsync(empresaId)).Should().ContainSingle("o lançamento já tem movimento no caixa");
        (await LancamentoAsync(empresaId)).ErpMovimentoCaixaId.Should().Be(primeiro.Id);
    }

    /// <summary>#3592: duplo clique em Promover lia "não promovido" nas duas requisições e o valor entrava duas vezes.</summary>
    [SkippableFact]
    public async Task Promover_DuasVezesAoMesmoTempo_UmMovimento()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var empresaId = await SemearAsync();
        await using var db1 = Contexto(empresaId);
        await using var db2 = Contexto(empresaId);

        await Task.WhenAll(
            Task.Run(() => Controller(db1, empresaId).Promover(Lancamento, null, default)),
            Task.Run(() => Controller(db2, empresaId).Promover(Lancamento, null, default)));

        (await MovimentosAsync(empresaId)).Should().ContainSingle("o mesmo lançamento do aparelho entra uma vez no caixa");
    }

    /// <summary>#3592: o vínculo automático do sync gravava sem a trava do caixa e competia com o Promover.</summary>
    [SkippableFact]
    public async Task PromoverEVinculoAutomaticoAoMesmoTempo_UmMovimento()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var empresaId = await SemearAsync();
        await using var db1 = Contexto(empresaId);
        await using var db2 = Contexto(empresaId);
        var linker = new CashEntryLinker(db2, NullLogger<CashEntryLinker>.Instance, new CaixaRepository(db2));

        await Task.WhenAll(
            Task.Run(() => Controller(db1, empresaId).Promover(Lancamento, null, default)),
            Task.Run(() => linker.ExecuteAsync([Lancamento], empresaId)));

        (await MovimentosAsync(empresaId)).Should().ContainSingle("o mesmo lançamento do aparelho entra uma vez no caixa");
    }

    /// <summary>
    /// #4149: o lançamento era lido antes da trava. Excluído ou corrigido no aparelho enquanto a promoção esperava o
    /// fechamento, entrava no caixa como estava antes. Promovido por outra requisição, não entra de novo, e o segundo
    /// clique recebe a resposta do primeiro.
    /// </summary>
    [SkippableTheory]
    [InlineData(true, "excluido")]
    [InlineData(true, "corrigido")]
    [InlineData(true, "promovido")]
    [InlineData(false, "excluido")]
    [InlineData(false, "corrigido")]
    [InlineData(false, "promovido")]
    public async Task LancamentoMudaDuranteAEspera_OCaixaRecebeOQueFicouNoAparelho(bool peloPromover, string mudanca)
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var empresaId = await SemearAsync();
        await using var db = Contexto(empresaId);
        IActionResult? resposta = null;
        var promovido = Guid.NewGuid();

        var espera = await TravaDoCaixaTeste.SegurarDuranteAsync(fixture, empresaId,
            async () =>
            {
                if (peloPromover) resposta = await Controller(db, empresaId).Promover(Lancamento, null, default);
                else await new CashEntryLinker(db, NullLogger<CashEntryLinker>.Instance, new CaixaRepository(db)).ExecuteAsync([Lancamento], empresaId);
            },
            aparelho =>
            {
                var lancamento = aparelho.Set<CashEntry>().Single(c => c.Id == Lancamento);
                if (mudanca == "excluido") lancamento.DeletedAt = DateTime.UtcNow;
                else if (mudanca == "promovido") lancamento.ErpMovimentoCaixaId = promovido;
                else lancamento.Amount = 45m;
            });
        await espera.Operacao;

        var movimentos = await MovimentosAsync(empresaId);
        if (mudanca == "corrigido") movimentos.Should().ContainSingle().Which.Valor.Should().Be(45m, "vale o valor corrigido no aparelho");
        else movimentos.Should().BeEmpty("lançamento {0} durante a espera não entra no caixa por aqui", mudanca);
        if (peloPromover && mudanca == "excluido") resposta.Should().BeOfType<BadRequestObjectResult>();
        else if (peloPromover && mudanca == "promovido") resposta.Should().BeOfType<OkObjectResult>()
            .Which.Value.Should().BeEquivalentTo(new { erpMovimentoCaixaId = promovido }, "o segundo clique recebe a resposta do primeiro");
        else if (peloPromover) resposta.Should().BeOfType<OkObjectResult>();
        espera.Esperou.Should().BeTrue();
        espera.SeguravaLinha.Should().BeFalse();
    }

    [SkippableFact]
    public async Task Promover_ComMovimentoEstornado_RecusaEmVezDeReligar()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var empresaId = await SemearAsync();
        await using var db = Contexto(empresaId);
        var controller = Controller(db, empresaId);
        await controller.Promover(Lancamento, null, default);
        var movimento = await db.Set<MovimentoCaixa>().SingleAsync(m => m.EmpresaId == empresaId);
        movimento.Estornar(null, "Gerente", "lançado errado");
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        await controller.Unlink(Lancamento, null, default);

        var resposta = await controller.Promover(Lancamento, null, default);

        resposta.Should().BeOfType<BadRequestObjectResult>();
        (await MovimentosAsync(empresaId)).Should().ContainSingle();
        (await LancamentoAsync(empresaId)).ErpMovimentoCaixaId.Should().BeNull();
    }

    [SkippableFact]
    public async Task Promover_LancamentoExcluidoNoPwa_Recusa()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var empresaId = await SemearAsync(excluido: true);
        await using var db = Contexto(empresaId);

        var resposta = await Controller(db, empresaId).Promover(Lancamento, null, default);

        resposta.Should().BeOfType<BadRequestObjectResult>();
        (await MovimentosAsync(empresaId)).Should().BeEmpty("lançamento excluído não entra no caixa do ERP");
    }

    [SkippableFact]
    public async Task Promover_ArquivoDoHistoricoImportado_RecusaESemMovimento()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var empresaId = await SemearAsync();
        await ArquivarAsync(empresaId);
        await using var db = Contexto(empresaId);

        var resposta = await Controller(db, empresaId).Promover(Lancamento, null, default);

        resposta.Should().BeOfType<BadRequestObjectResult>();
        (await MovimentosAsync(empresaId)).Should().BeEmpty("o arquivo do histórico (#2813) não entra no caixa do ERP");
        (await LancamentoAsync(empresaId)).ErpMovimentoCaixaId.Should().BeNull();
    }

    [SkippableFact]
    public async Task Listar_SoPendentes_NaoTrazOArquivoDoHistoricoImportado()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL unavailable");
        var empresaId = await SemearAsync();
        await ArquivarAsync(empresaId);
        await using var db = Contexto(empresaId);
        var controller = Controller(db, empresaId);

        var pendentes = (await controller.List(empresaId, true, default) as OkObjectResult)!.Value as MobileCashSummary[];
        var todos = (await controller.List(empresaId, false, default) as OkObjectResult)!.Value as MobileCashSummary[];

        pendentes.Should().BeEmpty("o arquivo do histórico não é pendência de promoção");
        todos.Should().ContainSingle("a lista completa ainda mostra o arquivo");
    }

    private async Task ArquivarAsync(Guid empresaId)
    {
        await using var db = Contexto(empresaId);
        var lancamento = await db.Set<CashEntry>().SingleAsync(c => c.EmpresaId == empresaId);
        lancamento.MarcarNaoPromover(lancamento.CreatedAt);
        await db.SaveChangesAsync();
    }

    private EasyStockDbContext Contexto(Guid empresaId)
    {
        var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(empresaId);
        return db;
    }

    private static MobileCashController Controller(EasyStockDbContext db, Guid empresaId)
    {
        var currentUser = Substitute.For<ICurrentUserAccessor>();
        currentUser.IsAuthenticated.Returns(true);
        currentUser.EmpresaId.Returns(empresaId);
        currentUser.Nivel.Returns(NivelAcesso.Gerente);
        var repo = new CaixaRepository(db);
        var registrar = new RegistrarMovimentoCaixaUseCase(repo, db,
            new ObterCaixaDiaUseCase(new CaixaSaldoCalculator(repo), repo),
            NullLogger<RegistrarMovimentoCaixaUseCase>.Instance);
        return new MobileCashController(db, registrar, repo, currentUser, NullLogger<MobileCashController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
    }

    private async Task<Guid> SemearAsync(bool excluido = false)
    {
        var empresaId = Guid.NewGuid();
        await using var seed = fixture.CreateDbContext();
        seed.Empresas.Add(new Empresa { Id = empresaId, Nome = "Promover mobile", Documento = Guid.NewGuid().ToString("N")[..14],
            CriadoEm = DateTime.UtcNow, AlteradoEm = DateTime.UtcNow });
        seed.SetMobileTenantContext(empresaId);
        seed.Add(new CashEntry
        {
            Id = Lancamento, Type = "income", Amount = 30m, Description = "Troco",
            CreatedAt = DateTime.UtcNow.AddHours(-1), EmpresaId = empresaId, Metodo = "dinheiro",
            DeletedAt = excluido ? DateTime.UtcNow : null
        });
        await seed.SaveChangesAsync();
        return empresaId;
    }

    private async Task<List<MovimentoCaixa>> MovimentosAsync(Guid empresaId)
    {
        await using var db = Contexto(empresaId);
        return await db.Set<MovimentoCaixa>().AsNoTracking().Where(m => m.EmpresaId == empresaId).ToListAsync();
    }

    private async Task<CashEntry> LancamentoAsync(Guid empresaId)
    {
        await using var db = Contexto(empresaId);
        return await db.Set<CashEntry>().AsNoTracking().SingleAsync(c => c.EmpresaId == empresaId);
    }
}
