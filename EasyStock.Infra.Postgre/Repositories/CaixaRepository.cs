using EasyStock.Application.Common;
using EasyStock.Application.Ports.Output.Persistence;
using EasyStock.Infra.Postgre.Data;
using EasyStock.Domain.Entities.Mobile;
using EasyStock.Domain.Entities.Pagamentos;
using EasyStock.Domain.Enums.Pagamentos;
using EasyStock.Domain.Financeiro;
using EasyStock.Domain.Sales;
using EasyStock.Domain.ValueObjects;

namespace EasyStock.Infra.Postgre.Repositories
{
    public sealed class CaixaRepository(EasyStockDbContext db) : ICaixaRepository
    {
        public Task<MovimentoCaixa?> GetMovimentoAsync(Guid empresaId, Guid id) =>
            db.MovimentosCaixa.FirstOrDefaultAsync(m => m.EmpresaId == empresaId && m.Id == id);

        public Task<MovimentoCaixa?> GetMovimentoAtivoPorReferenciaAsync(Guid empresaId, string referencia, CancellationToken ct = default) =>
            db.MovimentosCaixa.IgnoreQueryFilters()
                .FirstOrDefaultAsync(m => m.EmpresaId == empresaId && m.Referencia == referencia && m.EstornadoEm == null, ct);

        public async Task<(IEnumerable<MovimentoCaixa> items, int total)> ListMovimentosAsync(
            Guid empresaId, int page, int pageSize,
            string? tipo = null, DateTime? desde = null, DateTime? ate = null,
            bool incluirEstornados = false,
            string? sort = "datamovimento", string? order = "desc")
        {
            var query = db.MovimentosCaixa.AsNoTracking()
                .Where(m => m.EmpresaId == empresaId);

            if (!incluirEstornados) query = query.Where(m => m.EstornadoEm == null);
            if (!string.IsNullOrWhiteSpace(tipo)) query = query.Where(m => m.Tipo == tipo);
            if (desde.HasValue) query = query.Where(m => m.DataMovimento >= desde.Value);
            if (ate.HasValue)   query = query.Where(m => m.DataMovimento <= ate.Value);

            var total = await query.CountAsync();
            var desc = string.Equals(order, "desc", StringComparison.OrdinalIgnoreCase);

            var ordenada = sort?.ToLowerInvariant() switch
            {
                "valor" => desc ? query.OrderByDescending(m => m.Valor) : query.OrderBy(m => m.Valor),
                "tipo"  => desc ? query.OrderByDescending(m => m.Tipo)  : query.OrderBy(m => m.Tipo),
                _       => desc ? query.OrderByDescending(m => m.DataMovimento) : query.OrderBy(m => m.DataMovimento),
            };

            var items = await ordenada.ThenByDescending(m => m.Id)
                .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync();
            return (items, total);
        }

        // DataMovimento/DataVenda/PagoEm sao colunas de INSTANTE real (gravadas de UtcNow).
        // Agrupar pelo dia civil de Brasilia via JanelaDiaUtc (meia-noite BRT = 03:00Z),
        // alinhado com AbrirCaixaUseCase, HorarioBrasil.DataOperacional e o indice unico de
        // abertura (#379). Antes ancorava em 00:00Z (ToUtc), perdendo a abertura feita na
        // janela 21h-23h59 BRT (cujo timestamp UTC ja virou o dia seguinte): a tela mostrava
        // "aguardando abertura" e a reabertura batia no indice unico -> "ja existe".

        public Task<IEnumerable<MovimentoCaixa>> GetMovimentosDoDiaAsync(Guid empresaId, DateOnly data, Guid? lojaId = null)
        {
            var (inicio, fim) = HorarioBrasil.JanelaDiaUtc(data);
            return GetMovimentosNoIntervaloAsync(empresaId, inicio, fim, lojaId);
        }

        public async Task<IEnumerable<MovimentoCaixa>> GetMovimentosNoIntervaloAsync(Guid empresaId, DateTime iniUtc, DateTime fimUtc, Guid? lojaId = null)
        {
            var q = db.MovimentosCaixa.AsNoTracking()
                .Where(m => m.EmpresaId == empresaId && m.EstornadoEm == null
                         && m.DataMovimento >= iniUtc && m.DataMovimento < fimUtc);
            if (lojaId.HasValue) q = q.Where(m => m.LojaId == lojaId);
            return await q.OrderBy(m => m.DataMovimento).ToListAsync();
        }

        public async Task<IReadOnlyList<MovimentoCaixa>> GetMovimentosEstornadosNoIntervaloAsync(Guid empresaId, DateTime iniUtc, DateTime fimUtc, Guid? lojaId = null)
        {
            var q = db.MovimentosCaixa.AsNoTracking()
                .Where(m => m.EmpresaId == empresaId && m.EstornadoEm != null
                         && m.DataMovimento >= iniUtc && m.DataMovimento < fimUtc);
            if (lojaId.HasValue) q = q.Where(m => m.LojaId == lojaId);
            return await q.OrderBy(m => m.DataMovimento).ToListAsync();
        }

