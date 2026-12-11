using System.Security.Cryptography;
using System.Text;
using EasyStock.Domain.Entities.Mobile;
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

    /// <summary>Maior recuo aceito para o inicio da janela que o aparelho informa.</summary>
    public static readonly TimeSpan JanelaMaxima = TimeSpan.FromDays(31);

    /// <summary>Inicio da janela padrao dos pedidos: 30 dias antes do relogio do servidor (UTC).</summary>
    public DateTime InicioPadraoDaJanela() => relogio.GetUtcNow().UtcDateTime - JanelaDosPedidos;

    /// <summary>True se o inicio informado nao e futuro nem mais antigo que <see cref="JanelaMaxima"/>.</summary>
    public bool InicioValido(DateTime inicioUtc)
    {
        var agora = relogio.GetUtcNow().UtcDateTime;
        return inicioUtc <= agora && inicioUtc >= agora - JanelaMaxima;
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

        return [Resumir(TipoPedido, pedidos), Resumir(TipoCliente, clientes)];
    }

    private static ResumoDoTipo Resumir(string tipo, List<string> ids)
    {
        ids.Sort(StringComparer.Ordinal);
        var texto = new StringBuilder();
        foreach (var id in ids) texto.Append(id).Append('\n');
        return new ResumoDoTipo(tipo, ids.Count, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(texto.ToString()))));
    }
}
