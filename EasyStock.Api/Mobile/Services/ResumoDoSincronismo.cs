using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using EasyStock.Domain.Entities.Mobile;
using EasyStock.Domain.Sales;
using EasyStock.Infra.Postgre.Data;

namespace EasyStock.Api.Mobile.Services;

/// <summary>Contagem e resumo (SHA-256 hex minusculo do conjunto de ids) de um tipo de registro visivel ao aparelho.</summary>
public sealed record ResumoDoTipo(string Tipo, int Contagem, string Resumo);

/// <summary>
/// #3726 (ADR-0073, fase 1): resumo deterministico por tipo dos registros que o aparelho ve, para o aparelho e o
/// servidor compararem o mesmo conjunto. So le; nao muda push nem pull. Sempre da empresa do aparelho e, como o pull,
/// da loja dele ou sem loja.
/// <para>
/// Contrato do resumo (o aparelho consegue reproduzi-lo): SHA-256, em hexadecimal minusculo, do texto UTF-8 formado
/// pelos ids em ordem ordinal, cada um seguido de <c>\n</c> (ex.: ids <c>a</c> e <c>b</c> dao o hash de
/// <c>"a\nb\n"</c>). Mede o CONJUNTO (falta ou sobra de registro), nao o conteudo: alterar um registro nao muda o hash.
/// A comparacao de conteudo entra com o feed numerado da fase 2.
/// </para>
/// </summary>
public class ResumoDoSincronismo(EasyStockDbContext db, TimeProvider relogio)
{
    public const string TipoPedido = "pedido";
    public const string TipoCliente = "cliente";

    /// <summary>Janela dos pedidos conferidos, contada de hoje para tras (decisao do Felipe, 10/12/2026).</summary>
    public static readonly TimeSpan JanelaDosPedidos = TimeSpan.FromDays(30);

    public static readonly IReadOnlyList<string> Tipos = [TipoPedido, TipoCliente];

    /// <summary>Desvio maximo aceito entre o inicio informado pelo aparelho e a janela padrao: o aparelho so alinha a borda.</summary>
    public static readonly TimeSpan DesvioMaximoDoInicio = TimeSpan.FromDays(1);