        // Ultima abertura sem fechamento posterior (sessao em aberto, possivelmente cross-day).
        // Espelha o "ultimo evento abertura/fechamento" do AnalyticsRepository.ResumoDia (issue 596):
        // o estado da sessao e dado pelo evento mais recente; se for abertura, ha caixa em aberto.
        public async Task<MovimentoCaixa?> GetAberturaPendenteAsync(Guid empresaId, Guid? lojaId = null)
        {
            var q = db.MovimentosCaixa.AsNoTracking()
                .Where(m => m.EmpresaId == empresaId && m.EstornadoEm == null
                         && (m.Tipo == "abertura" || m.Tipo == "fechamento"));
            if (lojaId.HasValue) q = q.Where(m => m.LojaId == lojaId);
            var ultimo = await q.OrderByDescending(m => m.DataMovimento).FirstOrDefaultAsync();
            return ultimo?.Tipo == "abertura" ? ultimo : null;
        }

        // Aberturas (não estornadas) sem fechamento posterior na MESMA empresa/loja = sessão em
        // aberto. Cross-tenant: o caller (CaixaEsquecidoJob) liga UseRowLevelSecurityBypass() ANTES
        // de abrir a conexão (camada RLS) e este método desliga o filtro EF com IgnoreQueryFilters
        // (camada EF) — defesa em profundidade (ver CaixaEsquecidoCrossTenantRlsTests). Pré-filtra
        // no SQL por instante < limite (00:00 BRT de hoje em UTC) via anti-join EXISTS (traduz no
        // Npgsql, ao contrário de GroupBy().First()), e refina o dia operacional BRT em memória — a
        // conversão de fuso vive em HorarioBrasil e não traduz pra SQL. Agrupa por (empresa, loja).
        public async Task<IReadOnlyList<MovimentoCaixa>> GetAberturasEsquecidasAsync(
            DateTime limiteInferiorUtc, CancellationToken ct = default)
        {
            var candidatas = await db.MovimentosCaixa.AsNoTracking().IgnoreQueryFilters()
                .Where(a => a.Tipo == "abertura" && a.EstornadoEm == null
                         && a.DataMovimento < limiteInferiorUtc
                         && !db.MovimentosCaixa.Any(f =>
                                f.Tipo == "fechamento" && f.EstornadoEm == null
                                && f.EmpresaId == a.EmpresaId && f.LojaId == a.LojaId
                                && f.DataMovimento > a.DataMovimento))
                .ToListAsync(ct);

            var hoje = HorarioBrasil.Hoje();
            return candidatas
                .Where(a => HorarioBrasil.DataOperacional(a.DataMovimento) < hoje)
                .ToList();
        }

        public async Task MarcarNotificadoEsquecidoAsync(Guid movimentoId, DateTime em, CancellationToken ct = default) =>
            await db.MovimentosCaixa.IgnoreQueryFilters()
                .Where(m => m.Id == movimentoId)
                .ExecuteUpdateAsync(s => s.SetProperty(m => m.NotificadoEsquecidoEm, em), ct);

        // Multi-tenant via UsuarioEmpresa; cross-tenant, então IgnoreQueryFilters (o job roda sob bypass de RLS).
        public async Task<Guid?> ResolverResponsavelPadraoAsync(Guid empresaId, CancellationToken ct = default) =>
            await db.Set<UsuarioEmpresa>().IgnoreQueryFilters()
                .Where(ue => ue.EmpresaId == empresaId && ue.Ativo)
                .OrderBy(ue => ue.CriadoEm)
                .Select(ue => (Guid?)ue.UsuarioId)
                .FirstOrDefaultAsync(ct);

        public Task AddMovimentoAsync(MovimentoCaixa m) { db.MovimentosCaixa.Add(m); return Task.CompletedTask; }
        public Task UpdateMovimentoAsync(MovimentoCaixa m) { db.MovimentosCaixa.Update(m); return Task.CompletedTask; }
        public async Task RecarregarMovimentoAsync(MovimentoCaixa m, CancellationToken ct = default)
        {
            // Só relê quando o banco já tem o estorno: assim a edição ainda não salva do mesmo envio do aparelho
            // não se perde, e o movimento estornado volta inteiro como ficou, que é a trilha do estorno.
            var entry = db.Entry(m);
            if (entry.State == EntityState.Added || m.EstornadoEm != null) return;
            var banco = await entry.GetDatabaseValuesAsync(ct);
            if (banco?[nameof(MovimentoCaixa.EstornadoEm)] != null) await entry.ReloadAsync(ct);
        }

        // issue 951: flush isolado da abertura automatica, dentro da tx explicita aberta pelo
        // caller (RegistrarPagamentoPedidoUseCase). Se colidir com a unique parcial por dia/loja
        // (corrida perdida), o EF Core reverte SO este SaveChanges via savepoint automatico —
        // o pagamento, ja commitado num flush anterior na MESMA tx, permanece de pe. Mesmo
        // padrao de VagaOcupadaRepository para uq_vaga_ativa_por_pedido: constraint unica simples
        // nao precisa de advisory lock, o proprio indice serializa.
        public async Task<bool> TryAddMovimentoAsync(MovimentoCaixa m, CancellationToken ct = default)
        {
            db.MovimentosCaixa.Add(m);
            try
            {
                await db.SaveChangesAsync(ct);
                return true;
            }
            catch (DbUpdateException ex) when (IsUniqueViolation(ex, "ix_movimentos_caixa_abertura_unica"))
            {
                db.Entry(m).State = EntityState.Detached;
                return false;
            }
        }

