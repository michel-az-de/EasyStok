using EasyStock.Application.Ports.Output.Ai;
using EasyStock.Application.UseCases.Acervo;
using EasyStock.Domain.Entities;
using EasyStock.Domain.Entities.Storefront;
using EasyStock.Domain.Enums;
using EasyStock.Infra.Postgre.Repositories;
using FluentAssertions;
using NSubstitute;
using StorefrontEntity = EasyStock.Domain.Entities.Storefront.Storefront;

namespace EasyStock.Infra.Postgre.IntegrationTests.Repositories;

/// <summary>
/// #3507 (BA-09): a dica por IA lê o prato do banco. Prato ligado a produto herda nome e categoria
/// do produto (ou a seção), então a consulta da dica precisa trazer esses vínculos.
/// </summary>
[Collection("PostgreSqlTestCollection")]
public sealed class AcervoDicaPratoLigado3507Tests(PostgreSqlDatabaseFixture fixture)
{
    private async Task<(Guid Empresa, Guid Item)> SemearAsync(string? secao)
    {
        var empresaId = Guid.NewGuid();
        var categoriaId = Guid.NewGuid();
        var agora = DateTime.UtcNow;
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(empresaId);
        db.Empresas.Add(new Empresa
        {
            Id = empresaId, Nome = "Dica 3507", Documento = empresaId.ToString("N")[..14], CriadoEm = agora, AlteradoEm = agora
        });
        db.Set<Categoria>().Add(new Categoria { Id = categoriaId, EmpresaId = empresaId, Nome = "Massas", CriadoEm = agora, AlteradoEm = agora });
        var produto = new Produto
        {
            Id = Guid.NewGuid(), EmpresaId = empresaId, CategoriaId = categoriaId, Nome = "Ravióli", Status = StatusProduto.Ativo,
            CriadoEm = agora, AlteradoEm = agora
        };
        db.Set<Produto>().Add(produto);
        var vitrine = StorefrontEntity.Criar(empresaId, $"sf-dica-{Guid.NewGuid():N}"[..30], "Vitrine", 0m);
        db.Storefronts.Add(vitrine);
        var item = CardapioItem.CriarAPartirDeProduto(vitrine.Id, produto);
        if (secao is not null)
        {
            var nova = CardapioSecao.CriarRaiz(vitrine.Id, secao);
            db.Set<CardapioSecao>().Add(nova);
            item.DefinirSecao(nova.Id);
        }
        db.Set<CardapioItem>().Add(item);
        await db.SaveChangesAsync();
        return (empresaId, item.Id);
    }

    /// <summary>Contexto novo, como em cada requisição: nada vem do rastreamento da semeadura.</summary>
    private async Task<(DicaDoPrato Dica, string Enviado, int Rastreados)> PedirDicaAsync(Guid empresa, Guid item)
    {
        var enviado = "";
        var llm = Substitute.For<IAgenteLlmClient>();
        llm.DisponivelAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(true);
        llm.EnviarAsync(Arg.Any<RequisicaoLlm>(), Arg.Any<CancellationToken>()).Returns<RespostaLlm>(chamada =>
        {
            enviado = chamada.Arg<RequisicaoLlm>().Mensagens.Single().Conteudo.OfType<BlocoTextoLlm>().Single().Texto;
            throw new HttpRequestException("sem LLM no teste");
        });
        await using var db = fixture.CreateDbContext();
        db.SetMobileTenantContext(empresa);
        var dica = await new AssistenteDoCardapioUseCase(new AcervoRepository(db), llm).DicaAsync(empresa, item, CancellationToken.None);
        return (dica, enviado, db.ChangeTracker.Entries().Count());
    }

    [SkippableFact]
    public async Task Prato_ligado_leva_nome_e_categoria_do_produto_sem_acusar_falta()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var (empresa, item) = await SemearAsync(secao: null);

        var (dica, enviado, rastreados) = await PedirDicaAsync(empresa, item);

        dica.Pendencias.Should().Equal(CardapioItem.PendenciaSemFoto, CardapioItem.PendenciaSemDescricao);
        enviado.Should().Contain("\"prato\":\"Ravióli\"").And.Contain("\"categoria\":\"Massas\"");
        rastreados.Should().Be(0, "a dica só lê");
    }

    [SkippableFact]
    public async Task Prato_em_secao_leva_o_nome_da_secao_como_categoria()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var (empresa, item) = await SemearAsync(secao: "Recheadas");

        var (_, enviado, _) = await PedirDicaAsync(empresa, item);

        enviado.Should().Contain("\"prato\":\"Ravióli\"").And.Contain("\"categoria\":\"Recheadas\"");
    }

    [SkippableFact]
    public async Task Prato_de_outra_empresa_nao_e_encontrado()
    {
        Skip.If(!fixture.IsAvailable, fixture.UnavailableReason ?? "Docker/PostgreSQL indisponivel");
        var (_, item) = await SemearAsync(secao: null);

        var acao = () => PedirDicaAsync(Guid.NewGuid(), item);

        await acao.Should().ThrowAsync<KeyNotFoundException>();
    }
}
