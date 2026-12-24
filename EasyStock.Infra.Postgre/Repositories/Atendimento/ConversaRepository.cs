using EasyStock.Domain.Sales;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Services.Atendimento;
using EasyStock.Application.UseCases.CriarPedido;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Entities.Pagamentos;
using EasyStock.Domain.Enums.Atendimento;
using EasyStock.Domain.Enums.Pagamentos;
using EasyStock.Infra.Postgre.Data;

namespace EasyStock.Infra.Postgre.Repositories.Atendimento;

/// <summary>
/// Persistencia de Conversa/Mensagem (S04). <c>empresaId</c> vai no WHERE de toda
/// consulta alem do filtro global do DbContext e do RLS (ADR-0010).
/// </summary>
public sealed class ConversaRepository(EasyStockDbContext db) : IConversaRepository
{
    public Task<Guid?> ObterIdPorPedidoAsync(Guid empresaId, Guid pedidoId, CancellationToken ct = default) =>
        db.AtendimentoConversas.Where(c => c.EmpresaId == empresaId && (c.PedidoEmAndamentoId == pedidoId || c.PedidosHistoricoIds.Contains(pedidoId)
            || db.LinksCardapioConversa.Any(l => l.EmpresaId == empresaId && l.ConversaId == c.Id && l.PedidoRegistradoId == pedidoId)))
            .Select(c => (Guid?)c.Id).FirstOrDefaultAsync(ct);

    public Task<Conversa?> ObterAbertaPorClienteNoCanalAsync(Guid empresaId, Guid clienteId, CanalConversa canal, CancellationToken ct = default) =>
        db.AtendimentoConversas.Where(c => c.EmpresaId == empresaId && c.ClienteId == clienteId
            && c.Canal == canal && c.Situacao != SituacaoConversa.Encerrada)
            .OrderByDescending(c => c.IniciadaEm).FirstOrDefaultAsync(ct);

