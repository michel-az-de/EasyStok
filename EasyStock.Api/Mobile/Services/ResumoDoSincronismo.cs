using System.Security.Cryptography;
using System.Text;
using EasyStock.Domain.Entities.Mobile;
using EasyStock.Infra.Postgre.Data;

namespace EasyStock.Api.Mobile.Services;

/// <summary>Contagem e resumo (SHA-256 hex) de um tipo de registro visivel ao aparelho.</summary>
public sealed record ResumoDoTipo(string Tipo, int Contagem, string Resumo);

/// <summary>
/// #3726 (ADR-0073, fase 1): resumo deterministico por tipo dos registros que o aparelho ve, para o aparelho e o
/// servidor compararem o mesmo conjunto. So le; nao muda push nem pull. Sempre da empresa do aparelho e, como o pull,
/// da loja dele ou sem loja. O resumo e o SHA-256 de uma linha <c>id|ServerUpdatedAt.Ticks</c> por registro, em ordem
/// ordinal de id.
/// </summary>
public class ResumoDoSincronismo(EasyStockDbContext db, TimeProvider relogio)
{
    public const string TipoPedido = "pedido";
    public const string TipoCliente = "cliente";

    /// <summary>Janela dos pedidos conferidos, contada de hoje para tras (decisao do Felipe, 10/12/2026).</summary>
    public static readonly TimeSpan JanelaDosPedidos = TimeSpan.FromDays(30);

    public static readonly IReadOnlyList<string> Tipos = [TipoPedido, TipoCliente];

    public async Task<IReadOnlyList<ResumoDoTipo>> CalcularAsync(Guid empresaId, Guid lojaId, CancellationToken ct)
    {
        var inicioDaJanela = relogio.GetUtcNow().UtcDateTime - JanelaDosPedidos;

        // Pedido cancelado fica fora; a data de referencia e a do fato (FactAt) ou, sem ela, a de criacao.
        var pedidos = await db.Set<Order>().AsNoTracking()
            .Where(o => o.EmpresaId == empresaId && (o.LojaId == lojaId || o.LojaId == null)
                && o.Status != "cancelado" && (o.FactAt ?? o.CreatedAt) >= inicioDaJanela)
            .Select(o => new Versao(o.Id, o.ServerUpdatedAt))
            .ToListAsync(ct);

        var clientes = await db.Set<Client>().AsNoTracking()
            .Where(c => c.EmpresaId == empresaId && (c.LojaId == lojaId || c.LojaId == null))
            .Select(c => new Versao(c.Id, c.ServerUpdatedAt))
            .ToListAsync(ct);

        return [Resumir(TipoPedido, pedidos), Resumir(TipoCliente, clientes)];
    }

    private readonly record struct Versao(string Id, DateTime ServerUpdatedAt);

    private static ResumoDoTipo Resumir(string tipo, List<Versao> registros)
    {
        registros.Sort((a, b) => string.CompareOrdinal(a.Id, b.Id));
        var texto = new StringBuilder();
        foreach (var r in registros)
            texto.Append(r.Id).Append('|').Append(r.ServerUpdatedAt.Ticks).Append('\n');
        return new ResumoDoTipo(tipo, registros.Count, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(texto.ToString()))));
    }
}
