using EasyStock.Domain.Specifications;
using EasyStock.Application.Common;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Domain.Defaults;
using EasyStock.Infra.Postgre.Data;

namespace EasyStock.Infra.Postgre.Repositories
{
    public sealed class ItemEstoqueRepository(EasyStockDbContext dbContext)
        : IItemEstoqueRepository
    {
        private const decimal FallbackMargemPrecoSugerido = OperacionalDefaults.FallbackMargemPrecoSugerido;
        public Task<ItemEstoque?> GetByIdAsync(Guid id) =>
            dbContext.ItensEstoque.FirstOrDefaultAsync(i => i.Id == id);

        public Task<ItemEstoque?> GetByIdAsync(Guid empresaId, Guid id) =>
            dbContext.ItensEstoque
                .AsNoTracking()
                .FirstOrDefaultAsync(i => i.EmpresaId == empresaId && i.Id == id);

        /// <summary>
        /// FOR UPDATE garante que o registro fique locked até o final da
        /// transação. Usar quando o caller vai modificar (ex: saída via
        /// ItemEstoqueId direto). Sem isso, dois usuários podem ler 5
        /// unidades, ambos validar, e ambos descontar — saldo negativo.
        /// </summary>
        public async Task<ItemEstoque?> GetByIdComLockAsync(Guid empresaId, Guid id)
        {
            // SELECT *, xmin: itens_estoque mapeia xmin (system column) como token de
            // concorrencia; FirstOrDefaultAsync compoe o FromSqlRaw em subquery e o
            // SELECT * nao expoe xmin -> EF gera e.xmin e estoura 42703.
            var sql = "SELECT *, xmin FROM itens_estoque WHERE \"EmpresaId\" = {0} AND \"Id\" = {1} FOR UPDATE";
            // IgnoreQueryFilters: a SQL raw JA filtra por "EmpresaId" = {0}, entao o
            // isolamento de tenant esta preservado pelo proprio SQL. O global query
            // filter do EF (EmpresaId == CurrentTenantId) so seria redundante aqui,
            // mas envolve a query em subselect ("SELECT * FROM (raw) sub WHERE ...")
            // — defesa-em-profundidade para nao perder ORDER BY/FOR UPDATE semantics
            // se a query evoluir. Cross-tenant continua bloqueado pelo WHERE literal.
            return await dbContext.ItensEstoque
                .FromSqlRaw(sql, empresaId, id)
                .IgnoreQueryFilters()
                .FirstOrDefaultAsync();
        }

        public async Task<IEnumerable<ItemEstoque>> SearchAsync(Guid empresaId, string termo, int maxResults = 100)
        {
            termo = termo.Trim();
            if (string.IsNullOrWhiteSpace(termo)) return [];

            var pattern = PadraoILike.Contendo(termo);

            return await dbContext.ItensEstoque
                .AsNoTracking()
                .Where(i => i.EmpresaId == empresaId &&
                    ((i.CodigoInterno != null && EF.Functions.ILike(i.CodigoInterno, pattern, PadraoILike.Escape)) ||
                     (i.CodigoMarketplace != null && EF.Functions.ILike(i.CodigoMarketplace, pattern, PadraoILike.Escape)) ||
                     (i.ChavePesquisa != null && EF.Functions.ILike(i.ChavePesquisa, pattern, PadraoILike.Escape)) ||
                     (i.VariacaoDescricao != null && EF.Functions.ILike(i.VariacaoDescricao, pattern, PadraoILike.Escape)) ||
                     (i.Cor != null && EF.Functions.ILike(i.Cor, pattern, PadraoILike.Escape)) ||
                     (i.Tamanho != null && EF.Functions.ILike(i.Tamanho, pattern, PadraoILike.Escape)) ||
                     (i.DescricaoAnuncio != null && EF.Functions.ILike(i.DescricaoAnuncio, pattern, PadraoILike.Escape))))
                .OrderBy(i => i.ChavePesquisa)
                .ThenBy(i => i.Id)
                .Take(maxResults)
                .ToListAsync();
        }

        public async Task<(IEnumerable<ItemEstoque> Items, int TotalCount)> GetProximoVencimentoAsync(Guid empresaId, int dias, int page = 1, int pageSize = 20, Guid? lojaId = null, bool incluirVencidos = true)
        {
            var cutoff = DateTime.UtcNow.AddDays(dias);
            var query = dbContext.ItensEstoque
                .AsNoTracking()
                .Where(i => i.EmpresaId == empresaId && (decimal)i.QuantidadeAtual > 0
                    && i.ValidadeEm != null && (DateTime?)i.ValidadeEm <= cutoff);

            if (!incluirVencidos)
            {
                var hoje = HorarioBrasil.HojeInstanteUtc();
                query = query.Where(i => (DateTime?)i.ValidadeEm >= hoje);
            }

            if (lojaId.HasValue)
                query = query.Where(EstoqueDaLoja.Pertence(lojaId));

            var totalCount = await query.CountAsync();
            var items = await query
                .Include(i => i.Produto)
                .OrderBy(i => (DateTime?)i.ValidadeEm)
                .ThenBy(i => i.Id)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .ToListAsync();

            return (items, totalCount);
        }

        public async Task<(IEnumerable<ItemEstoque> Items, int TotalCount)> GetItensParadosAsync(Guid empresaId, int diasSemMovimento, int page = 1, int pageSize = 20, Guid? lojaId = null)
        {
            var cutoff = DateTime.UtcNow.AddDays(-diasSemMovimento);
            var query = dbContext.ItensEstoque
                .AsNoTracking()
                .Where(i => i.EmpresaId == empresaId && (decimal)i.QuantidadeAtual > 0
                    && (i.UltimaMovimentacaoEm ?? i.EntradaEm) < cutoff);

            if (lojaId.HasValue)
                query = query.Where(EstoqueDaLoja.Pertence(lojaId));

            var totalCount = await query.CountAsync();
            var items = await query
                .Include(i => i.Produto)
                .OrderBy(i => i.UltimaMovimentacaoEm ?? i.EntradaEm)
                .ThenBy(i => i.Id)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .ToListAsync();

            return (items, totalCount);
        }

        public async Task<(IEnumerable<ItemEstoque> Items, int TotalCount)> GetItensEstoquePaginadosAsync(Guid empresaId, int page = 1, int pageSize = 20, string? status = null, Guid? categoriaId = null, string? termo = null, Guid? lojaId = null)
        {
            var query = dbContext.ItensEstoque
                .AsNoTracking()
                .Where(i => i.EmpresaId == empresaId);

            if (lojaId.HasValue)
                query = query.Where(EstoqueDaLoja.Pertence(lojaId));

            var vencendo = IsFiltroVencendo(status);
            if (vencendo)
                query = AplicarFiltroVencendo(query);
            else
            {
                var statusEnum = NormalizarStatusFiltro(status);
                // BUG-05 (QA v1.10 #674): "critico" inclui Esgotado (qty 0 e o caso mais critico de
                // reposicao e nao tem chip proprio). Alinha lista E contadores com a contagem
                // "estoque critico" do dashboard (DashboardAnalyticsQueries conta Critical+Esgotado).
                if (statusEnum == StatusItemEstoque.Critical)
                    query = query.Where(i => i.Status == StatusItemEstoque.Critical || i.Status == StatusItemEstoque.Esgotado);
                else if (statusEnum.HasValue)
                    query = query.Where(i => i.Status == statusEnum.Value);
            }

            if (categoriaId.HasValue)
                query = query.Where(i => i.Produto != null && i.Produto.CategoriaId == categoriaId.Value);

            if (!string.IsNullOrWhiteSpace(termo))
                query = AplicarFiltroBusca(query, termo);

            var totalCount = await query.CountAsync();
            var comInclude = query
                .Include(i => i.Produto)
                .Include(i => i.ProdutoVariacao);

            // Filtro "Vencendo" usa FEFO (o que vence primeiro no topo, mais acionavel);
            // os demais filtros mantem a ordem padrao por entrada mais recente.
            // ThenBy(Id) garante ordem deterministica entre paginas quando ha lotes
            // irmaos com a mesma EntradaEm/ValidadeEm (ex.: varios lotes do mesmo SKU
            // numa busca paginada) — alinhado a SearchAsync (#454).
            var ordenada = vencendo
                ? comInclude.OrderBy(i => (DateTime?)i.ValidadeEm).ThenBy(i => i.Id)
                : comInclude.OrderByDescending(i => i.EntradaEm).ThenBy(i => i.Id);

            var items = await ordenada
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .ToListAsync();

            return (items, totalCount);
        }

        public async Task<(int Cadastrados, int ComSaldo)> GetContadoresEstoqueAsync(Guid empresaId, string? status = null, Guid? categoriaId = null, Guid? lojaId = null)
        {
            var query = dbContext.ItensEstoque
                .AsNoTracking()
                .Where(i => i.EmpresaId == empresaId);

            if (lojaId.HasValue)
                query = query.Where(EstoqueDaLoja.Pertence(lojaId));

            if (IsFiltroVencendo(status))
                query = AplicarFiltroVencendo(query);
            else
            {
                var statusEnum = NormalizarStatusFiltro(status);
                // BUG-05 (QA v1.10 #674): "critico" inclui Esgotado (qty 0 e o caso mais critico de
                // reposicao e nao tem chip proprio). Alinha lista E contadores com a contagem
                // "estoque critico" do dashboard (DashboardAnalyticsQueries conta Critical+Esgotado).
                if (statusEnum == StatusItemEstoque.Critical)
                    query = query.Where(i => i.Status == StatusItemEstoque.Critical || i.Status == StatusItemEstoque.Esgotado);
                else if (statusEnum.HasValue)
                    query = query.Where(i => i.Status == statusEnum.Value);
            }

            if (categoriaId.HasValue)
                query = query.Where(i => i.Produto != null && i.Produto.CategoriaId == categoriaId.Value);

            var cadastrados = await query.CountAsync();
            var comSaldo = await query.CountAsync(i => (decimal)i.QuantidadeAtual > 0);
            return (cadastrados, comSaldo);
        }

        // Busca textual da listagem de estoque (#454): casa o termo contra a chave
        // de pesquisa denormalizada (que ja embute SKU base, lote, nome e codigo de
        // barras), o codigo interno do lote e, via Produto, nome/codigo de barras e o
        // SKU base exato. ILike e case-insensitive no Postgres; o SKU exato segue o
        // padrao de ProdutoRepository.SearchAsync (VO comparado por igualdade, com
        // try/catch porque CodigoSku.From rejeita termos com espaco/caractere invalido).
        private static IQueryable<ItemEstoque> AplicarFiltroBusca(IQueryable<ItemEstoque> query, string termo)
        {
            var t = termo.Trim();
            var pattern = PadraoILike.Contendo(t);

            EasyStock.Domain.ValueObjects.CodigoSku? skuExato = null;
            try { skuExato = EasyStock.Domain.ValueObjects.CodigoSku.From(t); }
            catch (ArgumentException) { /* termo nao e um SKU valido (espaco/caractere) — ignora o ramo de SKU exato */ }

            return query.Where(i =>
                (i.ChavePesquisa != null && EF.Functions.ILike(i.ChavePesquisa, pattern, PadraoILike.Escape)) ||
                (i.CodigoInterno != null && EF.Functions.ILike(i.CodigoInterno, pattern, PadraoILike.Escape)) ||
                (i.Produto != null &&
                    (EF.Functions.ILike(i.Produto.Nome, pattern, PadraoILike.Escape) ||
                     (i.Produto.CodigoBarras != null && EF.Functions.ILike(i.Produto.CodigoBarras, pattern, PadraoILike.Escape)) ||
                     (skuExato != null && i.Produto.SkuBase == skuExato))));
        }

        public async Task<(decimal QuantidadeEmEstoque, decimal ValorTotalEstoque, decimal TicketMedioSugerido)> GetResumoEstoqueAsync(Guid empresaId)
        {
            var resumo = await dbContext.ItensEstoque
                .AsNoTracking()
                .Where(i => i.EmpresaId == empresaId && i.Status != StatusItemEstoque.Vencido)
                .Select(i => new
                {
                    Quantidade = (decimal)i.QuantidadeAtual,
                    ValorTotal = ((decimal?)i.PrecoVendaSugerido ?? (decimal)i.CustoUnitario * FallbackMargemPrecoSugerido) * (decimal)i.QuantidadeAtual,
                    PrecoReferencia = (decimal?)i.PrecoVendaSugerido
                        ?? (decimal)i.CustoUnitario * FallbackMargemPrecoSugerido
                })
                .ToListAsync();

            if (resumo.Count == 0)
                return (0, 0m, 0m);

            return (
                resumo.Sum(i => i.Quantidade),
                resumo.Sum(i => i.ValorTotal),
                resumo.Average(i => i.PrecoReferencia));
        }

        public async Task<IReadOnlyCollection<ItemEstoque>> GetByProdutoAsync(Guid empresaId, Guid produtoId) =>
            await dbContext.ItensEstoque
                .AsNoTracking()
                .Include(i => i.Produto)
                .Include(i => i.ProdutoVariacao)
                .Where(i => i.EmpresaId == empresaId && i.ProdutoId == produtoId)
                .OrderByDescending(i => i.EntradaEm)
                .ToListAsync();

        public async Task<IReadOnlyDictionary<Guid, IReadOnlyCollection<ItemEstoque>>> GetByProdutosAsync(
            Guid empresaId, IEnumerable<Guid> produtoIds, Guid? lojaId, CancellationToken ct = default,
            bool apenasComSaldoOuDescoberto = false)
        {
            var ids = produtoIds.Distinct().ToList();
            if (ids.Count == 0)
                return new Dictionary<Guid, IReadOnlyCollection<ItemEstoque>>();

            var query = dbContext.ItensEstoque
                .AsNoTracking()
                .Where(i => i.EmpresaId == empresaId && ids.Contains(i.ProdutoId));

            if (lojaId.HasValue)
                query = query.Where(EstoqueDaLoja.Pertence(lojaId));

            // #1575: lote zerado e sem descoberto soma zero no saldo e no descoberto; fica no banco.
            if (apenasComSaldoOuDescoberto)
                query = query.Where(i => (decimal)i.QuantidadeAtual > 0 || (decimal)i.QuantidadeDescoberta != 0);

            var todos = await query
                .OrderByDescending(i => i.EntradaEm)
                .ToListAsync(ct);

            return todos
                .GroupBy(i => i.ProdutoId)
                .ToDictionary(
                    g => g.Key,
                    g => (IReadOnlyCollection<ItemEstoque>)g.ToList());
        }

        public async Task<IReadOnlyDictionary<Guid, decimal>> GetSaldoDisponivelPorProdutosAsync(
            Guid empresaId, IReadOnlyCollection<Guid> produtoIds, CancellationToken ct = default)
        {
            var ids = produtoIds.Distinct().ToList();
            if (ids.Count == 0)
                return new Dictionary<Guid, decimal>();

            // #1171: caller anonimo (cardapio publico) nao tem tenant no contexto; o filtro
            // global zeraria tudo. Isolamento pelo EmpresaId explicito, vindo do storefront.
            // Vencido fica fora pelo mesmo corte de data civil do FEFO (#983).
            var hoje = HorarioBrasil.HojeInstanteUtc();
            var saldos = await dbContext.ItensEstoque
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Where(i => i.EmpresaId == empresaId
                    && ids.Contains(i.ProdutoId)
                    && (decimal)i.QuantidadeAtual > 0
                    && (i.ValidadeEm == null || (DateTime?)i.ValidadeEm >= hoje))
                .GroupBy(i => i.ProdutoId)
                .Select(g => new { ProdutoId = g.Key, Saldo = g.Sum(i => (decimal)i.QuantidadeAtual) })
                .ToListAsync(ct);

            return saldos.ToDictionary(s => s.ProdutoId, s => s.Saldo);
        }

        public async Task<IReadOnlyCollection<ItemEstoque>> GetLotesDisponiveisParaSaidaAsync(Guid empresaId, Guid produtoId, Guid? produtoVariacaoId, bool fefo = true, bool incluirVencidos = false, Guid? lojaId = null)
        {
            // FOR UPDATE serializa concorrentes — lock adquirido no raw SQL DENTRO da
            // transacao do caller (DbContext.Database.CurrentTransaction). Evita estoque
            // negativo + perda de update sob carga.
            //
            // FEFO/FIFO determinismo: usamos SqlQueryRaw<Guid> pra extrair apenas o ID
            // ordenado pelo raw (Postgres respeita ORDER BY quando a query retorna
            // primitivos). Depois carregamos as entities tracked por ID e reordenamos
            // in-memory na ordem dos IDs (que veio do raw, ja correto).
            //
            // Por que NAO usar dbContext.ItensEstoque.FromSqlRaw direto: EF compoe o raw
            // como subquery ("SELECT * FROM (raw com ORDER BY...) sub") para alimentar
            // o ChangeTracker, e o outer SELECT em Postgres NAO preserva o ORDER BY
            // interno. .AsNoTracking() + .IgnoreQueryFilters() nao impediram o wrap em
            // testes — provedor parece sempre envolver entity sets.
            //
            // FOR UPDATE no raw com SqlQueryRaw<Guid>: o lock e adquirido nas rows
            // selecionadas (lock-level row, escopo da transacao). O reload subsequente
            // via dbContext.ItensEstoque.Where(...) re-le as mesmas rows JA travadas —
            // outros concorrentes esperam o commit. Semantica de serializacao preservada.

            // #983 (D1): sem este filtro, um lote vencido com ValidadeEm mais antigo
            // vinha PRIMEIRO no FEFO e derrubava a transacao inteira ao bater no guard
            // de ItemEstoque.GarantirOperavelParaSaida — mesmo havendo lote valido
            // suficiente logo depois. incluirVencidos=true (naturezas de baixa/descarte)
            // mantem o lote na lista para o caller processar.
            //
            // ValidadeEm e coluna de DATA CIVIL (sempre gravada como meia-noite-UTC da
            // data, via Validade.From(...).Date — ver ItemEstoqueConfiguration): comparar
            // contra HorarioBrasil.HojeInstanteUtc() (00:00Z do dia operacional de
            // Brasilia) e sargavel e usa o indice ix_itens_estoque_empresa_validade.
            var parametros = new List<object> { empresaId, produtoId };

            string variacaoFilter;
            if (produtoVariacaoId.HasValue)
            {
                variacaoFilter = $"AND \"ProdutoVariacaoId\" = {{{parametros.Count}}}";
                parametros.Add(produtoVariacaoId.Value);
            }
            else
            {
                variacaoFilter = "AND \"ProdutoVariacaoId\" IS NULL";
            }

            var filtroVencido = string.Empty;
            if (!incluirVencidos)
            {
                filtroVencido = $"AND (\"ValidadeEm\" IS NULL OR \"ValidadeEm\" >= {{{parametros.Count}}})";
                parametros.Add(HorarioBrasil.HojeInstanteUtc());
            }

            // #2575: com loja, so o lote dela ou sem loja (a mesma regra de EstoqueDaLoja.Pertence).
            var filtroLoja = string.Empty;
            if (lojaId is { } loja && loja != Guid.Empty)
            {
                filtroLoja = $"AND (\"LojaId\" = {{{parametros.Count}}} OR \"LojaId\" IS NULL)";
                parametros.Add(loja);
            }

            var orderBy = fefo
                ? "\"ValidadeEm\" NULLS LAST, \"EntradaEm\", \"CriadoEm\""
                : "\"EntradaEm\", \"CriadoEm\"";

            var sqlIds = $@"
                    SELECT ""Id"" AS ""Value"" FROM itens_estoque
                    WHERE ""EmpresaId"" = {{0}}
                      AND ""ProdutoId"" = {{1}}
                      AND ""QuantidadeAtual"" > 0
                      AND ""Status"" NOT IN ('Bloqueado', 'Descartado')
                      {variacaoFilter}
                      {filtroVencido}
                      {filtroLoja}
                    ORDER BY {orderBy}
                    FOR UPDATE";

            var idsQuery = dbContext.Database.SqlQueryRaw<Guid>(sqlIds, parametros.ToArray());

            var idsOrdenados = await idsQuery.ToListAsync();
            if (idsOrdenados.Count == 0) return Array.Empty<ItemEstoque>();

            // Carrega entities tracked (sem ordem garantida do banco — reorderamos abaixo).
            // IgnoreQueryFilters: raw acima ja filtrou por EmpresaId, e RLS (ADR-0010)
            // protege em camada 2. Cross-tenant impossivel.
            var entities = await dbContext.ItensEstoque
                .IgnoreQueryFilters()
                .Where(i => idsOrdenados.Contains(i.Id))
                .ToListAsync();

            // Reordena pela lista de IDs (que veio do raw com ORDER BY correto).
            var byId = entities.ToDictionary(i => i.Id);
            return idsOrdenados.Select(id => byId[id]).ToList();
        }

        public Task<bool> ExisteEstoqueDoProdutoAsync(Guid empresaId, Guid produtoId) =>
            dbContext.ItensEstoque
                .AsNoTracking()
                .AnyAsync(i => i.EmpresaId == empresaId && i.ProdutoId == produtoId && (decimal)i.QuantidadeAtual > 0);

        public Task<bool> ExisteEstoqueDaVariacaoAsync(Guid empresaId, Guid produtoId, Guid variacaoId) =>
            dbContext.ItensEstoque
                .AsNoTracking()
                .AnyAsync(i => i.EmpresaId == empresaId && i.ProdutoId == produtoId && i.ProdutoVariacaoId == variacaoId && (decimal)i.QuantidadeAtual > 0);

        public Task<ItemEstoque?> GetItemComProdutoAsync(Guid empresaId, Guid id) =>
            dbContext.ItensEstoque
                .AsNoTracking()
                .Include(i => i.Produto)
                .Include(i => i.ProdutoVariacao)
                .FirstOrDefaultAsync(i => i.EmpresaId == empresaId && i.Id == id);

        public Task InsertAsync(ItemEstoque itemEstoque) =>
            dbContext.ItensEstoque.AddAsync(itemEstoque).AsTask();

        public Task UpdateAsync(ItemEstoque itemEstoque)
        {
            dbContext.ItensEstoque.Update(itemEstoque);
            return Task.CompletedTask;
        }

        public async Task<IReadOnlyList<ItemEstoque>> GetLotesParaAjusteAsync(
            Guid empresaId, Guid produtoId, Guid? lojaId, CancellationToken ct = default) =>
            await dbContext.ItensEstoque
                .Where(i => i.EmpresaId == empresaId
                    && i.ProdutoId == produtoId
                    && i.Status != StatusItemEstoque.Descartado
                    && (lojaId == null || i.LojaId == lojaId))
                .OrderBy(i => i.EntradaEm)
                .ThenBy(i => i.CriadoEm)
                .ToListAsync(ct);

        public Task UpdateRangeAsync(IEnumerable<ItemEstoque> itensEstoque)
        {
            dbContext.ItensEstoque.UpdateRange(itensEstoque);
            return Task.CompletedTask;
        }

        // Filtro "Vencendo": lotes dentro da janela DiasVencimentoProximo (7d), ainda
        // NAO vencidos e com saldo. Nao e um StatusItemEstoque (o lote fica Ok/Warn/etc
        // ate vencer) — e filtro por DATA, tratado fora do NormalizarStatusFiltro.
        // Predicado canonico, espelhado em DashboardAnalyticsQueries (contagem do card)
        // e em EstoqueService.MatchesStatusFilter (defesa client-side do Web).
        private static bool IsFiltroVencendo(string? status) =>
            string.Equals(status?.Trim(), "vencendo", StringComparison.OrdinalIgnoreCase);

        private static IQueryable<ItemEstoque> AplicarFiltroVencendo(IQueryable<ItemEstoque> query)
        {
            var cutoff = DateTime.UtcNow.AddDays(OperacionalDefaults.DiasVencimentoProximo);
            return query.Where(i => i.ValidadeEm != null
                && (DateTime?)i.ValidadeEm <= cutoff
                && i.Status != StatusItemEstoque.Vencido
                && (decimal)i.QuantidadeAtual > 0);
        }

        // Mapeia o valor PT-BR do querystring (vindo do frontend / deep-links do
        // Dashboard tipo /estoque?status=critico) para o enum em inglês. Antes,
        // Enum.TryParse falhava silenciosamente porque "critico" ≠ "Critical" e o
        // filtro era ignorado — a lista voltava completa, e a pill ativa parecia
        // não responder. Aceita variantes com e sem acento. Retorna null se o
        // valor é vazio ou não reconhecido (= "sem filtro de status").
        private static StatusItemEstoque? NormalizarStatusFiltro(string? status)
        {
            if (string.IsNullOrWhiteSpace(status))
                return null;

            return status.Trim().ToLowerInvariant() switch
            {
                "ok" => StatusItemEstoque.Ok,
                "warn" or "atencao" or "atenção" => StatusItemEstoque.Warn,
                "critical" or "critico" or "crítico" => StatusItemEstoque.Critical,
                "esgotado" => StatusItemEstoque.Esgotado,
                "slow" or "parado" => StatusItemEstoque.Slow,
                "vencido" => StatusItemEstoque.Vencido,
                "descartado" => StatusItemEstoque.Descartado,
                "bloqueado" => StatusItemEstoque.Bloqueado,
                _ => null
            };
        }

        public async Task<IReadOnlyList<ItemEstoque>> GetProximoVencimentoComSaldoAsync(
            Guid empresaId, int dias, Guid? lojaId, Guid? depoisDoId, int limite, CancellationToken ct = default)
        {
            var cutoff = DateTime.UtcNow.AddDays(dias);
            var query = dbContext.ItensEstoque
                .AsNoTracking()
                .Where(i => i.EmpresaId == empresaId && (decimal)i.QuantidadeAtual > 0
                    && i.ValidadeEm != null && (DateTime?)i.ValidadeEm <= cutoff);
            return await PaginaPorChaveAsync(query, lojaId, depoisDoId, limite, ct);
        }

        public async Task<IReadOnlyList<ItemEstoque>> GetItensParadosComSaldoAsync(
            Guid empresaId, int diasSemMovimento, Guid? lojaId, Guid? depoisDoId, int limite, CancellationToken ct = default)
        {
            var cutoff = DateTime.UtcNow.AddDays(-diasSemMovimento);
            var query = dbContext.ItensEstoque
                .AsNoTracking()
                .Where(i => i.EmpresaId == empresaId && (decimal)i.QuantidadeAtual > 0
                    && (i.UltimaMovimentacaoEm ?? i.EntradaEm) < cutoff);
            return await PaginaPorChaveAsync(query, lojaId, depoisDoId, limite, ct);
        }

        // Keyset por Id: a posição de um lote na página não depende de quem entra ou sai da fila entre duas leituras.
        // O lote sem loja (produção do console, #2054) é da empresa toda e entra na leitura de qualquer loja.
        private static async Task<IReadOnlyList<ItemEstoque>> PaginaPorChaveAsync(
            IQueryable<ItemEstoque> query, Guid? lojaId, Guid? depoisDoId, int limite, CancellationToken ct)
        {
            if (lojaId.HasValue)
                query = query.Where(i => i.LojaId == lojaId.Value || i.LojaId == null);
            if (depoisDoId.HasValue)
                query = query.Where(i => i.Id.CompareTo(depoisDoId.Value) > 0);

            return await query.OrderBy(i => i.Id).Take(limite).ToListAsync(ct);
        }

        public async Task<IReadOnlyList<ItemEstoque>> GetVencidosSemStatusAsync(Guid empresaId, DateTime hojeInstanteUtc, int limite, CancellationToken ct = default) =>
            await dbContext.ItensEstoque
                .Where(i => i.EmpresaId == empresaId && (decimal)i.QuantidadeAtual > 0
                    && i.ValidadeEm != null && (DateTime?)i.ValidadeEm < hojeInstanteUtc
                    && i.Status != StatusItemEstoque.Vencido
                    && i.Status != StatusItemEstoque.Bloqueado
                    && i.Status != StatusItemEstoque.Descartado)
                .OrderBy(i => (DateTime?)i.ValidadeEm)
                .ThenBy(i => i.Id)
                .Take(limite)
                .ToListAsync(ct);

        public async Task<IReadOnlyList<ItemEstoque>> GetLotesComSaldoRastreadosAsync(Guid empresaId, int page, int pageSize, CancellationToken ct = default) =>
            await dbContext.ItensEstoque
                .Where(i => i.EmpresaId == empresaId && (decimal)i.QuantidadeAtual > 0)
                .OrderBy(i => i.Id)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .ToListAsync(ct);

        public async Task<IReadOnlyList<ItemEstoque>> GetComSaldoEValidadeAteAsync(Guid empresaId, DateTime validadeAteUtc, CancellationToken ct = default) =>
            await dbContext.ItensEstoque
                .AsNoTracking()
                .Include(i => i.Produto)
                .Where(i => i.EmpresaId == empresaId && (decimal)i.QuantidadeAtual > 0
                    && i.ValidadeEm != null && (DateTime?)i.ValidadeEm <= validadeAteUtc)
                .OrderBy(i => (DateTime?)i.ValidadeEm)
                .ToListAsync(ct);
    }
}