    public Task TravarContatoAsync(Guid empresaId, string contato, CancellationToken ct = default)
    {
        var chave = $"chat-site:{empresaId:N}:{contato}";
        return db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtext({chave}))", ct);
    }

    private const int MaxMensagens = 500;
    private const int MaxPagina = 200;

    public Task<Conversa?> ObterPorIdAsync(Guid empresaId, Guid id, CancellationToken ct = default) =>
        db.AtendimentoConversas.FirstOrDefaultAsync(c => c.EmpresaId == empresaId && c.Id == id, ct);

    public async Task<Conversa?> ObterPorIdComLockAsync(Guid empresaId, Guid id, CancellationToken ct = default)
    {
        var conversa = await db.AtendimentoConversas.FromSqlInterpolated($"""
            SELECT * FROM atendimento_conversas WHERE "EmpresaId" = {empresaId} AND "Id" = {id} FOR UPDATE
            """).SingleOrDefaultAsync(ct);
        // A primeira leitura serve para travar o contato. Outra requisição pode ter reaberto enquanto esperávamos.
        if (conversa is not null) await db.Entry(conversa).ReloadAsync(ct);
        return conversa;
    }

    public async Task<Guid?> TravarParaPedidoAsync(Guid empresaId, Guid id, CancellationToken ct = default)
    {
        // Leitura escalar de propósito: a entidade já rastreada no escopo (webhook, console) não é
        // relida pelo EF, e recarregá-la descartaria mudanças pendentes. Só esta coluna decide.
        var linhas = await db.Database
            .SqlQuery<Guid?>($"""
                SELECT "PedidoEmAndamentoId" AS "Value"
                FROM atendimento_conversas
                WHERE "EmpresaId" = {empresaId} AND "Id" = {id}
                FOR UPDATE
                """)
            .ToListAsync(ct);
        return linhas.Count == 0 ? null : linhas[0];
    }

    public Task<SituacaoConversa?> ObterSituacaoAsync(Guid empresaId, Guid id, CancellationToken ct = default) =>
        db.AtendimentoConversas
            .AsNoTracking()
            .Where(c => c.EmpresaId == empresaId && c.Id == id)
            .Select(c => (SituacaoConversa?)c.Situacao)
            .FirstOrDefaultAsync(ct);

    public Task<Conversa?> ObterAbertaPorContatoAsync(Guid empresaId, CanalConversa canal, string contatoIdExterno, CancellationToken ct = default)
    {
        var (contato, grafias) = GrafiasDoContato(canal, contatoIdExterno);
        return db.AtendimentoConversas
            .Where(c => c.EmpresaId == empresaId
                        && c.Canal == canal
                        && grafias.Contains(c.ContatoIdExterno)
                        && c.Situacao != SituacaoConversa.Encerrada)
            .OrderBy(c => c.ContatoIdExterno == contato ? 0 : 1)
            .FirstOrDefaultAsync(ct);
    }

    public Task<Conversa?> ObterUltimaEncerradaPorContatoAsync(Guid empresaId, CanalConversa canal, string contatoIdExterno, CancellationToken ct = default)
    {
        var (_, grafias) = GrafiasDoContato(canal, contatoIdExterno);
        return db.AtendimentoConversas
            .Where(c => c.EmpresaId == empresaId
                        && c.Canal == canal
                        && grafias.Contains(c.ContatoIdExterno)
                        && c.Situacao == SituacaoConversa.Encerrada)
            .OrderByDescending(c => c.EncerradaEm)
            .FirstOrDefaultAsync(ct);
    }

    private static (string Contato, string[] Grafias) GrafiasDoContato(CanalConversa canal, string contatoIdExterno)
    {
        var contato = Conversa.NormalizarContato(canal, contatoIdExterno);
        // #1290: no WhatsApp o mesmo celular aparece com e sem o nono dígito (wa_id da Meta x cadastro).
        // string[] de propósito: o Npgsql manda array como parâmetro (= ANY), sem tipo gerado pelo compilador.
        string[] grafias = canal == CanalConversa.WhatsApp
            ? [.. NormalizadorTelefone.VariantesContatoWhatsApp(contato)]
            : [contato];
        return (contato, grafias);
    }

    public async Task<ConversaComMensagens?> ObterComMensagensAsync(Guid empresaId, Guid id, int ultimasN, CancellationToken ct = default)
    {
        var conversa = await ObterPorIdAsync(empresaId, id, ct);
        if (conversa is null) return null;

        var take = Math.Clamp(ultimasN, 1, MaxMensagens);
        var ultimas = await db.AtendimentoMensagens
            .AsNoTracking()
            .Where(m => m.EmpresaId == empresaId && m.ConversaId == id)
            .OrderByDescending(m => m.EnviadaEm)
            .ThenByDescending(m => m.Id)
            .Take(take)
            .ToListAsync(ct);

        ultimas.Reverse(); // cronologica: a mais nova por ultimo
        return new ConversaComMensagens(conversa, ultimas);
    }

    public async Task<IReadOnlyList<Conversa>> ListarAsync(
        Guid empresaId,
        SituacaoConversa? situacao,
        int pagina,
        int tamanhoPagina,
        CancellationToken ct = default)
    {
        var paginaEfetiva = Math.Max(pagina, 1);
        var tamanho = Math.Clamp(tamanhoPagina, 1, MaxPagina);

        var query = db.AtendimentoConversas
            .AsNoTracking()
            .Where(c => c.EmpresaId == empresaId);

        if (situacao is { } s)
            query = query.Where(c => c.Situacao == s);

        return await query
            .OrderByDescending(c => c.UltimaMensagemEm)
            .ThenByDescending(c => c.Id) // #1787: empate no instante não repete nem pula conversa entre páginas
            .Skip((paginaEfetiva - 1) * tamanho)
            .Take(tamanho)
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<ConversaInboxItem>> ListarInboxAsync(
        Guid empresaId,
        SituacaoConversa? situacao,
        string? busca,
        FiltroResponsavel? responsavel,
        int pagina,
        int tamanhoPagina,
        CancellationToken ct = default)
    {
        var paginaEfetiva = Math.Max(pagina, 1);
        var tamanho = Math.Clamp(tamanhoPagina, 1, MaxPagina);

        var query = db.AtendimentoConversas
            .AsNoTracking()
            .Where(c => c.EmpresaId == empresaId);

        if (situacao is { } s)
            query = query.Where(c => c.Situacao == s);

        if (responsavel is not null)
            query = query.Where(c => c.AssumidaPorUsuarioId == responsavel.UsuarioId);

        if (string.IsNullOrWhiteSpace(busca))
        {
            // #2921: conversa aberta so para montar pedido na tela, sem nenhuma mensagem da cliente, fica fora da fila.
            query = query.Where(c => c.UltimaMensagemEntradaEm != null);
        }
        else
        {
            var termo = busca.Trim();
            var padrao = PadraoILike.Contendo(BuscaTextual.Normalizar(termo));
            var digitos = BuscaTextual.DigitosTelefone(termo);
            var buscaId = Guid.TryParse(termo, out var id);
            var buscaNumero = long.TryParse(termo.TrimStart('#'), out var numero);
            query = query.Where(c => (buscaId && c.Id == id) || (buscaNumero && c.NumeroComanda == numero)
                                     || EF.Functions.ILike(EasyStockDbContext.TraduzirTexto((c.ContatoNome ?? string.Empty).ToLower(), BuscaTextual.Acentos, BuscaTextual.SemAcentos), padrao, PadraoILike.Escape)
                                     || EF.Functions.ILike(c.ContatoIdExterno, padrao, PadraoILike.Escape)
                                     || (digitos.Length >= 3 && EasyStockDbContext.TraduzirTexto(c.ContatoIdExterno, BuscaTextual.MascaraTelefone, "").Contains(digitos)));
        }

        // #1575: só as colunas do resumo. O ContextoJson (jsonb do carrinho) fica no banco: a inbox faz polling.
        var linhas = await query
            .OrderByDescending(c => c.UltimaMensagemEm)
            .ThenByDescending(c => c.Id) // #1787: empate no instante não repete nem pula conversa entre páginas
            .Skip((paginaEfetiva - 1) * tamanho)
            .Take(tamanho)
            .Select(c => new
            {
                c.Id, c.NumeroComanda, c.EmpresaId, c.Canal, c.ContatoIdExterno, c.ContatoNome, c.ClienteId, c.Situacao, c.NaoLidas,
                c.UltimaMensagemEm, c.UltimaMensagemEntradaEm, c.PedidoEmAndamentoId, c.AssumidaPorUsuarioId, c.MotivoEscalada,
                c.Assunto, c.VinculoRevisao, c.VinculoEmRevisao, c.IniciadaEm, // #1432: assunto do último e-mail, para o cartão da conversa
                AssumidaPorNome = db.UsuariosEmpresas
                    .Where(ue => ue.EmpresaId == empresaId && ue.UsuarioId == c.AssumidaPorUsuarioId)
                    .Select(ue => ue.Usuario!.Nome).FirstOrDefault(),
                AguardaResposta = c.Situacao != SituacaoConversa.Encerrada && db.AtendimentoMensagens
                    .Where(m => m.EmpresaId == empresaId && m.ConversaId == c.Id)
                    .Where(UltimaPalavraConversa.Conta)
                    .OrderByDescending(m => m.EnviadaEm).ThenByDescending(m => m.Id)
                    .Select(m => (DirecaoMensagem?)m.Direcao).FirstOrDefault() == DirecaoMensagem.Entrada,
                UltimaPalavraEm = db.AtendimentoMensagens
                    .Where(m => m.EmpresaId == empresaId && m.ConversaId == c.Id)
                    .Where(UltimaPalavraConversa.Conta).Where(UltimaPalavraConversa.NaoEAvisoAutomatico)
                    .Max(m => (DateTime?)m.EnviadaEm),
                UltimoTexto = db.AtendimentoMensagens
                    .Where(m => m.EmpresaId == empresaId && m.ConversaId == c.Id)
                    .Where(m => m.Autor != AutorMensagem.Sistema || m.ExternoId == null
                        || (!m.ExternoId.StartsWith(EasyStock.Application.UseCases.Atendimento.ChatSite.EnviarMensagemVisitanteUseCase.PrefixoConfirmacaoRecebimento)
                            && !m.ExternoId.StartsWith(EasyStock.Application.UseCases.Atendimento.Comanda.ComandaClienteUseCase.PrefixoAvisoChatSite)))
                    .OrderByDescending(m => m.EnviadaEm)
                    .ThenByDescending(m => m.Id)
                    .Select(m => m.Texto)
                    .FirstOrDefault(),
                // O mesmo texto que a rota do pedido da conversa devolve em "status" (Pedido.Status, sem conversão).
                FotoClienteChave = db.Clientes.Where(cliente => cliente.EmpresaId == empresaId && cliente.Id == c.ClienteId)
                    .Select(cliente => cliente.FotoChave).FirstOrDefault(),
                PedidoStatus = db.Pedidos
                    .Where(p => p.EmpresaId == empresaId && p.Id == c.PedidoEmAndamentoId)
                    .Select(p => p.Status).FirstOrDefault(),
                PedidoDoSite = c.PedidoEmAndamentoId == null ? (bool?)null
                    : db.Pedidos.Where(OrigemPedido.FeitoPeloClienteNoSite).Any(p => p.EmpresaId == empresaId && p.Id == c.PedidoEmAndamentoId),
                // #4072: a cobrança que a rota do pedido mostra (pendente, senão paga, senão a última), sem o registro de pagamento a menor.
                PedidoLinkExpiraEm = db.CobrancasPedido
                    .Where(k => k.EmpresaId == empresaId && k.PedidoId == c.PedidoEmAndamentoId
                        && (k.Provedor != CobrancaPedido.ProvedorMercadoPago || k.ReferenciaExterna != null))
                    .OrderBy(k => k.Status == StatusCobrancaPedido.Pendente ? 0 : k.Status == StatusCobrancaPedido.Paga ? 1 : 2)
                    .ThenByDescending(k => k.CriadaEm)
                    .Select(k => k.Status == StatusCobrancaPedido.Pendente || k.Status == StatusCobrancaPedido.Expirada ? k.ExpiraEm : null)
                    .FirstOrDefault(),
                // #2461 e #3538: mesma regra de lead do ClienteRepository (pedido gerado já faz cliente); nulo sem cadastro.
                TemPedido = c.ClienteId == null ? (bool?)null
                    : db.Pedidos.Where(RegraDeCliente.Pedido).Any(p => p.EmpresaId == empresaId && p.ClienteId == c.ClienteId),
                // #3972: colunas soltas do owned type (sem origem, tudo nulo); o id de clique não sai do banco, só se existe.
                OrigemPlataforma = c.OrigemAnuncio!.Plataforma, OrigemVia = c.OrigemAnuncio.Via, OrigemFonte = c.OrigemAnuncio.Fonte,
                OrigemMeio = c.OrigemAnuncio.Meio, OrigemCampanha = c.OrigemAnuncio.Campanha, OrigemTitulo = c.OrigemAnuncio.TituloAnuncio,
                OrigemTipoIdClique = c.OrigemAnuncio.TipoIdClique,
            })
            .ToListAsync(ct);

        return linhas.Select(l => new ConversaInboxItem(
            l.Id, l.EmpresaId, l.Canal, l.ContatoIdExterno, l.ContatoNome, l.ClienteId, l.Situacao, l.NaoLidas,
            l.UltimaMensagemEm, l.UltimaMensagemEntradaEm, l.PedidoEmAndamentoId, l.AssumidaPorUsuarioId, l.MotivoEscalada,
            l.UltimoTexto, l.AguardaResposta, l.AssumidaPorNome, l.PedidoStatus, l.NumeroComanda, l.Assunto, l.FotoClienteChave, l.VinculoRevisao, l.VinculoEmRevisao, l.TemPedido,
            l.OrigemPlataforma is null ? null
                : new OrigemContato(l.OrigemPlataforma, l.OrigemVia!, l.OrigemFonte, l.OrigemMeio, l.OrigemCampanha, l.OrigemTitulo, l.OrigemTipoIdClique is not null),
            l.IniciadaEm, l.UltimaPalavraEm, l.PedidoDoSite,
            // #4072: link vencido só diz algo do pedido que ainda espera pagamento.
            l.PedidoStatus == StatusPedidoMapper.AguardandoPagamento ? l.PedidoLinkExpiraEm : null)).ToList();
    }

    public async Task<IReadOnlyList<Mensagem>> ListarMensagensAsync(
        Guid empresaId,
        Guid conversaId,
        DateTime? antesDe,
        int limite,
        CancellationToken ct = default)
    {
        var query = db.AtendimentoMensagens
            .AsNoTracking()
            .Where(m => m.EmpresaId == empresaId && m.ConversaId == conversaId);

        if (antesDe is { } cursor) // UTC: o use case normaliza
            query = query.Where(m => m.EnviadaEm < cursor);

        var pagina = await query
            .OrderByDescending(m => m.EnviadaEm)
            .ThenByDescending(m => m.Id)
            .Take(Math.Clamp(limite, 1, MaxMensagens))
            .ToListAsync(ct);

        pagina.Reverse(); // cronologica: a mais nova por ultimo
        return pagina;
    }

    public async Task<IReadOnlyList<Mensagem>> ListarMensagensDepoisAsync(
        Guid empresaId,
        Guid conversaId,
        DateTime? depoisDe,
        int limite,
        CancellationToken ct = default)
    {
        var query = db.AtendimentoMensagens
            .AsNoTracking()
            .Where(m => m.EmpresaId == empresaId && m.ConversaId == conversaId);

        if (depoisDe is { } cursor) // UTC: o use case normaliza
            query = query.Where(m => m.EnviadaEm > cursor);

        return await query
            .OrderBy(m => m.EnviadaEm)
            .ThenBy(m => m.Id)
            .Take(Math.Clamp(limite, 1, MaxMensagens))
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<Conversa>> ListarPorClienteAsync(Guid empresaId, Guid clienteId, int max = 5, CancellationToken ct = default) =>
        await db.AtendimentoConversas
            .AsNoTracking()
            .Where(c => c.EmpresaId == empresaId && c.ClienteId == clienteId)
            .OrderByDescending(c => c.UltimaMensagemEm)
            .Take(Math.Clamp(max, 1, MaxPagina))
            .ToListAsync(ct);

    public Task<Mensagem?> ObterMensagemPorExternoIdAsync(Guid empresaId, string externoId, CancellationToken ct = default) =>
        db.AtendimentoMensagens.FirstOrDefaultAsync(m => m.EmpresaId == empresaId && m.ExternoId == externoId, ct);

    public Task<Mensagem?> ObterMensagemAsync(Guid empresaId, Guid conversaId, Guid mensagemId, CancellationToken ct = default) =>
        db.AtendimentoMensagens.AsNoTracking().FirstOrDefaultAsync(
            m => m.EmpresaId == empresaId && m.ConversaId == conversaId && m.Id == mensagemId, ct);

    public async Task<Mensagem?> ObterMensagemComLockAsync(Guid empresaId, Guid conversaId, Guid mensagemId, CancellationToken ct = default)
    {
        var mensagem = await db.AtendimentoMensagens.FromSqlInterpolated($"""
            SELECT * FROM atendimento_mensagens
            WHERE "EmpresaId" = {empresaId} AND "ConversaId" = {conversaId} AND "Id" = {mensagemId} FOR UPDATE
            """).SingleOrDefaultAsync(ct);
        // A leitura serve para travar. A instância já rastreada não é relida pelo EF: a varredura pode tê-la mudado (#1599).
        if (mensagem is not null) await db.Entry(mensagem).ReloadAsync(ct);
        return mensagem;
    }

    // SQL cru de propósito: FOR UPDATE SKIP LOCKED não sai do LINQ. IgnoreQueryFilters mantém o SQL sem
    // composição; o serviço de reenvio é cross-tenant e roda com bypass de RLS ligado pelo host (S57).
    public async Task<IReadOnlyList<Mensagem>> ListarReenviosVencidosComLockAsync(DateTime agora, int limite, CancellationToken ct = default) =>
        await db.AtendimentoMensagens
            .FromSqlInterpolated($"""
                SELECT * FROM atendimento_mensagens
                WHERE "Status" = {(int)StatusMensagem.Falhou} AND "ProximoReenvioEm" <= {agora}
                ORDER BY "ProximoReenvioEm"
                LIMIT {limite}
                FOR UPDATE SKIP LOCKED
                """)
            .IgnoreQueryFilters()
            .ToListAsync(ct);

    // SQL cru: FOR UPDATE SKIP LOCKED não sai do LINQ. Cross-tenant, com bypass de RLS ligado pelo host (#1562).
    // Só a intenção de modelo tem ModeloJson: nota interna e texto também ficam pendentes e não entram.
    public async Task<IReadOnlyList<Mensagem>> ListarIntencoesModeloSemDesfechoComLockAsync(DateTime gravadaAntesDe, int limite, CancellationToken ct = default) =>
        await db.AtendimentoMensagens
            .FromSqlInterpolated($"""
                SELECT * FROM atendimento_mensagens
                WHERE "Status" = {(int)StatusMensagem.Pendente} AND "ModeloJson" IS NOT NULL AND "EnviadaEm" < {gravadaAntesDe}
                ORDER BY "EnviadaEm"
                LIMIT {limite}
                FOR UPDATE SKIP LOCKED
                """)
            .IgnoreQueryFilters()
            .ToListAsync(ct);

    // SQL cru: FOR UPDATE SKIP LOCKED não sai do LINQ. Cross-tenant, com bypass de RLS ligado pelo host (#1397).
    public async Task<IReadOnlyList<Mensagem>> ListarMidiasPendentesComLockAsync(DateTime agora, int limite, CancellationToken ct = default) =>
        await db.AtendimentoMensagens
            .FromSqlInterpolated($"""
                SELECT * FROM atendimento_mensagens
                WHERE "ProximaTentativaMidiaEm" <= {agora} AND "MidiaChave" IS NULL
                ORDER BY "ProximaTentativaMidiaEm"
                LIMIT {limite}
                FOR UPDATE SKIP LOCKED
                """)
            .IgnoreQueryFilters()
            .ToListAsync(ct);

    // Pedido que ainda pede a atenção da loja segura a conversa; entregue, cancelado e rascunho não seguram. #4072: vale
    // para todo pedido da conversa, não só o mais novo: o anterior pode estar em preparo quando o novo é cancelado.
    private static readonly string[] StatusDePedidoEmAndamento =
    [
        StatusPedidoMapper.AguardandoPagamento, StatusPedidoMapper.AguardandoAprovacaoBaba, StatusPedidoMapper.AprovadoBaba,
        StatusPedidoMapper.Aguardando, StatusPedidoMapper.Preparando, StatusPedidoMapper.Pronto, StatusPedidoMapper.SaiuParaEntrega,
    ];

    // #3746: o mesmo critério do pulsoDoHall do console (Assumida e, aguarda resposta ou sem dona). Quem falou por último
    // vem de UltimaPalavraConversa, como na inbox. Desde: a mensagem da cliente que espera; sem dona e respondida,
    // a última mensagem da conversa. O filtro roda no banco; só as conversas que pedem a equipe voltam, e o Min sai em memória.
    public async Task<ConversasAguardando> ContarAguardandoAtendimentoAsync(Guid empresaId, CancellationToken ct = default)
    {
        var desde = await db.AtendimentoConversas.AsNoTracking()
            .Where(c => c.EmpresaId == empresaId && c.Situacao != SituacaoConversa.Encerrada)
            .Select(c => new
            {
                c.AssumidaPorUsuarioId,
                c.UltimaMensagemEm,
                UltimaDirecao = db.AtendimentoMensagens
                    .Where(m => m.EmpresaId == empresaId && m.ConversaId == c.Id)
                    .Where(UltimaPalavraConversa.Conta)
                    .OrderByDescending(m => m.EnviadaEm).ThenByDescending(m => m.Id)
                    .Select(m => (DirecaoMensagem?)m.Direcao).FirstOrDefault(),
                UltimaEnviadaEm = db.AtendimentoMensagens
                    .Where(m => m.EmpresaId == empresaId && m.ConversaId == c.Id)
                    .Where(UltimaPalavraConversa.Conta)
                    .OrderByDescending(m => m.EnviadaEm).ThenByDescending(m => m.Id)
                    .Select(m => (DateTime?)m.EnviadaEm).FirstOrDefault(),
            })
            .Where(x => x.UltimaDirecao == DirecaoMensagem.Entrada || x.AssumidaPorUsuarioId == null)
            .Select(x => x.UltimaDirecao == DirecaoMensagem.Entrada ? x.UltimaEnviadaEm!.Value : x.UltimaMensagemEm)
            .ToListAsync(ct);

        return new ConversasAguardando(desde.Count, desde.Count == 0 ? null : desde.Min());
    }

    public async Task<IReadOnlyList<ConversaVencida>> ListarVencidasParaEncerrarAsync(
        DateTime semMensagemDesde, DateTime clienteSemRespostaDesde, int limite, CancellationToken ct = default) =>
        await db.AtendimentoConversas.IgnoreQueryFilters().AsNoTracking()
            .Where(c => c.Situacao != SituacaoConversa.Encerrada)
            // #4072: o relógio é o da última palavra (sem nenhuma, o início): aviso automático não segura a conversa.
            .Select(c => new
            {
                Conversa = c,
                PalavraEm = db.AtendimentoMensagens.IgnoreQueryFilters()
                    .Where(m => m.EmpresaId == c.EmpresaId && m.ConversaId == c.Id)
                    .Where(UltimaPalavraConversa.Conta).Where(UltimaPalavraConversa.NaoEAvisoAutomatico)
                    .Max(m => (DateTime?)m.EnviadaEm) ?? c.IniciadaEm,
            })
            .Where(x => x.PalavraEm < semMensagemDesde)
            .Select(x => new { x.PalavraEm, C = x.Conversa })
            .Where(x => (x.C.UltimaMensagemEntradaEm == null || x.C.UltimaMensagemEntradaEm < semMensagemDesde)
                && (x.PalavraEm < clienteSemRespostaDesde
                    || db.AtendimentoMensagens.IgnoreQueryFilters()
                        .Where(m => m.EmpresaId == x.C.EmpresaId && m.ConversaId == x.C.Id)
                        .Where(UltimaPalavraConversa.Conta)
                        .OrderByDescending(m => m.EnviadaEm).ThenByDescending(m => m.Id)
                        .Select(m => (DirecaoMensagem?)m.Direcao).FirstOrDefault() != DirecaoMensagem.Entrada)
                && !db.Pedidos.IgnoreQueryFilters().Any(p => p.EmpresaId == x.C.EmpresaId
                    && (p.Id == x.C.PedidoEmAndamentoId || x.C.PedidosHistoricoIds.Contains(p.Id))
                    && StatusDePedidoEmAndamento.Contains(p.Status)))
            .OrderBy(x => x.PalavraEm).ThenBy(x => x.C.Id)
            .Take(Math.Clamp(limite, 1, 1000))
            .Select(x => new ConversaVencida(x.C.EmpresaId, x.C.Id))
            .ToListAsync(ct);

    public async Task<bool> ClienteFalouPorUltimoAsync(Guid empresaId, Guid conversaId, CancellationToken ct = default) =>
        await db.AtendimentoMensagens.AsNoTracking()
            .Where(m => m.EmpresaId == empresaId && m.ConversaId == conversaId)
            .Where(UltimaPalavraConversa.Conta)
            .OrderByDescending(m => m.EnviadaEm).ThenByDescending(m => m.Id)
            .Select(m => (DirecaoMensagem?)m.Direcao).FirstOrDefaultAsync(ct) == DirecaoMensagem.Entrada;

    public Task<DateTime?> ObterUltimaPalavraEmAsync(Guid empresaId, Guid conversaId, CancellationToken ct = default) =>
        db.AtendimentoMensagens.AsNoTracking()
            .Where(m => m.EmpresaId == empresaId && m.ConversaId == conversaId)
            .Where(UltimaPalavraConversa.Conta).Where(UltimaPalavraConversa.NaoEAvisoAutomatico)
            .MaxAsync(m => (DateTime?)m.EnviadaEm, ct);

    public Task<bool> TemPedidoEmAndamentoAsync(Guid empresaId, Guid conversaId, CancellationToken ct = default) =>
        db.AtendimentoConversas.AsNoTracking().AnyAsync(c => c.EmpresaId == empresaId && c.Id == conversaId
            && db.Pedidos.Any(p => p.EmpresaId == empresaId
                && (p.Id == c.PedidoEmAndamentoId || c.PedidosHistoricoIds.Contains(p.Id))
                && StatusDePedidoEmAndamento.Contains(p.Status)), ct);

    public Task<bool> ExisteAguardandoClienteAsync(
        Guid empresaId, CanalConversa canal, string contatoIdExterno, Guid? clienteId, DateTime desde, CancellationToken ct = default) =>
        db.AtendimentoMensagens
            .Where(m => m.EmpresaId == empresaId && m.Status == StatusMensagem.Falhou && m.AguardaClienteDesde > desde)
            .Join(db.AtendimentoConversas.Where(c => c.EmpresaId == empresaId && c.Canal == canal),
                m => m.ConversaId, c => c.Id, (m, c) => c)
            .AnyAsync(c => c.ContatoIdExterno == contatoIdExterno || (clienteId != null && c.ClienteId == clienteId), ct);

    // SQL cru: FOR UPDATE OF m SKIP LOCKED não sai do LINQ. Cross-tenant, com bypass de RLS ligado pelo host (S58).
    // O contato pode ter escrito numa conversa nova; o cliente vinculado cobre o celular com e sem o nono dígito.
    public async Task<IReadOnlyList<Mensagem>> ListarAguardandoComRespostaComLockAsync(int limite, CancellationToken ct = default) =>
        await db.AtendimentoMensagens
            .FromSqlInterpolated($"""
                SELECT m.* FROM atendimento_mensagens m
                JOIN atendimento_conversas c0 ON c0."Id" = m."ConversaId"
                WHERE m."Status" = {(int)StatusMensagem.Falhou} AND m."AguardaClienteDesde" IS NOT NULL
                  AND EXISTS (
                    SELECT 1 FROM atendimento_conversas c
                    WHERE c."EmpresaId" = c0."EmpresaId" AND c."Canal" = c0."Canal"
                      AND (c."ContatoIdExterno" = c0."ContatoIdExterno" OR (c0."ClienteId" IS NOT NULL AND c."ClienteId" = c0."ClienteId"))
                      AND c."UltimaMensagemEntradaEm" > m."AguardaClienteDesde")
                ORDER BY m."AguardaClienteDesde"
                LIMIT {limite}
                FOR UPDATE OF m SKIP LOCKED
                """)
            .IgnoreQueryFilters()
            .ToListAsync(ct);

    public async Task<IReadOnlyList<MensagemNaoEntregue>> ListarNaoEntreguesAsync(Guid empresaId, int limite, CancellationToken ct = default) =>
        await db.AtendimentoMensagens.AsNoTracking()
            .Where(m => m.EmpresaId == empresaId && m.Direcao == DirecaoMensagem.Saida && m.Status == StatusMensagem.Falhou)
            .OrderByDescending(m => m.EnviadaEm)
            .Take(Math.Clamp(limite, 1, MaxPagina))
            .Join(db.AtendimentoConversas.AsNoTracking().Where(c => c.EmpresaId == empresaId),
                m => m.ConversaId, c => c.Id, (m, c) => new MensagemNaoEntregue(c, m))
            .ToListAsync(ct);

    public Task AddAsync(Conversa conversa, CancellationToken ct = default)
    {
        db.AtendimentoConversas.Add(conversa);
        return Task.CompletedTask;
    }

    public Task AddMensagemAsync(Mensagem mensagem, CancellationToken ct = default)
    {
        db.AtendimentoMensagens.Add(mensagem);
        return Task.CompletedTask;
    }

    public Task RemoverMensagemAsync(Mensagem mensagem, CancellationToken ct = default)
    {
        db.AtendimentoMensagens.Remove(mensagem);
        return Task.CompletedTask;
    }

    /// <remarks>
    /// Enxerga o que o change tracker já mudou e ainda não foi gravado: uma linha movida para esta conversa conta, e uma movida
    /// para outra (ou removida) não conta, mesmo que o banco ainda a mostre aqui (#3838, envio com mais de uma saída).
    /// </remarks>
    public async Task<bool> ExisteOutraMensagemAsync(Guid empresaId, Guid conversaId, Guid exceto, CancellationToken ct = default)
    {
        var rastreadas = db.ChangeTracker.Entries<Mensagem>().Where(e => e.Entity.EmpresaId == empresaId && e.Entity.Id != exceto).ToList();
        if (rastreadas.Any(e => e.State != EntityState.Deleted && e.Entity.ConversaId == conversaId)) return true;
        var sairam = rastreadas.Where(e => e.State == EntityState.Deleted || e.Entity.ConversaId != conversaId).Select(e => e.Entity.Id).ToList();
        return await db.AtendimentoMensagens.AsNoTracking()
            .AnyAsync(m => m.EmpresaId == empresaId && m.ConversaId == conversaId && m.Id != exceto && !sairam.Contains(m.Id), ct);
    }

    public Task<DateTime?> ObterInstanteDaUltimaMensagemDePessoaAsync(Guid empresaId, Guid conversaId, CancellationToken ct = default) =>
        db.AtendimentoMensagens.AsNoTracking()
            .Where(m => m.EmpresaId == empresaId && m.ConversaId == conversaId && !m.Programada
                && (m.Autor == AutorMensagem.Cliente || m.Autor == AutorMensagem.Dona || m.Autor == AutorMensagem.Atendente))
            .MaxAsync(m => (DateTime?)m.EnviadaEm, ct);
}
