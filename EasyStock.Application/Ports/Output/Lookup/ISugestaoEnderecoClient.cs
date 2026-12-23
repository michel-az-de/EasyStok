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
/// Busca de endereço para o console. <strong>Contrato</strong>: nunca lança. Falha, timeout ou nada
/// encontrado viram <see langword="null"/> (CEP) ou lista vazia (texto), e o texto digitado não vai para o log.
/// </summary>
public interface ISugestaoEnderecoClient
{
    /// <param name="cep">CEP com 8 dígitos, sem máscara.</param>
    Task<SugestaoEndereco?> PorCepAsync(string cep, CancellationToken ct = default);

    /// <param name="texto">O que o operador digitou (rua, número, bairro).</param>
    /// <param name="perto">Ponto que desempata resultados, em geral a cozinha da loja.</param>
    Task<IReadOnlyList<SugestaoEndereco>> PorTextoAsync(
        string texto, (double Lat, double Lng)? perto, CancellationToken ct = default);
}