        private static bool IsUniqueViolation(DbUpdateException ex, string constraintName)
        {
            var inner = ex.InnerException;
            while (inner is not null)
            {
                if (inner is Npgsql.PostgresException pg && pg.SqlState == "23505"
                    && string.Equals(pg.ConstraintName, constraintName, StringComparison.Ordinal))
                    return true;
                inner = inner.InnerException;
            }
            return false;
        }

        public async Task TravarSaidasAsync(Guid empresaId, Guid? lojaId, CancellationToken ct = default)
        {
            // O lock é da transação: fora dela soltaria na hora, em silêncio.
            if (db.Database.CurrentTransaction is null)
                throw new InvalidOperationException("TravarSaidasAsync exige transação aberta.");
            // #2629: o caixa da empresa inteira (loja nula) retrata os lançamentos de todas as lojas, então quem mexe
            // numa loja toma primeiro a trava da empresa e depois a da loja. A ordem é sempre essa: sem deadlock.
            await TravarAsync($"caixa-saida:{empresaId:N}:", ct);
            if (lojaId is { } loja) await TravarAsync($"caixa-saida:{empresaId:N}:{loja:N}", ct);
        }

        private Task TravarAsync(string chave, CancellationToken ct) =>
            db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtext({chave}))", ct);

        public Task<FechamentoCaixa?> GetFechamentoDoDiaAsync(Guid empresaId, DateOnly data, Guid? lojaId = null) =>
            db.FechamentosCaixa.FirstOrDefaultAsync(f =>
                f.EmpresaId == empresaId && f.Data == data && f.LojaId == lojaId);

        public Task<FechamentoCaixa?> GetUltimoFechamentoDaLojaAsync(Guid empresaId, Guid? lojaId) =>
            db.FechamentosCaixa.AsNoTracking()
                .Where(f => f.EmpresaId == empresaId && (lojaId == null ? f.LojaId == null : f.LojaId == lojaId))
                .OrderByDescending(f => f.Data).ThenByDescending(f => f.FechadoEm)
                .FirstOrDefaultAsync();

        public async Task<(IEnumerable<FechamentoCaixa> items, int total)> ListFechamentosAsync(
            Guid empresaId, int page, int pageSize, DateOnly? desde = null, DateOnly? ate = null)
        {
            var q = db.FechamentosCaixa.AsNoTracking().Where(f => f.EmpresaId == empresaId);
            if (desde.HasValue) q = q.Where(f => f.Data >= desde.Value);
            if (ate.HasValue)   q = q.Where(f => f.Data <= ate.Value);

            var total = await q.CountAsync();
            var items = await q.OrderByDescending(f => f.Data)
                .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync();
            return (items, total);
        }

        public Task AddFechamentoAsync(FechamentoCaixa f) { db.FechamentosCaixa.Add(f); return Task.CompletedTask; }

        public Task<decimal> GetTotalVendasDoDiaAsync(Guid empresaId, DateOnly data, Guid? lojaId = null)
        {
            var (inicio, fim) = HorarioBrasil.JanelaDiaUtc(data);
            return GetTotalVendasNoIntervaloAsync(empresaId, inicio, fim, lojaId);
        }

        public async Task<decimal> GetTotalVendasNoIntervaloAsync(Guid empresaId, DateTime iniUtc, DateTime fimUtc, Guid? lojaId = null)
        {
            // So Natureza=Venda e receita: Perda/Doacao/Ajuste com preco nao entram no caixa.
            var q = db.Vendas.AsNoTracking()
                .Where(v => v.EmpresaId == empresaId && v.Natureza == NaturezaMovimentacaoEstoque.Venda
                            && v.DataVenda >= iniUtc && v.DataVenda < fimUtc);
            if (lojaId.HasValue) q = q.Where(v => v.LojaId == lojaId);

            // Projeta so Id, DataVenda e ValorTotal (VO Dinheiro via HasConversion — o EF nao
            // traduz Sum() sobre VO-com-converter, entao a soma fica em memoria, mas o
            // SELECT deixa de trazer a entidade Venda inteira). Antes: SELECT * + materializa Venda.
            var vendas = await q.Select(v => new { v.Id, v.DataVenda, v.FormaPagamentoPrincipal, v.ValorTotal }).ToListAsync();
            var pedidos = await PedidosDasVendasAsync(empresaId,
                vendas.Select(v => new VendaDoPedido(v.Id, v.DataVenda, v.FormaPagamentoPrincipal)).ToList());
            var bruto = vendas.Sum(v => ValorNoCaixa(v.ValorTotal, pedidos.GetValueOrDefault(v.Id)));

            var estornado = (await AbatimentosDoCaixaAsync(empresaId, iniUtc, fimUtc, lojaId)).Sum(e => e.Valor);

            return bruto - estornado;
        }

