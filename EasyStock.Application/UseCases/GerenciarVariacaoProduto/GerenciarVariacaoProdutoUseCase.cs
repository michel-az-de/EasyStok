using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Domain.ValueObjects;

namespace EasyStock.Application.UseCases.GerenciarVariacaoProduto;

public sealed record CriarVariacaoProdutoCommand(
    [property: Required] Guid EmpresaId,
    [property: Required] Guid ProdutoId,
    [property: Required] string Nome,
    string? Cor,
    string? Tamanho,
    string? DescricaoComercial,
    string? Sku,
    string? CodigoBarras,
    string? AtributosJson,
    DimensoesInput? DimensoesPadrao,
    bool Ativa = true);

public sealed record AtualizarVariacaoProdutoCommand(
    [property: Required] Guid EmpresaId,
    [property: Required] Guid ProdutoId,
    [property: Required] Guid VariacaoId,
    [property: Required] string Nome,
    string? Cor,
    string? Tamanho,
    string? DescricaoComercial,
    string? Sku,
    string? CodigoBarras,
    string? AtributosJson,
    DimensoesInput? DimensoesPadrao,
    bool Ativa = true);

public sealed record VariacaoProdutoResult(
    Guid VariacaoId,
    Guid ProdutoId,
    string Nome,
    string? Cor,
    string? Tamanho,
    string? Sku,
    bool Ativa);

