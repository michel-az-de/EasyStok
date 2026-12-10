using System.Text.Json;
using EasyStock.Application.Ports.Output.Atendimento;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Application.Ports.Output.Persistence.Storefront;
using EasyStock.Application.UseCases.Storefront.Menu;
using EasyStock.Domain.Entities.Atendimento;
using EasyStock.Domain.Enums.Atendimento;
using Microsoft.Extensions.Configuration;

namespace EasyStock.Application.Services.Atendimento.Ferramentas;

/// <summary>
/// <c>enviar_foto_produto</c> (#2544, S72): manda a foto de capa de um item do cardápio, com nome e preço na legenda, e grava
/// a <c>Mensagem(Saida, Agente, Imagem)</c>. Só item que <c>consultar_cardapio</c> oferece (disponível e fora de validação).
/// A foto não é a resposta do turno: o texto do agente sai depois dela.
/// </summary>
public sealed class EnviarFotoProdutoFerramenta(
    IStorefrontRepository storefrontRepository,
    ListarCardapioPublicoUseCase listarCardapio,
    IWhatsAppCloudClient cloudClient,
    IConversaRepository conversaRepository,
    IConfiguration configuration) : IFerramentaAgente
{
    /// <summary>Mais que isso no mesmo turno vira despejo de fotos, não oferta.</summary>
    public const int LimitePorTurno = 3;

    /// <summary>Mensagens da conversa conferidas para não repetir a foto de um prato.</summary>
    private const int LimiteDeHistorico = 500;

    public string Nome => "enviar_foto_produto";

    public string Descricao =>
        "Manda ao cliente a foto de um item do cardápio, com nome e preço na legenda. Use quando o cliente pedir a foto de um item, " +
        "com o id de um item de consultar_cardapio que tenha temFoto=true. Foto de prato perguntado pelo nome sai sozinha, sem esta ferramenta. Depois da foto, responda normalmente.";

    public string SchemaJson =>
        """{"type":"object","properties":{"cardapio_item_id":{"type":"string","description":"id do item em consultar_cardapio"}},"required":["cardapio_item_id"],"additionalProperties":false}""";

    public async Task<string> ExecutarAsync(ContextoTurnoAgente contexto, JsonElement entrada, CancellationToken ct = default)
    {
        // A grafia nova (cardapio_item_id) é a que o modelo recebe; a antiga (itemId) segue aceita.
        if (!Guid.TryParse(FerramentaJson.LerTexto(entrada, "cardapio_item_id") ?? FerramentaJson.LerTexto(entrada, "itemId"), out var itemId))
            return Recusa("item_nao_encontrado", "Use o id de um item que consultar_cardapio devolveu.");
        if (contexto.FotosEnviadas >= LimitePorTurno)
            return Recusa("limite_do_turno", $"Já saíram {LimitePorTurno} fotos nesta resposta; pergunte qual o cliente prefere.");

        var storefront = await storefrontRepository.GetByEmpresaAsync(contexto.EmpresaId, ct);
        if (storefront is null || !storefront.Ativo) return Recusa("item_nao_encontrado", "O cardápio não está disponível.");
        var cardapio = await listarCardapio.ExecuteAsync(new ListarCardapioPublicoInput(storefront.Slug), ct);
        var item = cardapio.Itens.FirstOrDefault(i => i.Id == itemId && i.Disponivel && !i.EmValidacao);
        if (item is null) return Recusa("item_nao_encontrado", "Use o id de um item que consultar_cardapio devolveu.");

        var url = MidiaPublica.Url(item.ImagemUrl, configuration);
        var noSite = SaidaDoChatSite.Eh(contexto.Conversa);
        if (url is null && !noSite) return Recusa("sem_foto", "Este item não tem foto; descreva-o com o que consultar_cardapio devolveu.");

        var preco = FerramentaJson.FormatarReais(item.PrecoCentavos / 100m);
        var legenda = $"{item.Nome}, {preco}";
        if (noSite)
        {
            // #2876: sem mídia no site, o item vai por texto (nome e preço).
            await SaidaDoChatSite.GravarTextoAsync(contexto, conversaRepository, legenda, ct);
            contexto.RegistrarFotoEnviada();
            return FerramentaJson.Serializar(new { enviado = true, item = item.Nome, preco });
        }
        var conversa = contexto.Conversa;
        var envio = await cloudClient.EnviarImagemAsync(conversa.ContatoIdExterno, url!, legenda, ct);
        contexto.RegistrarFotoEnviada();

        if (conversa.EstaAberta) conversa.RegistrarSaida(contexto.Agora);
        await conversaRepository.AddMensagemAsync(
            Mensagem.Saida(contexto.EmpresaId, conversa.Id, AutorMensagem.Agente, contexto.Agora,
                TipoConteudoMensagem.Imagem, legenda, envio.Wamid), ct);
        await contexto.GravarSaidaAsync(ct);

        return FerramentaJson.Serializar(new { enviado = true, item = item.Nome, preco });
    }

    /// <summary>
    /// #3449: o cliente perguntou de um prato pelo nome. Manda a foto dele antes do modelo, uma vez por conversa (confere as
    /// mensagens gravadas). Devolve o nome do prato enviado, ou vazio. Site, turno no limite e nome ambíguo ficam de fora.
    /// </summary>
    public async Task<string> EnviarDoPratoPerguntadoAsync(ContextoTurnoAgente contexto, string? ultimaMensagem, CancellationToken ct = default)
    {
        // Texto puro antes de qualquer leitura: mensagem que não pergunta do prato não consulta o cardápio.
        if (!DetectorPerguntaDeItem.EhPergunta(ultimaMensagem)) return string.Empty;
        if (SaidaDoChatSite.Eh(contexto.Conversa) || contexto.FotosEnviadas >= LimitePorTurno) return string.Empty;

        var storefront = await storefrontRepository.GetByEmpresaAsync(contexto.EmpresaId, ct);
        if (storefront is null || !storefront.Ativo) return string.Empty;
        var cardapio = await listarCardapio.ExecuteAsync(new ListarCardapioPublicoInput(storefront.Slug), ct);
        var disponiveis = cardapio.Itens.Where(i => i.Disponivel && !i.EmValidacao).ToList();

        // Ambiguidade vale entre todos os disponíveis: item sem foto também disputa o nome. A foto é só do que casou.
        if (DetectorPerguntaDeItem.Encontrar(ultimaMensagem, disponiveis.Select(i => (i.Id, i.Nome))) is not { } itemId) return string.Empty;
        var item = disponiveis.First(i => i.Id == itemId);
        if (MidiaPublica.Url(item.ImagemUrl, configuration) is null) return string.Empty;
        if (await JaMandouFotoAsync(contexto, item.Nome, ct)) return string.Empty;

        var antes = contexto.FotosEnviadas;
        await ExecutarAsync(contexto, JsonSerializer.SerializeToElement(new { cardapio_item_id = itemId }), ct);
        return contexto.FotosEnviadas > antes ? item.Nome : string.Empty;
    }

    /// <summary>Uma foto por prato por conversa: a legenda gravada começa com o nome do prato.</summary>
    private async Task<bool> JaMandouFotoAsync(ContextoTurnoAgente contexto, string nome, CancellationToken ct) =>
        (await conversaRepository.ListarMensagensAsync(contexto.EmpresaId, contexto.Conversa.Id, null, LimiteDeHistorico, ct))
        .Any(m => m.Direcao == DirecaoMensagem.Saida && m.TipoConteudo == TipoConteudoMensagem.Imagem
            && m.Texto is { } legenda && legenda.StartsWith($"{nome}, ", StringComparison.Ordinal));

    private static string Recusa(string motivo, string orientacao) =>
        FerramentaJson.Serializar(new { enviado = false, motivo, orientacao });
}