        // Saídas estornadas ANTES da janela das vendas que têm iFood: AbatimentosDoCaixaAsync refaz o valor que cada uma
        // abateu de fato (capado pelo limite do instante do estorno), em vez de somar o bruto.
        private async Task<List<(Guid VendaId, DateTime EstornadaEm, decimal Valor)>> SaidasEstornadasAntesDaJanelaAsync(
            Guid empresaId, DateTime iniUtc, Dictionary<Guid, decimal> ifoodDasVendas)
        {
            var ids = ifoodDasVendas.Where(kv => kv.Value > 0m).Select(kv => kv.Key).ToList();
            if (ids.Count == 0) return [];
            var anteriores = await db.MovimentacoesEstoque.AsNoTracking()
                .Where(m => m.EmpresaId == empresaId && m.VendaId != null && ids.Contains(m.VendaId.Value)
                            && m.Tipo == TipoMovimentacaoEstoque.Saida && m.Natureza == NaturezaMovimentacaoEstoque.Venda
                            && m.EstornadaEm != null && m.EstornadaEm < iniUtc
                            && !db.Vendas.Any(v => v.Id == m.VendaId && v.CanceladaEm != null && m.EstornadaEm >= v.CanceladaEm))
                .Select(m => new { VendaId = m.VendaId!.Value, EstornadaEm = m.EstornadaEm!.Value, m.ValorTotal })
                .ToListAsync();
            return anteriores.OrderBy(m => m.EstornadaEm)
                .Select(m => (m.VendaId, m.EstornadaEm, m.ValorTotal == null ? 0m : m.ValorTotal.Valor)).ToList();
        }

        // Quanto a saída estornada em `em` tira do caixa: com iFood pago até esse instante, no máximo o que a venda pôs na
        // gaveta nele (limite do instante) menos o já abatido; sem iFood até ali, o bruto. Soma o abatido em `acumulado`.
        // A garantia vale para dia com fechamento: PagoEm pode ser retroativo em dia aberto.
        private static decimal AbatidoNoInstante(
            PedidoDaVenda? pedido, Dinheiro? vendaTotal, Guid vendaId, DateTime em, decimal valor, Dictionary<Guid, decimal> acumulado)
        {
            var abatido = acumulado.GetValueOrDefault(vendaId);
            if ((pedido?.IfoodAte(em) ?? 0m) > 0m)
                valor = Math.Min(valor, Math.Max(0m, ValorNoCaixa(vendaTotal, pedido, em) - abatido));
            acumulado[vendaId] = abatido + valor;
            return valor;
        }

        // Estorno de saida devolve o dinheiro no dia do estorno (fluxo de caixa): abate das vendas
        // estornadas dentro da janela, independentemente do dia em que a venda foi feita. A saida de venda
        // cancelada estornada junto ou depois do cancelamento sai da conta: quem abate e a propria venda.
        private IQueryable<MovimentacaoEstoque> SaidasDeVendaEstornadasNoIntervalo(Guid empresaId, DateTime iniUtc, DateTime fimUtc, Guid? lojaId)
        {
            var qe = db.MovimentacoesEstoque.AsNoTracking()
                .Where(m => m.EmpresaId == empresaId && m.VendaId != null
                            && m.Tipo == TipoMovimentacaoEstoque.Saida && m.Natureza == NaturezaMovimentacaoEstoque.Venda
                            && m.EstornadaEm != null && m.EstornadaEm >= iniUtc && m.EstornadaEm < fimUtc
                            && !db.Vendas.Any(v => v.Id == m.VendaId && v.CanceladaEm != null && m.EstornadaEm >= v.CanceladaEm));
            if (lojaId.HasValue)
                qe = qe.Where(m => db.Vendas.Any(v => v.Id == m.VendaId && v.LojaId == lojaId));
            return qe;
        }