public sealed class GerenciarVariacaoProdutoUseCase(
    IProdutoRepository produtoRepository,
    IProdutoVariacaoRepository produtoVariacaoRepository,
    IItemEstoqueRepository itemEstoqueRepository,
    ICardapioItemRepository cardapioItemRepository,
    IUnitOfWork unitOfWork,
    IProdutoCacheInvalidator produtoCacheInvalidator,
    ILogger<GerenciarVariacaoProdutoUseCase> logger)
{
    public async Task<VariacaoProdutoResult> CriarAsync(CriarVariacaoProdutoCommand command)
    {
        logger.LogInformation("Criando variacao do produto {ProdutoId}. EmpresaId: {EmpresaId}.", command.ProdutoId, command.EmpresaId);

        var produto = await ValidarProdutoAtivoAsync(command.EmpresaId, command.ProdutoId);
        await ValidarSkuAsync(command.EmpresaId, command.Sku, null);
        ValidarCodigoBarras(command.CodigoBarras);

        var agora = DateTime.UtcNow;
        var variacao = new ProdutoVariacao
        {
            Id = Guid.NewGuid(),
            EmpresaId = command.EmpresaId,
            ProdutoId = produto.Id,
            Nome = command.Nome.Trim(),
            Cor = Normalizar(command.Cor),
            Tamanho = Normalizar(command.Tamanho),
            DescricaoComercial = Normalizar(command.DescricaoComercial),
            Sku = string.IsNullOrWhiteSpace(command.Sku) ? null : CodigoSku.From(command.Sku.Trim()),
            CodigoBarras = Normalizar(command.CodigoBarras),
            AtributosJson = command.AtributosJson,
            DimensoesPadrao = command.DimensoesPadrao.ToValueObjectOrNull(),
            Ativa = command.Ativa,
            CriadoEm = agora,
            AlteradoEm = agora
        };

        await produtoVariacaoRepository.InsertAsync(variacao);
        await unitOfWork.CommitAsync();
        await produtoCacheInvalidator.InvalidarSaldoAsync(command.EmpresaId, [command.ProdutoId]);

        logger.LogInformation("Variacao {VariacaoId} criada para produto {ProdutoId}.", variacao.Id, command.ProdutoId);

        return Map(variacao);
    }

    public async Task<VariacaoProdutoResult> AtualizarAsync(AtualizarVariacaoProdutoCommand command)
    {
        logger.LogInformation("Atualizando variacao {VariacaoId} do produto {ProdutoId}.", command.VariacaoId, command.ProdutoId);

        _ = await ValidarProdutoAtivoAsync(command.EmpresaId, command.ProdutoId);

        var variacao = await produtoVariacaoRepository.GetByIdAsync(command.EmpresaId, command.ProdutoId, command.VariacaoId)
            ?? throw new UseCaseValidationException("Variacao nao encontrada.");

        if (variacao.Ativa && !command.Ativa)
            await EnsurePodeInativarAsync(command.EmpresaId, command.ProdutoId, variacao);

        await ValidarSkuAsync(command.EmpresaId, command.Sku, command.VariacaoId);
        ValidarCodigoBarras(command.CodigoBarras);

        variacao.Nome = command.Nome.Trim();
        variacao.Cor = Normalizar(command.Cor);
        variacao.Tamanho = Normalizar(command.Tamanho);
        variacao.DescricaoComercial = Normalizar(command.DescricaoComercial);
        variacao.Sku = string.IsNullOrWhiteSpace(command.Sku) ? null : CodigoSku.From(command.Sku.Trim());
        variacao.CodigoBarras = Normalizar(command.CodigoBarras);
        variacao.AtributosJson = command.AtributosJson;
        variacao.DimensoesPadrao = command.DimensoesPadrao.ToValueObjectOrNull();
        variacao.Ativa = command.Ativa;
        variacao.AlteradoEm = DateTime.UtcNow;

        await produtoVariacaoRepository.UpdateAsync(variacao);
        await unitOfWork.CommitAsync();
        await produtoCacheInvalidator.InvalidarSaldoAsync(command.EmpresaId, [command.ProdutoId]);

        logger.LogInformation("Variacao {VariacaoId} atualizada com sucesso.", command.VariacaoId);

        return Map(variacao);
    }

    public async Task RemoverAsync(Guid empresaId, Guid produtoId, Guid variacaoId)
    {
        logger.LogInformation("Removendo variacao {VariacaoId} do produto {ProdutoId}. EmpresaId: {EmpresaId}.", variacaoId, produtoId, empresaId);

        _ = await ValidarProdutoAtivoAsync(empresaId, produtoId);

        var variacao = await produtoVariacaoRepository.GetByIdAsync(empresaId, produtoId, variacaoId)
            ?? throw new UseCaseValidationException("Variacao nao encontrada.");

        await EnsurePodeInativarAsync(empresaId, produtoId, variacao);

        InativacaoDeVariacao.Inativar(variacao, DateTime.UtcNow);
        await produtoVariacaoRepository.UpdateAsync(variacao);
        await unitOfWork.CommitAsync();
        await produtoCacheInvalidator.InvalidarSaldoAsync(empresaId, [produtoId]);

        logger.LogInformation("Variacao {VariacaoId} inativada com sucesso.", variacaoId);
    }

    public async Task RestaurarVariacaoAsync(Guid empresaId, Guid produtoId, Guid variacaoId)
    {
        logger.LogInformation("Restaurando variacao {VariacaoId} do produto {ProdutoId}. EmpresaId: {EmpresaId}.", variacaoId, produtoId, empresaId);

        var variacao = await produtoVariacaoRepository.GetByIdAsync(empresaId, produtoId, variacaoId)
            ?? throw new UseCaseValidationException("Variacao nao encontrada.");

        // #4143: inativa não prende o SKU, que pode ter sido tomado.
        await ValidarSkuAsync(empresaId, variacao.Sku?.Value, variacaoId);

        variacao.Ativa = true;
        variacao.AlteradoEm = DateTime.UtcNow;
        await produtoVariacaoRepository.UpdateAsync(variacao);
        await unitOfWork.CommitAsync();
        await produtoCacheInvalidator.InvalidarSaldoAsync(empresaId, [produtoId]);

        logger.LogInformation("Variacao {VariacaoId} restaurada com sucesso.", variacaoId);
    }

    private Task EnsurePodeInativarAsync(Guid empresaId, Guid produtoId, ProdutoVariacao variacao) =>
        InativacaoDeVariacao.EnsurePodeInativarAsync(itemEstoqueRepository, cardapioItemRepository,
            empresaId, produtoId, variacao, "Nao e permitido inativar variacao com estoque disponivel.");

    private async Task<Produto> ValidarProdutoAtivoAsync(Guid empresaId, Guid produtoId)
    {
        UseCaseGuards.EnsureEmpresaId(empresaId);
        if (produtoId == Guid.Empty) throw new UseCaseValidationException("ProdutoId é obrigatório.");

        var produto = await produtoRepository.GetByIdAsync(empresaId, produtoId)
            ?? throw new UseCaseValidationException("Produto nao encontrado.");

        if (produto.Status != StatusProduto.Ativo)
            throw new ProdutoInativoException(produtoId);

        return produto;
    }

    private async Task ValidarSkuAsync(Guid empresaId, string? sku, Guid? ignoreVariacaoId)
    {
        if (string.IsNullOrWhiteSpace(sku))
            return;

        sku = sku.Trim();
        if (await produtoRepository.ExistsSkuBaseAsync(empresaId, sku) ||
            await produtoVariacaoRepository.ExistsSkuAsync(empresaId, sku, ignoreVariacaoId))
        {
            throw new UseCaseValidationException("SKU duplicado para esta empresa.");
        }
    }

    private static void ValidarCodigoBarras(string? codigoBarras)
    {
        if (string.IsNullOrWhiteSpace(codigoBarras))
            return;

        try { _ = Gtin.Parse(codigoBarras.Trim()); }
        catch (ArgumentException ex) { throw new UseCaseValidationException(ex.Message); }
    }

    private static VariacaoProdutoResult Map(ProdutoVariacao variacao) =>
        new(
            variacao.Id,
            variacao.ProdutoId,
            variacao.Nome,
            variacao.Cor,
            variacao.Tamanho,
            variacao.Sku?.Value,
            variacao.Ativa);

    private static string? Normalizar(string? valor) =>
        string.IsNullOrWhiteSpace(valor) ? null : valor.Trim();
}
