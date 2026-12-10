using System.Text.Json;
using EasyStock.Application.Ports.Output.Persistence.Atendimento;
using EasyStock.Domain.Enums.Atendimento;

namespace EasyStock.Application.Services.Atendimento.Ferramentas;

/// <summary>
/// <c>enviar_cardapio_imagem</c>: envia a comanda pelo <see cref="EnvioCardapioConversaService"/> (imagem com o link na
/// legenda) e grava a <c>Mensagem(Saida, Agente)</c>. Desde a S48 o link leva o token da conversa
/// (<see cref="LinkCardapioConversaService"/>): o pedido que o cliente marcar no site volta pronto para esta conversa.
/// </summary>
public sealed class EnviarCardapioImagemFerramenta(
    EnvioCardapioConversaService envioCardapio,
    LinkCardapioConversaService linkCardapio,
    IConversaRepository conversaRepository) : IFerramentaAgente
{
    public string Nome => "enviar_cardapio_imagem";

    public string Descricao =>
        "Recurso para quem quer escolher sozinho ou pede o cardápio: compartilha a comanda pessoal, imagem com legenda, ou texto quando não houver imagem; pelo link cliente e atendimento acompanham seleção, envio e pagamento. " +
        "A comanda vale a conversa toda: com uma aberta, não envia de novo. Use reenviar=true só quando o cliente pedir o link outra vez ou disser que não abre.";

    public string SchemaJson =>
        """{"type":"object","properties":{"reenviar":{"type":"boolean","description":"true só quando o cliente pede o link de novo"}},"additionalProperties":false}""";

    public async Task<string> ExecutarAsync(ContextoTurnoAgente contexto, JsonElement entrada, CancellationToken ct = default)
    {
        // #2516: item dito na conversa não é motivo para reenviar. #3509: o reenvio usa o mesmo link enquanto ele serve.
        var reenviar = entrada.ValueKind == JsonValueKind.Object
            && entrada.TryGetProperty("reenviar", out var r) && r.ValueKind == JsonValueKind.True;
        // #3340 (R2I-07): o cliente que não consegue usar a comanda recebe um reenvio; o segundo na janela vai para a equipe.
        if (reenviar && await linkCardapio.ContarNaJanelaAsync(conversaRepository, contexto.EmpresaId, contexto.Conversa.Id, contexto.Agora, ct) >= 2)
            return FerramentaJson.Serializar(new
            {
                enviado = false,
                linkGerado = false,
                motivo = "comanda_nao_funcionou",
                orientacao = "A comanda já foi reenviada nesta conversa e o cliente segue sem conseguir usar. Use escalar_para_dona agora; não diga que o link vai chegar.",
            });
        if (await envioCardapio.UltimoEnvioAsync(contexto.EmpresaId, contexto.Conversa.Id, contexto.Agora, ct) is { } ultimoEnvio)
        {
            if (!reenviar)
                return FerramentaJson.Serializar(new
                {
                    enviado = false,
                    motivo = "comanda_ja_enviada",
                    orientacao = "O cliente já recebeu a comanda e ela continua aberta. Responda na conversa ao que ele disse; ele marca os itens no mesmo link. " +
                        "Use reenviar=true só se ele pedir o link de novo ou disser que não abre.",
                });
            if (contexto.Agora - ultimoEnvio < EnvioCardapioConversaService.IntervaloMinimoReenvio)
                return FerramentaJson.Serializar(new
                {
                    enviado = false,
                    motivo = "comanda_recem_enviada",
                    orientacao = "A comanda saiu há poucos minutos; não reenvie. Se o cliente disse que não recebeu ou que o link não abre, use escalar_para_dona; " +
                        "senão, responda na conversa.",
                });
        }

        var preparado = await envioCardapio.PrepararAsync(contexto.EmpresaId, contexto.Conversa, contexto.Agora, ct);
        if (SaidaDoChatSite.Eh(contexto.Conversa))
        {
            // #2876: no site a comanda sai como texto; o widget transforma a URL em botão.
            await SaidaDoChatSite.GravarTextoAsync(contexto, conversaRepository, preparado.Texto, ct);
            contexto.RegistrarEnvioVerificado();
            return FerramentaJson.Serializar(new { enviado = true, link = preparado.Link });
        }

        await envioCardapio.EnviarAsync(contexto.EmpresaId, contexto.Conversa, preparado, AutorMensagem.Agente, contexto.Agora, ct);
        contexto.RegistrarEnvioVerificado();
        await contexto.GravarSaidaAsync(ct);

        return FerramentaJson.Serializar(new { enviado = true, link = preparado.Link });
    }
}