        // pwa-mobile-1: base unica do total (GetTotalVendasNoIntervaloAsync) e das linhas (GetVendasEstornadasNoIntervaloAsync).
        // Estorno de saida abate no dia do estorno. A venda cancelada abate no dia do cancelamento o que pos no caixa
        // (ValorNoCaixa) menos o que as saidas dela, estornadas antes do cancelamento, ja abateram: abate uma vez so,
        // com ou sem saida de estoque, e nenhum dia anterior muda.
        private async Task<List<VendaEstornadaCaixa>> AbatimentosDoCaixaAsync(Guid empresaId, DateTime iniUtc, DateTime fimUtc, Guid? lojaId)
        {
            var estornos = await SaidasDeVendaEstornadasNoIntervalo(empresaId, iniUtc, fimUtc, lojaId)
                .Join(db.Vendas.AsNoTracking(), m => m.VendaId, v => (Guid?)v.Id, (m, v) => new
                {
                    VendaId = v.Id,
                    EstornadaEm = m.EstornadaEm!.Value,
                    m.ValorTotal,
                    Forma = v.FormaPagamentoPrincipal,
                    v.DataVenda,
                    VendaTotal = v.ValorTotal,
                })
                .ToListAsync();
            // F1.6 (#3862) e C2-8 (#3996): na venda do pedido pago em parte pelo iFood, o estorno da saída não tira da gaveta
            // mais do que a venda tinha posto nela NO INSTANTE do estorno (ValorNoCaixa com o que foi recebido fora da Venda
            // até EstornadaEm: PagoEm <= EstornadaEm), menos o que os estornos anteriores abateram de fato. Esse abatido sai
            // de um replay em ordem de EstornadaEm (dias anteriores + janela) com os valores já capados, não da soma bruta.
            // Venda sem iFood até o instante segue sem teto. A garantia vale para dia com fechamento: PagoEm pode ser
            // retroativo em dia aberto.
            var vendasDoEstorno = estornos.DistinctBy(e => e.VendaId).Select(e => new VendaDoPedido(e.VendaId, e.DataVenda, e.Forma)).ToList();
            var pedidosDoEstorno = await PedidosDasVendasAsync(empresaId, vendasDoEstorno);
            var ifoodDasVendas = pedidosDoEstorno.ToDictionary(kv => kv.Key, kv => kv.Value.Ifood);
            var acumulado = new Dictionary<Guid, decimal>();
            foreach (var a in await SaidasEstornadasAntesDaJanelaAsync(empresaId, iniUtc, ifoodDasVendas))
            {
                var venda = estornos.First(e => e.VendaId == a.VendaId);
                AbatidoNoInstante(pedidosDoEstorno.GetValueOrDefault(a.VendaId), venda.VendaTotal, a.VendaId, a.EstornadaEm, a.Valor, acumulado);
            }
            var abatimentos = new List<VendaEstornadaCaixa>();
            foreach (var e in estornos.OrderBy(e => e.EstornadaEm))
            {
                var bruto = e.ValorTotal == null ? 0m : e.ValorTotal.Valor;
                var valor = AbatidoNoInstante(pedidosDoEstorno.GetValueOrDefault(e.VendaId), e.VendaTotal, e.VendaId, e.EstornadaEm, bruto, acumulado);
                if (valor <= 0m && ifoodDasVendas.GetValueOrDefault(e.VendaId) > 0m) continue;
                abatimentos.Add(new VendaEstornadaCaixa(e.VendaId, e.EstornadaEm, valor, e.Forma));
            }

            var qc = db.Vendas.AsNoTracking()
                .Where(v => v.EmpresaId == empresaId && v.Natureza == NaturezaMovimentacaoEstoque.Venda
                            && v.CanceladaEm != null && v.CanceladaEm >= iniUtc && v.CanceladaEm < fimUtc);
            if (lojaId.HasValue) qc = qc.Where(v => v.LojaId == lojaId);
            var canceladas = await qc.Select(v => new { v.Id, v.DataVenda, v.FormaPagamentoPrincipal, v.ValorTotal, CanceladaEm = v.CanceladaEm!.Value }).ToListAsync();
            if (canceladas.Count == 0) return abatimentos;

            var pedidosDasCanceladas = await PedidosDasVendasAsync(empresaId,
                canceladas.Select(v => new VendaDoPedido(v.Id, v.DataVenda, v.FormaPagamentoPrincipal)).ToList());
            var ids = canceladas.Select(v => v.Id).ToList();
            var jaEstornadas = await db.MovimentacoesEstoque.AsNoTracking()
                .Where(m => m.EmpresaId == empresaId && m.VendaId != null && ids.Contains(m.VendaId.Value)
                            && m.Tipo == TipoMovimentacaoEstoque.Saida && m.Natureza == NaturezaMovimentacaoEstoque.Venda
                            && m.EstornadaEm != null)
                .Select(m => new { VendaId = m.VendaId!.Value, EstornadaEm = m.EstornadaEm!.Value, m.ValorTotal })
                .ToListAsync();
            foreach (var venda in canceladas)
            {
                var pedido = pedidosDasCanceladas.GetValueOrDefault(venda.Id);
                var acumuladoDaVenda = new Dictionary<Guid, decimal>();
                foreach (var m in jaEstornadas.Where(m => m.VendaId == venda.Id && m.EstornadaEm < venda.CanceladaEm).OrderBy(m => m.EstornadaEm))
                    AbatidoNoInstante(pedido, venda.ValorTotal, venda.Id, m.EstornadaEm, m.ValorTotal == null ? 0m : m.ValorTotal.Valor, acumuladoDaVenda);
                var antes = acumuladoDaVenda.GetValueOrDefault(venda.Id);
                // Replay igual ao do estorno; o resto ainda usa o limite de hoje, não o de CanceladaEm (limite conhecido, #3996).
                var resto = Math.Max(0m, ValorNoCaixa(venda.ValorTotal, pedido) - antes);
                if (resto > 0m) abatimentos.Add(new VendaEstornadaCaixa(venda.Id, venda.CanceladaEm, resto, venda.FormaPagamentoPrincipal, Cancelada: true));
            }
            return abatimentos;
        }

        public Task<decimal> GetTotalPagamentosPedidosDoDiaAsync(Guid empresaId, DateOnly data, Guid? lojaId = null)
        {
            var (inicio, fim) = HorarioBrasil.JanelaDiaUtc(data);
            return GetTotalPagamentosPedidosNoIntervaloAsync(empresaId, inicio, fim, lojaId);
        }

        public async Task<decimal> GetTotalPagamentosPedidosNoIntervaloAsync(Guid empresaId, DateTime iniUtc, DateTime fimUtc, Guid? lojaId = null)
        {
            // #2708/#2714: o filtro (RepresentadoPelaVenda) usa dia operacional de Brasilia e forma normalizada, entao
            // a soma fica em memoria sobre o intervalo (poucas linhas por dia).
            var recebimentos = await EntradasNoCaixa(empresaId, lojaId)
                .Where(x => x.Pagamento.PagoEm >= iniUtc && x.Pagamento.PagoEm < fimUtc)
                .Select(x => new
                {
                    x.Pagamento.Valor, x.Pagamento.PagoEm, x.Pagamento.Metodo,
                    DataVenda = db.Vendas.Where(v => v.Id == x.Pedido.VendaId).Select(v => (DateTime?)v.DataVenda).FirstOrDefault(),
                    FormaVenda = db.Vendas.Where(v => v.Id == x.Pedido.VendaId).Select(v => v.FormaPagamentoPrincipal).FirstOrDefault()
                })
                .ToListAsync();
            return recebimentos.Where(r => !RepresentadoPelaVenda(r.PagoEm, r.Metodo, r.DataVenda, r.FormaVenda)).Sum(r => r.Valor);
        }

