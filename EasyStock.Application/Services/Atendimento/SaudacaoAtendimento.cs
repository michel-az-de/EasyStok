using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Application.UseCases.Atendimento;
using EasyStock.Domain.Entities.Atendimento;
using Microsoft.Extensions.Configuration;

namespace EasyStock.Application.Services.Atendimento;

/// <summary>
/// Monta a saudação que o webhook envia antes do agente na primeira mensagem de uma conversa nova
/// (S05, RN-01): texto de <see cref="ConfiguracaoAtendimento"/> e frase de espera, numa única mensagem. Sem LLM,
/// para caber nos 5 s. O link do cardápio só entra se o texto da loja tiver <c>{link}</c> (#2544, D1).
/// </summary>
public sealed class SaudacaoAtendimento(
    IStorefrontRepository storefrontRepository, IConfiguration configuration, TimeProvider? relogio = null)
{
    /// <summary><c>App:BaseUrl</c> é a vitrine pública.</summary>
    public const string BaseUrlPadrao = "https://casadababa.com";

    public const string CaminhoCardapio = "/cardapio";

    public async Task<string> MontarAsync(
        Guid empresaId, ConfiguracaoAtendimento configuracao, IdentificacaoCliente identificacao,
        bool semFraseEspera = false, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(configuracao);
        ArgumentNullException.ThrowIfNull(identificacao);

        var link = await ResolverLinkCardapioAsync(empresaId, ct);
        var primeiroNome = identificacao.EhNovo ? null : NomesDeContato.PrimeiroNome(identificacao.Cliente?.Nome);
        return Montar(configuracao, primeiroNome, link, semFraseEspera, (relogio ?? TimeProvider.System).GetUtcNow().UtcDateTime);
    }

    /// <summary>
    /// Cliente conhecido e com nome → <see cref="ConfiguracaoAtendimento.SaudacaoRetorno"/> com <c>{nome}</c>;
    /// senão <see cref="ConfiguracaoAtendimento.SaudacaoPrimeiroContato"/>. <c>{link}</c> vira o link do cardápio; sem
    /// ele, nada é anexado: a comanda é recurso que o Assistente oferece (#2544).
    /// </summary>
    /// <param name="agoraUtc">#3681: instante que decide o período do dia (<c>{periodo}</c>: bom dia, boa tarde, boa noite) no fuso da loja.</param>
    /// <param name="semFraseEspera">#2885: quando a saudação responde sozinha (sem o modelo), não promete resposta depois.</param>
    public static string Montar(ConfiguracaoAtendimento configuracao, string? primeiroNome, string linkCardapio,
        bool semFraseEspera = false, DateTime? agoraUtc = null)
    {
        var modelo = string.IsNullOrWhiteSpace(primeiroNome)
            ? configuracao.MoldeSaudacaoPrimeiroContato()
            : configuracao.MoldeSaudacaoRetorno();

        var saudacao = modelo.Replace("{nome}", primeiroNome ?? string.Empty, StringComparison.Ordinal);
        saudacao = saudacao.Replace("{link}", linkCardapio, StringComparison.Ordinal)
            .Replace("{periodo}", PeriodoDoDia(agoraUtc ?? DateTime.UtcNow), StringComparison.Ordinal);

        // #3379: a frase de espera padrão anuncia robô; só a escrita pela loja sai.
        return semFraseEspera || string.IsNullOrWhiteSpace(configuracao.FraseEspera)
            || configuracao.FraseEspera == ConfiguracaoAtendimento.FraseEsperaPadrao
            ? saudacao
            : $"{saudacao}\n\n{configuracao.FraseEspera}";
    }

    /// <summary>Bom dia das 5h às 12h, boa tarde das 12h às 18h, boa noite das 18h às 5h, no horário da loja.</summary>
    public static string PeriodoDoDia(DateTime agoraUtc) => HorarioBrasil.ConverterParaBrasilia(agoraUtc).Hour switch
    {
        >= 5 and < 12 => "bom dia",
        >= 12 and < 18 => "boa tarde",
        _ => "boa noite",
    };

    /// <summary>Link público do cardápio; também é a legenda de <c>enviar_cardapio_imagem</c> (S06).</summary>
    public async Task<string> ResolverLinkCardapioAsync(Guid empresaId, CancellationToken ct = default)
    {
        var storefront = await storefrontRepository.GetByEmpresaAsync(empresaId, ct);
        var baseUrl = !string.IsNullOrWhiteSpace(storefront?.DominioCustom)
            ? $"https://{storefront.DominioCustom.Trim().TrimEnd('/')}"
            : configuration["App:BaseUrl"]?.TrimEnd('/') ?? BaseUrlPadrao;
        return baseUrl + CaminhoCardapio;
    }
}
