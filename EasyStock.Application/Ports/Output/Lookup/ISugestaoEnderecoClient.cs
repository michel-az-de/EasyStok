namespace EasyStock.Application.Ports.Output.Lookup;

/// <summary>
/// Sugestão de endereço para o operador (#4043): vem de um CEP ou do nome da rua digitado.
/// Todo campo é best-effort; <see cref="Lat"/> e <see cref="Lng"/> só existem quando o provedor os devolve.
/// </summary>
public sealed record SugestaoEndereco(
    string? Logradouro,
    string? Numero,
    string? Bairro,
    string? Cidade,
    string? Uf,
    string? Cep,
    double? Lat,
    double? Lng);

/// <summary>
/// Resposta do provedor. <see cref="Indisponivel"/> separa "não consegui consultar" de "consultei e não
/// achei", para a tela não mandar o operador conferir a grafia quando o provedor caiu.
/// </summary>
public sealed record SugestoesDeEndereco(IReadOnlyList<SugestaoEndereco> Itens, bool Indisponivel = false)
{
    public static SugestoesDeEndereco Nada { get; } = new([]);

    public static SugestoesDeEndereco ForaDoAr { get; } = new([], true);
}

/// <summary>
/// Busca de endereço para o console. <strong>Contrato</strong>: nunca lança. Falha ou timeout viram
/// <see cref="SugestoesDeEndereco.ForaDoAr"/>, nada encontrado vem sem itens, e o texto digitado não vai para o log.
/// </summary>
public interface ISugestaoEnderecoClient
{
    /// <param name="cep">CEP com 8 dígitos, sem máscara.</param>
    Task<SugestoesDeEndereco> PorCepAsync(string cep, CancellationToken ct = default);

    /// <param name="texto">O que o operador digitou (rua, número, bairro).</param>
    /// <param name="perto">Ponto que desempata resultados, em geral a cozinha da loja.</param>
    Task<SugestoesDeEndereco> PorTextoAsync(
        string texto, (double Lat, double Lng)? perto, CancellationToken ct = default);
}