        /// <summary>C2-4: o único predicado "é iFood" do SQL; igualdade simples na coluna, sem Trim/ToLower: sem função sobre a coluna, o predicado é igual ao C# sobre o valor gravado.</summary>
        private static readonly System.Linq.Expressions.Expression<Func<PagamentoDoPedido, bool>> EhIfood =
            x => x.Pagamento.Metodo == MetodosPagamentoCaixa.Ifood;

        private static readonly System.Linq.Expressions.Expression<Func<PagamentoDoPedido, bool>> NaoEhIfood =
            System.Linq.Expressions.Expression.Lambda<Func<PagamentoDoPedido, bool>>(
                System.Linq.Expressions.Expression.Not(EhIfood.Body), EhIfood.Parameters);

        // F1.6 (#3862): o iFood repassa à loja, então o pagamento "ifood" não entra na gaveta. Só o total e a lista usam
        // este filtro. O abatimento por venda (PedidosDasVendasAsync) segue em PagamentosQueContam: a venda do
        // pedido do iFood precisa descontar o que já foi pago fora dela, senão entraria cheia na gaveta.
        private IQueryable<PagamentoDoPedido> EntradasNoCaixa(Guid empresaId, Guid? lojaId) =>
            PagamentosQueContam(empresaId, lojaId).Where(NaoEhIfood);

        public Task<decimal> GetPagoNoIfoodNoIntervaloAsync(Guid empresaId, DateTime iniUtc, DateTime fimUtc, Guid? lojaId = null) =>
            PagamentosQueContam(empresaId, lojaId)
                .Where(EhIfood).Where(x => x.Pedido.Status != StatusPedidoMapper.Cancelado
                         && x.Pagamento.PagoEm >= iniUtc && x.Pagamento.PagoEm < fimUtc)
                .SumAsync(x => x.Pagamento.Valor);

        // Recebimentos de pedido que movem o caixa. Cancelar a operação não devolve dinheiro. Só sai do saldo
        // quando o legado já retirou o recebimento. Estorno com ledger mantém receita e saída.
        private IQueryable<PagamentoDoPedido> PagamentosQueContam(Guid empresaId, Guid? lojaId) =>
            db.Set<PedidoPagamento>().AsNoTracking()
                .Join(db.Pedidos.AsNoTracking(),
                      pg => pg.PedidoId,
                      p => p.Id,
                      (pg, p) => new PagamentoDoPedido { Pagamento = pg, Pedido = p })
                .Where(x => x.Pedido.EmpresaId == empresaId
                         && !db.Set<CobrancaPedido>().Any(c => c.EmpresaId == empresaId
                             && c.PedidoId == x.Pedido.Id && c.Status == StatusCobrancaPedido.Estornada
                             && x.Pagamento.Referencia != null && c.PagamentoExternoId == x.Pagamento.Referencia
                             && !db.Set<PedidoEstornoOnline>().Any(e => e.EmpresaId == empresaId
                                 && e.PagamentoId == x.Pagamento.Id && e.Situacao == PedidoEstornoOnline.Confirmado))
                         && (lojaId == null || x.Pedido.LojaId == lojaId));

        private sealed class PagamentoDoPedido
        {
            public PedidoPagamento Pagamento { get; init; } = null!;
            public Pedido Pedido { get; init; } = null!;
        }

        // #926, #2708 e #2714: pedido entregue pelo PWA vira Venda (Pedido.VendaId), que entra pelo total do pedido
        // (#3919), na forma da entrega. Recebimento do mesmo dia operacional e da mesma forma fica representado pela Venda (senão o dinheiro
        // contava 2x). Recebimento de outro dia (o sinal pago antes) ou de outra forma (sinal em Pix, restante em
        // dinheiro) conta em separado, no dia e na forma dele, e a Venda entra abatida exatamente desse valor: o total
        // do período não muda e a gaveta só recebe o que entrou em dinheiro. Venda ou recebimento sem forma segue
        // representado pela Venda, como antes (PWA antigo).
        private static bool RepresentadoPelaVenda(DateTime pagoEm, string? metodo, DateTime? dataVenda, string? formaVenda) =>
            !MetodosPagamentoCaixa.EhIfood(metodo) // F1.6: o iFood nunca está na Venda, nem quando a Venda não tem forma.
            && dataVenda is { } dv
            && HorarioBrasil.DataOperacional(pagoEm) == HorarioBrasil.DataOperacional(dv)
            && !FormasDiferentes(metodo, formaVenda);

        private static bool FormasDiferentes(string? metodo, string? formaVenda) =>
            !string.IsNullOrWhiteSpace(metodo) && !string.IsNullOrWhiteSpace(formaVenda)
            && !string.Equals(metodo.Trim(), formaVenda.Trim(), StringComparison.OrdinalIgnoreCase);

        // #3919: a Venda soma só os pratos, sem frete nem desconto. Com pedido ligado, o que o cliente paga é o total do pedido,
        // e é dele que sai o recebido fora da Venda. Venda sem pedido vale o próprio valor. O pedido que nasceu no aparelho
        // também: lá a cliente paga o que o aparelho mostra, e o ajuste de quantidade feito nele chega à Venda, não ao Pedido.
        private static decimal ValorNoCaixa(Dinheiro? valorDaVenda, PedidoDaVenda? pedido, DateTime? ate = null) =>
            Math.Max(0m, (pedido?.Total ?? valorDaVenda?.Valor ?? 0m) - ((ate is { } t ? pedido?.RecebidoForaAte(t) : pedido?.RecebidoFora) ?? 0m));

