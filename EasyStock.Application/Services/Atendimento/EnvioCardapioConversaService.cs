using EasyStock.Application.Ports.Output.Atendimento;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;

namespace EasyStock.Application.Services.Atendimento;

/// <summary>
/// #3449 (S77): a comanda pelo WhatsApp (imagem do cardápio com o link na legenda, ou texto sem imagem). Usado pela
/// ferramenta <c>enviar_cardapio_imagem</c> e pelo pedido de cardápio que o código manda ao cliente.
/// </summary>
public sealed class EnvioCardapioConversaService(
    IStorefrontRepository storefrontRepository,
    LinkCardapioConversaService linkCardapio,
    IWhatsAppCloudClient cloudClient,
    IConversaRepository conversaRepository)
{
    /// <summary>Em produção saíram 3 links em 5 minutos (#2516); antes disso, quem diz que o link não abre vai para a equipe.</summary>
    public static readonly TimeSpan IntervaloMinimoReenvio = TimeSpan.FromMinutes(10);

    public sealed record Preparado(string Link, string Texto);

    public async Task<Preparado> PrepararAsync(Guid empresaId, Conversa conversa, DateTime agora, CancellationToken ct)
    {
        var link = (await linkCardapio.ReaproveitarAsync(conversaRepository, empresaId, conversa.Id, agora, ct)
            ?? await linkCardapio.GerarAsync(empresaId, conversa.Id, agora, ct)).Url;
        var titulo = conversa.NumeroComanda > 0 ? $"Comanda #{conversa.NumeroComanda}" : "Sua comanda pessoal";
        return new Preparado(link, $"{titulo}. Escolha os itens e acompanhe seu pedido e pagamento por aqui: {link}");
    }

    /// <summary>
    /// Envia e grava a saída com o <paramref name="autor"/>. O pedido que o código atende usa <c>Sistema</c>: como a saudação,
    /// não responde a entrada, que segue pendente para o modelo (mensagem mista). Não confirma a unidade de trabalho: quem chama confirma.
    /// </summary>
    public async Task EnviarAsync(Guid empresaId, Conversa conversa, Preparado preparado, AutorMensagem autor, DateTime agora, CancellationToken ct)
    {
        var storefront = await storefrontRepository.GetByEmpresaAsync(empresaId, ct);
        var temImagem = !string.IsNullOrWhiteSpace(storefront?.CardapioImagemUrl);
        var envio = temImagem
            ? await cloudClient.EnviarImagemAsync(conversa.ContatoIdExterno, storefront!.CardapioImagemUrl!, preparado.Texto, ct)
            : await cloudClient.EnviarTextoAsync(conversa.ContatoIdExterno, preparado.Texto, ct: ct);

        if (conversa.EstaAberta) conversa.RegistrarSaida(agora);
        await conversaRepository.AddMensagemAsync(
            Mensagem.Saida(empresaId, conversa.Id, autor, agora,
                temImagem ? TipoConteudoMensagem.Imagem : TipoConteudoMensagem.Texto, preparado.Texto, envio.Wamid),
            ct);
    }

    /// <summary>
    /// Quando a comanda vigente chegou ao cliente pela última vez (#2516): link gerado no inbox para copiar, ou gravado
    /// quando o envio ao WhatsApp falhou, não conta. Só a mensagem de saída que levou o token, sem falha, prova o envio.
    /// </summary>
    public async Task<DateTime?> UltimoEnvioAsync(Guid empresaId, Guid conversaId, DateTime agora, CancellationToken ct)
    {
        if (await linkCardapio.VigenteAsync(empresaId, conversaId, agora, ct) is not { } vigente)
            return null;
        return (await LinkCardapioConversaService.SaidasDesdeOLinkAsync(conversaRepository, vigente, ct))
            .Where(m => LinkCardapioConversaService.LevaOLink(m.Texto, vigente))
            .Max(m => (DateTime?)m.EnviadaEm);
    }
}