    private static readonly Regex TerminaEmOffset = new(@"(Z|[+-]\d{2}:\d{2})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Inicio da janela padrao dos pedidos: 30 dias antes do relogio do servidor (UTC).</summary>
    public DateTime InicioPadraoDaJanela() => relogio.GetUtcNow().UtcDateTime - JanelaDosPedidos;

    /// <summary>
    /// Le o inicio informado pelo aparelho: exige <c>Z</c> ou offset no texto (sem eles o fuso seria suposto) e so aceita
    /// desvio de ate <see cref="DesvioMaximoDoInicio"/> da janela padrao, entao a janela conferida tem de 29 a 31 dias.
    /// </summary>
    public bool TentarLerInicio(string? texto, out DateTime inicioUtc)
    {
        inicioUtc = default;
        var t = texto?.Trim();
        if (string.IsNullOrEmpty(t) || !TerminaEmOffset.IsMatch(t)
            || !DateTimeOffset.TryParse(t, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var valor))
            return false;
        var utc = valor.UtcDateTime;
        if ((utc - InicioPadraoDaJanela()).Duration() > DesvioMaximoDoInicio) return false;
        inicioUtc = utc;
        return true;
    }

    public async Task<IReadOnlyList<ResumoDoTipo>> CalcularAsync(
        Guid empresaId, Guid lojaId, DateTime inicioDaJanela, CancellationToken ct)
    {
        // Pedido cancelado fica fora; a data de referencia e a do fato (FactAt) ou, sem ela, a de criacao.
        var pedidos = await db.Set<Order>().AsNoTracking()
            .Where(o => o.EmpresaId == empresaId && (o.LojaId == lojaId || o.LojaId == null)
                && o.Status != "cancelado" && (o.FactAt ?? o.CreatedAt) >= inicioDaJanela)
            .Select(o => o.Id)
            .ToListAsync(ct);

        var clientes = await db.Set<Client>().AsNoTracking()
            .Where(c => c.EmpresaId == empresaId && (c.LojaId == lojaId || c.LojaId == null))
            .Select(c => c.Id)
            .ToListAsync(ct);

        pedidos.AddRange(await PedidosDoErpSemEspelhoAsync(empresaId, lojaId, inicioDaJanela, ct));
        clientes.AddRange(await ClientesDoErpSemEspelhoAsync(empresaId, ct));

        return [Resumir(TipoPedido, pedidos), Resumir(TipoCliente, clientes)];
    }

    /// <summary>
    /// #3734: <c>Pedido</c> do ERP que o pull reverso entrega ao aparelho sem espelho em <c>mobile_orders</c>, com o Id do
    /// ERP em texto (<c>Guid.ToString()</c>, o mesmo de <c>OrderDto.Id</c>). Filtro proprio, espelha as condicoes do
    /// <c>SyncReversePullService.AppendAsync</c> ("Pedidos web sem MobileOrderId", ~l.309-315): empresa, loja do aparelho ou
    /// sem loja, <c>MobileOrderId</c> nulo ou vazio e, na primeira carga, status diferente de cancelado. A janela
    /// (<c>CriadoEm &gt;= inicio</c>) e regra desta fase; o pull entrega o pedido em aberto de qualquer data.
    /// </summary>
    private async Task<List<string>> PedidosDoErpSemEspelhoAsync(Guid empresaId, Guid lojaId, DateTime inicio, CancellationToken ct)
    {
        var ids = await db.Set<Pedido>().IgnoreQueryFilters().AsNoTracking()
            .Where(p => p.EmpresaId == empresaId && (p.LojaId == lojaId || p.LojaId == null)
                && (p.MobileOrderId == null || p.MobileOrderId == "")
                && p.Status != StatusPedidoMapper.Cancelado && p.CriadoEm >= inicio)
            .Select(p => p.Id)
            .ToListAsync(ct);
        return ids.ConvertAll(id => id.ToString());
    }

    /// <summary>
    /// #3734: <c>Cliente</c> do ERP que o pull reverso entrega sem espelho (~l.271-278 do <c>SyncReversePullService</c>):
    /// da empresa, ATIVO e sem <c>mobile_clients.ErpClienteId</c> apontando para ele (em qualquer loja da empresa, como o
    /// pull). Regra desta fase: o cliente inativado depois de descer nao entra, mas o aparelho nunca o apaga; esse caso
    /// aparece como diferenca real na conferencia ate a fase 2.
    /// </summary>
    private async Task<List<string>> ClientesDoErpSemEspelhoAsync(Guid empresaId, CancellationToken ct)
    {
        var espelhados = db.Set<Client>().IgnoreQueryFilters().AsNoTracking()
            .Where(c => c.EmpresaId == empresaId && c.ErpClienteId != null)
            .Select(c => c.ErpClienteId!.Value);
        var ids = await db.Set<Cliente>().IgnoreQueryFilters().AsNoTracking()
            .Where(c => c.EmpresaId == empresaId && c.Ativo && !espelhados.Contains(c.Id))
            .Select(c => c.Id)
            .ToListAsync(ct);
        return ids.ConvertAll(id => id.ToString());
    }

    private static ResumoDoTipo Resumir(string tipo, List<string> ids)
    {
        // Sem repeticao: um id que apareca no espelho e no ERP conta uma vez.
        ids = ids.Distinct(StringComparer.Ordinal).ToList();
        ids.Sort(StringComparer.Ordinal);
        var texto = new StringBuilder();
        foreach (var id in ids) texto.Append(id).Append('\n');
        return new ResumoDoTipo(tipo, ids.Count, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(texto.ToString()))));
    }
}