        private sealed record VendaDoPedido(Guid Id, DateTime DataVenda, string? Forma);

        /// <param name="Total">Nulo no pedido que nasceu no aparelho: vale o da Venda.</param>
        private sealed record PedidoDaVenda(decimal? Total, IReadOnlyList<RecebimentoFora> Recebimentos)
        {
            public decimal RecebidoFora => RecebidoForaAte(DateTime.MaxValue);
            public decimal Ifood => IfoodAte(DateTime.MaxValue);
            public decimal RecebidoForaAte(DateTime instante) => Recebimentos.Where(r => r.PagoEm <= instante).Sum(r => r.Valor);
            public decimal IfoodAte(DateTime instante) =>
                Recebimentos.Where(r => r.PagoEm <= instante && MetodosPagamentoCaixa.EhIfood(r.Metodo)).Sum(r => r.Valor);
        }

        private sealed record RecebimentoFora(DateTime PagoEm, string? Metodo, decimal Valor);

        // Reentrega (#3754, #3794): o pedido entregue, cancelado e entregue de novo ganha uma Venda nova V, mas Pedido.VendaId
        // segue na Venda cancelada W e e so por ele que o recebimento se liga a venda. V herda o recebido fora de W
        // (contra a data e a forma de W), senao entraria cheia e o sinal contaria duas vezes. A ligacao e Venda.VendaOrigemId,
        // gravada na reentrega: sobrevive a uma segunda reentrega. Reentrega anterior a coluna cai no pedido do aparelho
        // (Order.ErpVendaId), que so enxerga a ultima. W nunca muda, entao nao ha cadeia.
        private async Task<Dictionary<Guid, VendaDoPedido>> VendaCanceladaDeOrigemAsync(
            Guid empresaId, IReadOnlyList<Guid> vendaIds)
        {
            var gravadas = await db.Vendas.AsNoTracking()
                .Where(v => v.EmpresaId == empresaId && vendaIds.Contains(v.Id) && v.VendaOrigemId != null)
                .Join(db.Vendas.AsNoTracking(), v => v.VendaOrigemId, o => (Guid?)o.Id,
                      (v, o) => new { Nova = v.Id, o.Id, o.DataVenda, o.FormaPagamentoPrincipal, o.EmpresaId, o.CanceladaEm })
                .Where(x => x.EmpresaId == empresaId && x.CanceladaEm != null && x.Id != x.Nova)
                .ToListAsync();
            var resto = vendaIds.Except(gravadas.Select(x => x.Nova)).ToList();
            var ligacoes = resto.Count == 0 ? [] : await db.Set<Order>().AsNoTracking()
                .Where(o => o.EmpresaId == empresaId && o.ErpVendaId != null && o.ErpPedidoId != null
                            && resto.Contains(o.ErpVendaId.Value))
                .Join(db.Pedidos.AsNoTracking(), o => o.ErpPedidoId, p => (Guid?)p.Id, (o, p) => new { Nova = o.ErpVendaId!.Value, Antiga = p.VendaId, p.EmpresaId })
                .Where(x => x.EmpresaId == empresaId && x.Antiga != null && x.Antiga != x.Nova)
                .Join(db.Vendas.AsNoTracking(), x => x.Antiga, v => (Guid?)v.Id,
                      (x, v) => new { x.Nova, v.Id, v.DataVenda, v.FormaPagamentoPrincipal, v.EmpresaId, v.CanceladaEm })
                .Where(x => x.EmpresaId == empresaId && x.CanceladaEm != null)
                .ToListAsync();
            return gravadas.Concat(ligacoes).GroupBy(x => x.Nova)
                .ToDictionary(g => g.Key, g => { var x = g.First(); return new VendaDoPedido(x.Id, x.DataVenda, x.FormaPagamentoPrincipal); });
        }

        // Por venda com pedido ligado: o total do pedido, o recebido fora dela e, dele, a parte paga no iFood.
        private async Task<Dictionary<Guid, PedidoDaVenda>> PedidosDasVendasAsync(
            Guid empresaId, IReadOnlyList<VendaDoPedido> vendas)
        {
            if (vendas.Count == 0) return [];
            var origem = await VendaCanceladaDeOrigemAsync(empresaId, vendas.Select(v => v.Id).ToList());
            var efetiva = vendas.ToDictionary(v => v.Id, v => origem.GetValueOrDefault(v.Id) ?? v);
            var porEfetiva = efetiva.Values.DistinctBy(v => v.Id).ToDictionary(v => v.Id);
            var ids = porEfetiva.Keys.ToList();
            var totais = (await db.Pedidos.AsNoTracking()
                    .Where(p => p.EmpresaId == empresaId && p.VendaId != null && ids.Contains(p.VendaId.Value))
                    .Select(p => new { VendaId = p.VendaId!.Value, p.Total, p.Origem })
                    .ToListAsync())
                .GroupBy(p => p.VendaId).ToDictionary(g => g.Key,
                    g => g.Any(p => p.Origem == Pedido.OrigemDoAparelho) ? (decimal?)null : g.Sum(p => p.Total.Valor));
            if (totais.Count == 0) return [];
            var recebimentos = await PagamentosQueContam(empresaId, null)
                .Where(x => x.Pedido.VendaId != null && ids.Contains(x.Pedido.VendaId.Value))
                .Select(x => new { VendaId = x.Pedido.VendaId!.Value, x.Pagamento.PagoEm, x.Pagamento.Metodo, x.Pagamento.Valor })
                .ToListAsync();
            var foraPorEfetiva = recebimentos
                .Where(r => !RepresentadoPelaVenda(r.PagoEm, r.Metodo, porEfetiva[r.VendaId].DataVenda, porEfetiva[r.VendaId].Forma))
                .GroupBy(r => r.VendaId)
                .ToDictionary(g => g.Key, g => (IReadOnlyList<RecebimentoFora>)g.Select(r => new RecebimentoFora(r.PagoEm, r.Metodo, r.Valor)).ToList());
            return efetiva
                .Where(e => totais.ContainsKey(e.Value.Id))
                .ToDictionary(e => e.Key, e =>
                {
                    return new PedidoDaVenda(totais[e.Value.Id], foraPorEfetiva.GetValueOrDefault(e.Value.Id) ?? []);
                });
        }

