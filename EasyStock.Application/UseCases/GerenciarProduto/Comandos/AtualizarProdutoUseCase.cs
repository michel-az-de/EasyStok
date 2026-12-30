using System.Text.Json;
using EasyStock.Application.UseCases.GerenciarVariacaoProduto;
using EasyStock.Application.Validators;
using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Domain.ValueObjects;

namespace EasyStock.Application.UseCases.GerenciarProduto.Comandos;

/// <summary>
/// Comando: atualiza um produto existente. Orquestra mudancas em:
/// - Campos basicos (nome, marca, tipo, dimensoes, custo, preco, margem, status, observacao)
/// - Categoria e subcategoria (com validacao de hierarquia)
/// - SKU base e codigo de barras (com check de duplicidade)
/// - Caracteristicas e embalagens (delete-and-recreate batch)
/// - Variacoes reconciliadas com as gravadas, mantendo o Id (<see cref="ReconciliacaoDeVariacoes"/>)
/// - Auditoria de alteracoes (ProdutoAlteracao com mudancas em JSON)
/// - Invalidacao de cache de relacionadas
///
/// Inclui gating: produto so pode ficar Ativo se tiver preco de venda > 0
/// (auditoria QA 2026-05-16 — produto Ativo sem preco virava vendido como R$0).
///
/// Extraido do god-UseCase <c>GerenciarProdutoUseCase</c> (F9b — o maior dos 4).
/// O facade continua expondo <c>AtualizarAsync</c> via delegacao, preservando
/// contrato publico (R8).
/// </summary>
public sealed class AtualizarProdutoUseCase(
    IProdutoRepository produtoRepository,
    ICategoriaRepository categoriaRepository,
    IProdutoVariacaoRepository produtoVariacaoRepository,
    IProdutoCaracteristicaRepository caracteristicaRepository,
    IProdutoEmbalagemRepository embalagemRepository,
    IUnitOfWork unitOfWork,
    IItemEstoqueRepository itemEstoqueRepository,
    ICardapioItemRepository cardapioItemRepository,
    ICacheService? cacheService = null,
    IProdutoAlteracaoRepository? alteracaoRepository = null,
    IPedidoRepository? pedidoRepository = null)
{
    public async Task ExecuteAsync(AtualizarProdutoCommand command)
    {
        ValidarComando(command);

        // SYNC-5 (#2318): o xmin (RowVersion) so entra no UPDATE com o produto rastreado; AsNoTracking zerava a versao e dava 409 sempre.
        var produto = await produtoRepository.GetByIdParaAtualizarAsync(command.EmpresaId, command.ProdutoId)
            ?? throw new UseCaseValidationException("Produto nao encontrado.");

        var antes = EstadoAuditado.De(produto);

        // PROD-02 (on-change): teto de preco/custo validado SO quando o valor muda — preserva
        // registro legado acima do teto intocado, mas barra fat-finger novo na edicao.
        if (command.PrecoReferencia != antes.Preco)
            LimitesProduto.EnsurePreco(command.PrecoReferencia, "Preço de referência");
        if (command.CustoReferencia != antes.Custo)
            LimitesProduto.EnsurePreco(command.CustoReferencia, "Custo de referência");

        await ValidarCategoriaAsync(command);
        await AplicarSkuBaseAsync(command, produto);
        await ValidarCodigoBarrasENomeAsync(command);

        // #2737: inativar por escolha da pessoa passa pela guarda do Remover. O gate de preco em AplicarCampos nao passa por ela.
        if (antes.Status == StatusProduto.Ativo && command.Status == StatusProduto.Inativo)
            await RemoverProdutoUseCase.EnsurePodeInativarAsync(
                command.EmpresaId, command.ProdutoId, itemEstoqueRepository, pedidoRepository);

        AplicarCampos(command, produto, antes.Custo);

        // Tudo que recusa a edicao roda antes da transacao (#927).
        if (command.Embalagens is not null && command.Embalagens.Count(e => e.Padrao) > 1)
            throw new UseCaseValidationException("Somente uma embalagem pode ser marcada como padrao.");
        ValidarTamanhoDasVariacoes(command);
        await ValidarSkusDasVariacoesAsync(command);
        await ValidarVariacaoDasCaracteristicasAsync(command);
        var variacoes = await PlanejarVariacoesAsync(command);

        // Transacao unica (#927): os DELETEs de caracteristicas e embalagens sao imediatos (ExecuteDelete)
        // e sem ela ficariam gravados mesmo se o resto falhasse. Sem retentativa: repetir o bloco criaria de novo as linhas novas.
        await unitOfWork.ExecuteInTransactionSemRetryAsync(async _ =>
        {
            await produtoRepository.UpdateAsync(produto);
            await SubstituirCaracteristicasAsync(command);
            await SubstituirEmbalagensAsync(command);
            await GravarVariacoesAsync(command, variacoes);
            return await unitOfWork.CommitAsync();
        });

        await RegistrarAlteracaoAsync(command, produto, antes);

        if (cacheService is not null)
            await cacheService.RemoveAsync(CacheKeys.ProdutoRelacionadas(command.EmpresaId, command.ProdutoId));
    }

    private static void ValidarComando(AtualizarProdutoCommand command)
    {
        UseCaseGuards.EnsureEmpresaId(command.EmpresaId);
        UseCaseGuards.EnsureNotEmpty(command.ProdutoId, "ProdutoId");
        if (command.CategoriaId == Guid.Empty) throw new UseCaseValidationException("CategoriaId é obrigatório.");
        if (string.IsNullOrWhiteSpace(command.Nome)) throw new UseCaseValidationException("Nome do produto é obrigatório.");
        UseCaseGuards.EnsureSemTagsHtml(command.Nome, "Nome do produto");
        // BUG-04 (QA v1.10 #674, refs #526): mesma guarda de tags HTML na DescricaoBase, na edicao.
        if (!string.IsNullOrWhiteSpace(command.DescricaoBase))
            UseCaseGuards.EnsureSemTagsHtml(command.DescricaoBase, "Descrição do produto");
    }

    private async Task ValidarCategoriaAsync(AtualizarProdutoCommand command)
    {
        _ = await categoriaRepository.GetByIdAsync(command.EmpresaId, command.CategoriaId)
            ?? throw new UseCaseValidationException("Categoria nao encontrada.");

        if (command.SubcategoriaId.HasValue)
        {
            var subcategoria = await categoriaRepository.GetByIdAsync(command.EmpresaId, command.SubcategoriaId.Value)
                ?? throw new UseCaseValidationException("Subcategoria nao encontrada.");
            if (subcategoria.CategoriaPaiId != command.CategoriaId)
                throw new UseCaseValidationException("A subcategoria nao pertence a categoria informada.");
        }
    }

    private async Task AplicarSkuBaseAsync(AtualizarProdutoCommand command, Produto produto)
    {
        // #2606: variacoes enviadas tomam o lugar das do produto; as atuais nao contam como colisao.
        Guid? produtoIgnorado = command.Variacoes is not null ? command.ProdutoId : null;

        if (!string.IsNullOrWhiteSpace(command.SkuBase))
        {
            var skuBase = command.SkuBase.Trim();
            if (await produtoRepository.ExistsSkuBaseAsync(command.EmpresaId, skuBase, command.ProdutoId) ||
                await produtoVariacaoRepository.ExistsSkuAsync(command.EmpresaId, skuBase, null, produtoIgnorado))
            {
                throw new UseCaseValidationException("SKU duplicado para esta empresa.");
            }

            produto.SkuBase = CodigoSku.From(skuBase);
        }
        else
        {
            produto.SkuBase = null;
        }
    }

    private async Task ValidarCodigoBarrasENomeAsync(AtualizarProdutoCommand command)
    {
        if (!string.IsNullOrWhiteSpace(command.CodigoBarras))
        {
            var codigoBarras = command.CodigoBarras.Trim();
            try { _ = Gtin.Parse(codigoBarras); }
            catch (ArgumentException ex) { throw new UseCaseValidationException(ex.Message); }
            if (await produtoRepository.ExistsCodigoBarrasAsync(command.EmpresaId, codigoBarras, command.ProdutoId))
            {
                throw new UseCaseValidationException("Código de barras (EAN) duplicado para esta empresa.");
            }
        }

        if (!string.IsNullOrWhiteSpace(command.Nome))
        {
            var nome = command.Nome.Trim();
            if (await produtoRepository.ExistsNomeAsync(command.EmpresaId, nome, command.ProdutoId))
            {
                throw new UseCaseValidationException("Nome de produto duplicado para esta empresa.");
            }
        }
    }

    private static void AplicarCampos(AtualizarProdutoCommand command, Produto produto, decimal? custoAntes)
    {
        produto.CategoriaId = command.CategoriaId;
        produto.SubcategoriaId = command.SubcategoriaId;
        produto.Nome = command.Nome.Trim();
        produto.DescricaoBase = Normalizar(command.DescricaoBase);
        produto.Marca = Normalizar(command.Marca);
        produto.Tipo = command.Tipo;
        produto.TipoEmbalagem = command.TipoEmbalagem; // C2 (RDC 727/2022)
        produto.CodigoBarras = Normalizar(command.CodigoBarras);
        produto.ControlaValidade = command.ControlaValidade;
        produto.Dimensoes = command.Dimensoes.ToValueObjectOrNull();
        produto.CustoReferencia = command.CustoReferencia.HasValue ? Dinheiro.FromDecimal(command.CustoReferencia.Value) : null;
        // #2401: custo editado não pode deixar o de 6 casas velho: a ficha (CustoDaFicha) o prefere.
        if (command.CustoReferencia != custoAntes)
        {
            if (produto.EhInsumo) produto.DefinirCustoDoInsumo(command.CustoReferencia);
            else produto.CustoUnitarioInsumo = null;
        }
        produto.PrecoReferencia = command.PrecoReferencia.HasValue ? Dinheiro.FromDecimal(command.PrecoReferencia.Value) : null;
        produto.MargemEstimada = command.MargemEstimada;
        // Preserva ficha tecnica quando o command omite AtributosJson. Form.cshtml de
        // produtos nao carrega/devolve esse campo — sem este guard, qualquer edicao via
        // Form zerava a ficha cadastrada via PUT /api/produtos/{id}/ficha-tecnica.
        if (command.AtributosJson != null)
            produto.AtributosJson = command.AtributosJson;
        // Gating: nao deixa Ativo sem preco de venda. Antes o usuario podia salvar
        // produto Ativo sem preco e ele aparecia na vitrine como "Definir preco →"
        // mas vendavel — gerava pedido com R$0 (auditoria QA 2026-05-16).
        // Insumo e isento: nao se vende, e o status Inativo faz a producao pular a baixa dele (#2606).
        var precoValido = command.PrecoReferencia.HasValue && command.PrecoReferencia.Value > 0;
        produto.Status = (command.Status == StatusProduto.Ativo && !precoValido && !produto.EhInsumo)
            ? StatusProduto.Inativo
            : command.Status;
        produto.ObservacaoInterna = command.ObservacaoInterna;
        produto.AlteradoPor = command.UsuarioId != Guid.Empty ? command.UsuarioId : null;
        produto.AlteradoEm = DateTime.UtcNow;
    }

    // #4143: limites das colunas (ProdutoVariacaoConfiguration); estourar no banco daria 500.
    private static void ValidarTamanhoDasVariacoes(AtualizarProdutoCommand command)
    {
        foreach (var variacao in command.Variacoes ?? [])
        {
            UseCaseGuards.EnsureTamanhoMaximo(variacao.Nome, 120, "Nome da variação");
            UseCaseGuards.EnsureTamanhoMaximo(variacao.Cor, 60, "Cor da variação");
            UseCaseGuards.EnsureTamanhoMaximo(variacao.Tamanho, 60, "Tamanho da variação");
            UseCaseGuards.EnsureTamanhoMaximo(variacao.Sku, 100, "SKU da variação");
            UseCaseGuards.EnsureTamanhoMaximo(variacao.CodigoBarras, 100, "Código de barras da variação");
        }
    }

    private async Task ValidarVariacaoDasCaracteristicasAsync(AtualizarProdutoCommand command)
    {
        var apontadas = command.Caracteristicas?.Select(c => c.VariacaoId).OfType<Guid>().ToList();
        if (apontadas is not { Count: > 0 }) return;

        var gravadas = await produtoVariacaoRepository.GetByProdutoAsync(command.EmpresaId, command.ProdutoId);
        if (apontadas.Except(gravadas.Select(v => v.Id)).Any())
            throw new UseCaseValidationException("Variação não encontrada neste produto.");
    }

    private async Task ValidarSkusDasVariacoesAsync(AtualizarProdutoCommand command)
    {
        if (command.Variacoes is null) return;

        foreach (var variacao in command.Variacoes)
            if (!string.IsNullOrWhiteSpace(variacao.Sku))
                _ = CodigoSku.From(variacao.Sku); // valida o formato do SKU antes de gravar

        // #2606: mesma checagem do cadastro (duplicado no comando, igual ao SKU base, ja usado por outro produto).
        var skus = command.Variacoes
            .Select(v => v.Sku?.Trim())
            .Where(sku => !string.IsNullOrWhiteSpace(sku))
            .Select(sku => sku!.ToUpperInvariant())
            .ToArray();

        if (skus.Length != skus.Distinct().Count())
            throw new UseCaseValidationException("Nao e permitido cadastrar variacoes com o mesmo SKU.");

        if (!string.IsNullOrWhiteSpace(command.SkuBase) &&
            skus.Contains(command.SkuBase.Trim().ToUpperInvariant()))
            throw new UseCaseValidationException("SKU base do produto nao pode ser igual ao SKU de uma variacao.");

        foreach (var skuVariacao in command.Variacoes
                     .Where(v => v.Ativa) // inativa não prende o SKU (#4143)
                     .Select(v => v.Sku?.Trim())
                     .Where(sku => !string.IsNullOrWhiteSpace(sku))
                     .Cast<string>())
        {
            if (await produtoRepository.ExistsSkuBaseAsync(command.EmpresaId, skuVariacao, command.ProdutoId) ||
                await produtoVariacaoRepository.ExistsSkuAsync(command.EmpresaId, skuVariacao, null, command.ProdutoId))
                throw new UseCaseValidationException("SKU duplicado para esta empresa.");
        }
    }

    // #4143: quem sai da lista ou perde o Ativa segue a regra da exclusao avulsa, e a recusa vem antes de qualquer gravacao.
    private async Task<PlanoDeVariacoes?> PlanejarVariacoesAsync(AtualizarProdutoCommand command)
    {
        if (command.Variacoes is null) return null;

        var gravadas = await produtoVariacaoRepository.GetByProdutoAsync(command.EmpresaId, command.ProdutoId);
        var plano = ReconciliacaoDeVariacoes.Planejar(gravadas, command.Variacoes.ToList());
        var desmarcadas = plano.Enviadas.Where(p => p.Atual is { Ativa: true } && !p.Enviada.Ativa).Select(p => p.Atual!);
        foreach (var variacao in plano.Removidas.Concat(desmarcadas))
            await InativacaoDeVariacao.EnsurePodeInativarAsync(
                itemEstoqueRepository, cardapioItemRepository, command.EmpresaId, command.ProdutoId, variacao,
                $"Não é permitido inativar a variação \"{variacao.Nome}\" com estoque disponível.");
        return plano;
    }

    private async Task SubstituirCaracteristicasAsync(AtualizarProdutoCommand command)
    {
        if (command.Caracteristicas is null) return;

        await caracteristicaRepository.DeleteByProdutoAsync(command.EmpresaId, command.ProdutoId);

        var agora = DateTime.UtcNow;
        foreach (var input in command.Caracteristicas)
        {
            await caracteristicaRepository.InsertAsync(new ProdutoCaracteristica
            {
                Id = Guid.NewGuid(),
                EmpresaId = command.EmpresaId,
                ProdutoId = command.ProdutoId,
                Nome = input.Nome.Trim(),
                Descricao = input.Descricao?.Trim(),
                QuantidadeReferencia = input.QuantidadeReferencia,
                VariacaoPadrao = input.VariacaoPadrao?.Trim(),
                VariacaoId = input.VariacaoId,
                OrdemExibicao = input.OrdemExibicao,
                CriadoEm = agora,
                AlteradoEm = agora
            });
        }
    }

    private async Task SubstituirEmbalagensAsync(AtualizarProdutoCommand command)
    {
        if (command.Embalagens is null) return;

        await embalagemRepository.DeleteByProdutoAsync(command.EmpresaId, command.ProdutoId);

        var agora = DateTime.UtcNow;
        foreach (var input in command.Embalagens)
        {
            await embalagemRepository.InsertAsync(new ProdutoEmbalagem
            {
                Id = Guid.NewGuid(),
                EmpresaId = command.EmpresaId,
                ProdutoId = command.ProdutoId,
                Nome = input.Nome.Trim(),
                Descricao = input.Descricao?.Trim(),
                Dimensoes = input.Dimensoes.ToValueObjectOrNull(),
                Padrao = input.Padrao,
                CriadoEm = agora,
                AlteradoEm = agora
            });
        }
    }

    private async Task GravarVariacoesAsync(AtualizarProdutoCommand command, PlanoDeVariacoes? plano)
    {
        if (plano is null) return;

        var agora = DateTime.UtcNow;
        foreach (var (enviada, atual) in plano.Enviadas)
        {
            if (atual is not null)
            {
                await produtoVariacaoRepository.UpdateAsync(ReconciliacaoDeVariacoes.Preencher(atual, enviada, agora));
                continue;
            }

            var nova = new ProdutoVariacao
            {
                Id = Guid.NewGuid(),
                EmpresaId = command.EmpresaId,
                ProdutoId = command.ProdutoId,
                CriadoEm = agora
            };
            await produtoVariacaoRepository.InsertAsync(ReconciliacaoDeVariacoes.Preencher(nova, enviada, agora));
        }

        foreach (var removida in plano.Removidas)
        {
            InativacaoDeVariacao.Inativar(removida, agora);
            await produtoVariacaoRepository.UpdateAsync(removida);
        }
    }

    private async Task RegistrarAlteracaoAsync(AtualizarProdutoCommand command, Produto produto, EstadoAuditado antes)
    {
        if (alteracaoRepository is null || command.UsuarioId == Guid.Empty) return;

        var mudancas = new List<object>();
        if (produto.Nome != antes.Nome)
            mudancas.Add(new { campo = "Nome", de = antes.Nome, para = produto.Nome });
        if (produto.Marca != antes.Marca)
            mudancas.Add(new { campo = "Marca", de = antes.Marca, para = produto.Marca });
        if (produto.Status != antes.Status)
            mudancas.Add(new { campo = "Status", de = antes.Status.ToString(), para = produto.Status.ToString() });
        if (produto.PrecoReferencia?.Valor != antes.Preco)
            mudancas.Add(new { campo = "Preço", de = antes.Preco, para = produto.PrecoReferencia?.Valor });
        if (produto.CustoReferencia?.Valor != antes.Custo)
            mudancas.Add(new { campo = "Custo", de = antes.Custo, para = produto.CustoReferencia?.Valor });
        if (produto.MargemEstimada != antes.Margem)
            mudancas.Add(new { campo = "Margem", de = antes.Margem, para = produto.MargemEstimada });
        if (produto.DescricaoBase != antes.Descricao)
            mudancas.Add(new { campo = "Descrição", de = antes.Descricao, para = produto.DescricaoBase });
        if (produto.SkuBase?.Value != antes.Sku)
            mudancas.Add(new { campo = "SKU", de = antes.Sku, para = produto.SkuBase?.Value });
        if (produto.CodigoBarras != antes.CodigoBarras)
            mudancas.Add(new { campo = "Código de barras", de = antes.CodigoBarras, para = produto.CodigoBarras });
        if (produto.ObservacaoInterna != antes.Observacao)
            mudancas.Add(new { campo = "Observação interna", de = antes.Observacao, para = produto.ObservacaoInterna });

        if (mudancas.Count > 0)
        {
            await alteracaoRepository.AddAsync(new ProdutoAlteracao
            {
                Id = Guid.NewGuid(),
                EmpresaId = command.EmpresaId,
                ProdutoId = command.ProdutoId,
                UsuarioId = command.UsuarioId,
                Acao = "atualizado",
                AlteracoesJson = JsonSerializer.Serialize(mudancas),
                Motivo = string.IsNullOrWhiteSpace(command.Motivo) ? null : command.Motivo.Trim(),
                Observacao = string.IsNullOrWhiteSpace(command.Observacao) ? null : command.Observacao.Trim(),
                AlteradoEm = DateTime.UtcNow
            });
            await unitOfWork.CommitAsync();
        }
    }

    private static string? Normalizar(string? valor) =>
        string.IsNullOrWhiteSpace(valor) ? null : valor.Trim();

    private sealed record EstadoAuditado(
        string Nome, string? Marca, StatusProduto Status, decimal? Preco, decimal? Custo, decimal? Margem,
        string? Descricao, string? Sku, string? CodigoBarras, string? Observacao)
    {
        public static EstadoAuditado De(Produto p) => new(
            p.Nome, p.Marca, p.Status, p.PrecoReferencia?.Valor, p.CustoReferencia?.Valor, p.MargemEstimada,
            p.DescricaoBase, p.SkuBase?.Value, p.CodigoBarras, p.ObservacaoInterna);
    }
}
