using System.Text.Json;

namespace EasyStock.Application.UseCases.ImpressaoAparelho;

/// <param name="Quantidade">Quantas impressoras o aparelho tinha, para a tela dizer o que vai copiar.</param>
public sealed record CopiaDeImpressorasResumo(string DeviceId, string? Label, int Quantidade, DateTime CapturadoEm);

/// <param name="Impressoras">O <c>cdb-impressoras.v2</c> do aparelho, opaco para o servidor.</param>
public sealed record CopiaDeImpressoras(
    string DeviceId, string? Label, int Quantidade, DateTime CapturadoEm, JsonElement Impressoras);

/// <summary>
/// #3638: aparelhos da loja que têm perfil de impressora para copiar.
///
/// A fonte é o backup que o app já envia (<c>POST api/mobile/devices/me/backup</c>): quem não enviou backup,
/// ou enviou sem impressora cadastrada, fica fora da lista — oferecer cópia vazia só confundiria o operador.
/// São duas consultas, nunca uma por aparelho, e o banco devolve só o perfil, não o snapshot. O teto existe
/// para a lista caber na tela: a loja com mais aparelhos vê os usados mais recentemente.
/// </summary>
public class ListarCopiasDeImpressorasUseCase(ICopiaImpressorasRepository repositorio)
{
    public const int MaximoDeAparelhos = 20;

    public async Task<IReadOnlyList<CopiaDeImpressorasResumo>> ExecuteAsync(
        Guid empresaId, Guid lojaId, string deviceIdAtual, CancellationToken ct = default)
    {
        var aparelhos = await repositorio.ListarAparelhosAsync(empresaId, lojaId, deviceIdAtual, MaximoDeAparelhos, ct);
        if (aparelhos.Count == 0) return [];

        var perfis = await repositorio.ListarUltimosPerfisAsync(
            empresaId, lojaId, aparelhos.Select(a => a.DeviceId).ToList(), ct);
        var nomes = aparelhos.ToDictionary(a => a.DeviceId, a => a.Label);

        var copias = new List<CopiaDeImpressorasResumo>();
        foreach (var perfil in perfis)
        {
            if (!nomes.TryGetValue(perfil.DeviceId, out var label)) continue;
            if (!CopiaImpressorasSnapshot.TryLerPerfil(perfil.PerfilJson, out _, out var quantidade)) continue;
            copias.Add(new CopiaDeImpressorasResumo(perfil.DeviceId, label, quantidade, perfil.CapturadoEm));
        }

        return copias.OrderByDescending(c => c.CapturadoEm).ThenBy(c => c.DeviceId).ToList();
    }
}

/// <summary>
/// #3638: o perfil de impressora de um aparelho da mesma loja, como ele estava no último backup.
/// Aparelho de fora e aparelho sem perfil respondem igual, "não existe": a resposta não conta ao aparelho
/// de uma loja que aparelho existe em outra.
/// </summary>
public class ObterCopiaDeImpressorasUseCase(ICopiaImpressorasRepository repositorio)
{
    public async Task<CopiaDeImpressoras?> ExecuteAsync(
        Guid empresaId, Guid lojaId, string deviceId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(deviceId)) return null;

        var aparelho = await repositorio.ObterAparelhoAsync(empresaId, lojaId, deviceId, ct);
        if (aparelho is null) return null;

        var guardado = await repositorio.ObterUltimoPerfilAsync(empresaId, lojaId, deviceId, ct);
        if (guardado is null) return null;
        if (!CopiaImpressorasSnapshot.TryLerPerfil(guardado.PerfilJson, out var perfil, out var quantidade)) return null;

        return new CopiaDeImpressoras(aparelho.DeviceId, aparelho.Label, quantidade, guardado.CapturadoEm, perfil!.Value);
    }
}