        // ── Linhas para a lista "Movimentos do dia" (BUG-5) ───────────
        // Mesma seleção das queries de total acima (mesma janela/filtros), mas devolve as linhas
        // individuais — garante que a soma das linhas exibidas == total somado ao saldo.

        public async Task<IReadOnlyList<Venda>> GetVendasNoIntervaloAsync(Guid empresaId, DateTime iniUtc, DateTime fimUtc, Guid? lojaId = null)
        {
            var q = db.Vendas.AsNoTracking()
                .Where(v => v.EmpresaId == empresaId && v.Natureza == NaturezaMovimentacaoEstoque.Venda
                            && v.DataVenda >= iniUtc && v.DataVenda < fimUtc);
            if (lojaId.HasValue) q = q.Where(v => v.LojaId == lojaId);
            var vendas = await q.OrderBy(v => v.DataVenda).ToListAsync();
            // #2708/#2714: a linha leva o que a venda pôs no caixa naquele dia, igual ao total. A venda já paga
            // inteira fora dela (sinal do valor todo) não vira linha de zero. Entidades sem rastreio: nada é gravado.
            var pedidos = await PedidosDasVendasAsync(empresaId,
                vendas.Select(v => new VendaDoPedido(v.Id, v.DataVenda, v.FormaPagamentoPrincipal)).ToList());
            if (pedidos.Count == 0) return vendas;
            var linhas = new List<Venda>(vendas.Count);
            foreach (var venda in vendas)
            {
                if (!pedidos.TryGetValue(venda.Id, out var pedido)) { linhas.Add(venda); continue; }
                var noCaixa = ValorNoCaixa(venda.ValorTotal, pedido);
                if (noCaixa == 0m) continue;
                venda.ValorTotal = Dinheiro.FromDecimal(noCaixa);
                linhas.Add(venda);
            }
            return linhas;
        }

        public async Task<IReadOnlyList<PedidoPagamento>> GetPagamentosPedidosListaNoIntervaloAsync(Guid empresaId, DateTime iniUtc, DateTime fimUtc, Guid? lojaId = null)
        {
            // #2082 B16: o mesmo SELECT traz o pedido de cada pagamento (a linha do caixa mostra o número do dia e o
            // cliente), em vez de um GetById por linha.
            // Mesma seleção do total (#926/#2708/#2714), para a soma das linhas exibidas casar com o SaldoEsperado.
            var linhas = await EntradasNoCaixa(empresaId, lojaId)
                .Where(x => x.Pagamento.PagoEm >= iniUtc && x.Pagamento.PagoEm < fimUtc)
                .OrderBy(x => x.Pagamento.PagoEm)
                .Select(x => new
                {
                    x.Pagamento, x.Pedido,
                    DataVenda = db.Vendas.Where(v => v.Id == x.Pedido.VendaId).Select(v => (DateTime?)v.DataVenda).FirstOrDefault(),
                    FormaVenda = db.Vendas.Where(v => v.Id == x.Pedido.VendaId).Select(v => v.FormaPagamentoPrincipal).FirstOrDefault()
                })
                .ToListAsync();
            foreach (var linha in linhas) linha.Pagamento.Pedido = linha.Pedido;
            return linhas.Where(l => !RepresentadoPelaVenda(l.Pagamento.PagoEm, l.Pagamento.Metodo, l.DataVenda, l.FormaVenda))
                .Select(l => l.Pagamento).ToList();
        }

        // #1630-4: uma linha por venda estornada, na forma da venda, para a soma das linhas por forma
        // bater com o total (que ja desconta o estorno).
        public async Task<IReadOnlyList<VendaEstornadaCaixa>> GetVendasEstornadasNoIntervaloAsync(Guid empresaId, DateTime iniUtc, DateTime fimUtc, Guid? lojaId = null)
        {
            var abatimentos = await AbatimentosDoCaixaAsync(empresaId, iniUtc, fimUtc, lojaId);

            return abatimentos
                .GroupBy(s => s.VendaId)
                .Select(g => new VendaEstornadaCaixa(g.Key, g.Min(s => s.EstornadaEm), g.Sum(s => s.Valor), g.First().FormaPagamento, g.Any(s => s.Cancelada)))
                .OrderBy(e => e.EstornadaEm)
                .ToList();
        }
    }
}
