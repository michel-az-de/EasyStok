using System.Text.RegularExpressions;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Application.UseCases.Atendimento.ChatSite;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;
using Microsoft.Extensions.Configuration;

namespace EasyStock.Application.Services.Atendimento;

public sealed record LinkCardapioConversaGerado(string Token, string Url, DateTime ExpiraEm, long NumeroComanda = 0, bool Reaproveitado = false);

/// <summary>Link do cardápio inexistente, vencido, já usado ou de conversa encerrada: 410.</summary>
public sealed class LinkCardapioConversaIndisponivelException() : Exception(Orientacao)
{
    public const string Orientacao = "Este link do cardápio venceu ou já foi usado. Peça um link novo na conversa.";
}

/// <summary>
/// Gera e valida o link do cardápio ligado à conversa (S48). O token é aleatório (256 bits,
/// base64url) e vai na URL como <c>?c=</c>; o banco guarda só o hash. Vale 24 h e um pedido só.
/// </summary>
public sealed partial class LinkCardapioConversaService(ILinkCardapioConversaRepository repository,
    IStorefrontRepository storefrontRepository, IConfiguration configuration,
    IUnitOfWork? uow = null, IConversaRepository? conversas = null)
{
    public const string ParametroToken = "c";

    /// <summary>#3509: tempo mínimo para o cliente abrir a comanda e pedir; com menos que isso o link não é reenviado.</summary>
    public static readonly TimeSpan TempoMinimoParaReenviar = TimeSpan.FromHours(2);

    private const string BaseUrlPadrao = "https://casadababa.com";

    /// <summary>Domínio próprio da loja, ou a base da aplicação, sem barra final.</summary>
    private async Task<string> ResolverBaseUrlAsync(Guid empresaId, CancellationToken ct)
    {
        var storefront = await storefrontRepository.GetByEmpresaAsync(empresaId, ct);
        return !string.IsNullOrWhiteSpace(storefront?.DominioCustom)
            ? $"https://{storefront.DominioCustom.Trim().TrimEnd('/')}"
            : configuration["App:BaseUrl"]?.TrimEnd('/') ?? BaseUrlPadrao;
    }

    /// <summary>Cria o link da conversa. Quem chama faz o commit.</summary>
    public async Task<LinkCardapioConversaGerado> GerarAsync(
        Guid empresaId, Guid conversaId, DateTime agora, CancellationToken ct = default, string? tokenEscolhido = null)
    {
        async Task<LinkCardapioConversaGerado> Gerar(CancellationToken t)
        {
            if (conversas is not null) await conversas.TravarParaPedidoAsync(empresaId, conversaId, t);
            var token = tokenEscolhido ?? AcessoChatSite.NovoToken();
            var hash = AcessoChatSite.HashDoToken(token);
            var link = tokenEscolhido is null ? null : await repository.ObterPorTokenHashAsync(hash, t);
            if (link is null)
            {
                var rascunho = await repository.SubstituirRascunhosAsync(empresaId, conversaId, agora, t);
                link = LinkCardapioConversa.Gerar(empresaId, conversaId, hash, agora);
                if (!string.IsNullOrWhiteSpace(rascunho) && rascunho != "{}") link.SalvarRascunho(0, rascunho, agora);
                await repository.AddAsync(link, t);
                if (uow is not null) await uow.CommitAsync();
            }
            if (link.EmpresaId != empresaId || link.ConversaId != conversaId || !link.EstaValido(agora))
                throw new LinkCardapioConversaIndisponivelException();
            var conversa = conversas is null ? null : await conversas.ObterPorIdAsync(empresaId, conversaId, t);
            var cardapio = await ResolverBaseUrlAsync(empresaId, t) + "/comanda.html";
            return new(token, $"{cardapio}?{ParametroToken}={token}", link.ExpiraEm, conversa?.NumeroComanda ?? 0);
        }
        return uow is null ? await Gerar(ct) : await uow.ExecuteInTransactionSemRetryAsync(Gerar, ct);
    }

    /// <summary>
    /// Quantas vezes a comanda foi oferecida na janela de 24 h (#3340: o segundo reenvio vai para a equipe): o maior
    /// entre os links gerados e as mensagens sem falha que os levaram, porque o reenvio do mesmo link não cria outro (#3509).
    /// </summary>
    public async Task<int> ContarNaJanelaAsync(
        IConversaRepository mensagens, Guid empresaId, Guid conversaId, DateTime agora, CancellationToken ct = default)
    {
        var links = await repository.ListarDaConversaAsync(empresaId, conversaId, agora.AddDays(-1), ct);
        if (links.Count == 0) return 0;
        // Saídas gravadas juntas compartilham o EnviadaEm e contam como um envio só; envios da atendente têm instantes próprios.
        var envios = (await SaidasDesdeOLinkAsync(mensagens, links.MinBy(l => l.CriadoEm)!, ct))
            .Where(m => links.Any(l => LevaOLink(m.Texto, l)))
            .DistinctBy(m => m.EnviadaEm)
            .Count();
        return Math.Max(links.Count, envios);
    }

    /// <summary>Comanda aberta mais recente da conversa (não usada e não vencida), ou <c>null</c> (#2516).</summary>
    public async Task<LinkCardapioConversa?> VigenteAsync(Guid empresaId, Guid conversaId, DateTime agora, CancellationToken ct = default) =>
        (await repository.ListarDaConversaAsync(empresaId, conversaId, agora - LinkCardapioConversa.Validade, ct))
            .Where(l => l.EstaValido(agora)).MaxBy(l => l.CriadoEm);

    /// <summary>
    /// #3509: por que o link não serve para reenviar (<c>perto_de_vencer</c> ou <c>outro_dia</c> em America/Sao_Paulo, o
    /// mesmo dia que o rascunho acompanha); nulo quando serve.
    /// </summary>
    public static string? ImpedimentoDeReenvio(LinkCardapioConversa link, DateTime agora) =>
        !link.EstaValido(agora) || link.ExpiraEm - agora < TempoMinimoParaReenviar ? "perto_de_vencer"
        : HorarioBrasil.DataOperacional(link.CriadoEm) != HorarioBrasil.DataOperacional(agora) ? "outro_dia"
        : null;

    /// <summary>
    /// #3509: o link vigente que já saiu e ainda serve, sem criar nem vencer nada. Nulo quando só um link novo resolve.
    /// </summary>
    public async Task<LinkCardapioConversaGerado?> ReaproveitarAsync(
        IConversaRepository mensagens, Guid empresaId, Guid conversaId, DateTime agora, CancellationToken ct = default)
    {
        if (await VigenteAsync(empresaId, conversaId, agora, ct) is not { } link || ImpedimentoDeReenvio(link, agora) is not null)
            return null;
        var url = await UrlEntregueAsync(mensagens, link, ct);
        return url is null ? null : new(url[(url.IndexOf('=') + 1)..], url, link.ExpiraEm, Reaproveitado: true);
    }

    /// <summary>
    /// URL do link que saiu em mensagem sem falha. O banco guarda só o hash: link só gerado ou copiado devolve nulo.
    /// </summary>
    public static async Task<string?> UrlEntregueAsync(IConversaRepository mensagens, LinkCardapioConversa link, CancellationToken ct = default) =>
        UrlEnviada((await SaidasDesdeOLinkAsync(mensagens, link, ct)).Select(m => m.Texto), link);

    /// <summary>Mensagens de saída sem falha desde que o link nasceu; a falha assíncrona só conta depois do webhook.</summary>
    public static async Task<IReadOnlyList<Mensagem>> SaidasDesdeOLinkAsync(
        IConversaRepository mensagens, LinkCardapioConversa link, CancellationToken ct = default) =>
        (await mensagens.ListarMensagensDepoisAsync(link.EmpresaId, link.ConversaId, link.CriadoEm.AddSeconds(-1), 500, ct))
            .Where(m => m.Direcao == DirecaoMensagem.Saida && m.Status != StatusMensagem.Falhou).ToList();

    /// <summary>
    /// O texto leva a URL da comanda deste link (#2516). O banco guarda só o hash, então só a mensagem que saiu com o
    /// token prova que o cliente recebeu aquele link.
    /// </summary>
    public static bool LevaOLink(string? texto, LinkCardapioConversa link) =>
        !string.IsNullOrEmpty(texto) && TokenDaComanda().Matches(texto)
            .Any(m => string.Equals(AcessoChatSite.HashDoToken(m.Groups["token"].Value), link.TokenHash, StringComparison.Ordinal));

    /// <summary>
    /// #2876: a URL da comanda deste link que já saiu em alguma das mensagens (o banco guarda só o hash, então só o texto
    /// enviado carrega o token). Nula quando a comanda ainda não foi mandada.
    /// </summary>
    public static string? UrlEnviada(IEnumerable<string?> textos, LinkCardapioConversa link) =>
        textos.Where(t => !string.IsNullOrEmpty(t))
            .SelectMany(t => UrlDaComanda().Matches(t!).Cast<Match>())
            .Where(m => string.Equals(AcessoChatSite.HashDoToken(m.Groups["token"].Value), link.TokenHash, StringComparison.Ordinal))
            .Select(m => m.Groups["url"].Value).FirstOrDefault();

    [GeneratedRegex(@"(?<url>https://[^\s/]+/comanda\.html\?c=(?<token>[A-Za-z0-9_-]{20,512}))")]
    private static partial Regex UrlDaComanda();

    [GeneratedRegex(@"comanda\.html\?c=(?<token>[A-Za-z0-9_-]+)")]
    private static partial Regex TokenDaComanda();

    /// <summary>Link válido pelo token. Inexistente, vencido ou já usado: <see cref="LinkCardapioConversaIndisponivelException"/>.</summary>
    public async Task<LinkCardapioConversa> ValidarAsync(string? token, DateTime agora, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(token))
            throw new LinkCardapioConversaIndisponivelException();

        var link = await repository.ObterPorTokenHashAsync(AcessoChatSite.HashDoToken(token.Trim()), ct);
        if (link is null || !link.EstaValido(agora))
            throw new LinkCardapioConversaIndisponivelException();
        return link;
    }

    /// <summary>Marca o uso de forma atômica; quem perdeu a corrida recebe 410 como quem chegou depois.</summary>
    public async Task ConsumirAsync(LinkCardapioConversa link, DateTime agora, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(link);
        if (!await repository.TentarConsumirAsync(link.EmpresaId, link.Id, agora, ct))
            throw new LinkCardapioConversaIndisponivelException();
    }

    public Task LiberarAsync(LinkCardapioConversa link, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(link);
        return repository.LiberarAsync(link.EmpresaId, link.Id, ct);
    }
}
