using EasyStock.Application.Ports.Output.Atendimento;
using EasyStock.Application.UseCases.Atendimento.Webhook;

namespace EasyStock.Application.Tests.UseCases.Atendimento.Webhook;

public class WppConnectWebhookParserTests
{
    private static readonly Guid Empresa = Guid.Parse("c8ebd039-563e-4f34-a606-c5f7a788c156");
    private static string Sessao => CredencialWppConnect.NomeSessao(Empresa);

    [Theory]
    [InlineData("onmessage")]
    [InlineData("unreadmessages")]
    public void Texto_preserva_identidade_e_numero_sem_confundir_com_LID(string evento)
    {
        var raw = $$$"""{"event":"{{{evento}}}","session":"{{{Sessao}}}","id":"false_5511999999999@c.us_ABC","from":"5511999999999@c.us","type":"chat","body":"Olá","t":1793000000,"sender":{"pushname":"Cliente"}}""";
        var entrada = WppConnectWebhookParser.Parse(raw).Entradas.Single();
        entrada.Mensagens.Single().De.Should().Be("5511999999999");
        entrada.Mensagens.Single().TextoCorpo.Should().Be("Olá");
        entrada.Mensagens.Single().Wamid.Should().Be($"wpp:{Sessao}:false_5511999999999@c.us_ABC");
        entrada.Contatos.Single().Nome.Should().Be("Cliente");
    }

    [Theory]
    [InlineData("image", "image")]
    [InlineData("ptt", "audio")]
    [InlineData("document", "document")]
    public void Midia_usa_id_para_download_autenticado(string tipo, string esperado)
    {
        var raw = $$$"""{"event":"onmessage","session":"{{{Sessao}}}","id":"media-id","from":"5511999999999@c.us","type":"{{{tipo}}}","caption":"Anexo","mimetype":"image/jpeg","t":1793000000}""";
        var msg = WppConnectWebhookParser.Parse(raw).Entradas.Single().Mensagens.Single();
        msg.Tipo.Should().Be(esperado);
        msg.MidiaId.Should().Be("wpp:media-id");
    }

    [Theory]
    [InlineData("-25.4284", "-49.2733")]
    [InlineData("\"-25.4284\"", "\"-49.2733\"")]
    public void Localizacao_preserva_coordenadas_e_descricao(string lat, string lng)
    {
        // #2155: antes só o caption sobrava e a localização chegava vazia.
        var raw = $$$"""{"event":"onmessage","session":"{{{Sessao}}}","id":"loc-1","from":"5511999999999@c.us","type":"location","body":"/9j/miniatura","lat":{{{lat}}},"lng":{{{lng}}},"loc":"Rua XV de Novembro, Curitiba","t":1793000000}""";
        var msg = WppConnectWebhookParser.Parse(raw).Entradas.Single().Mensagens.Single();
        msg.Tipo.Should().Be("location");
        msg.Localizacao.Should().Be(new LocalizacaoWhatsApp(-25.4284, -49.2733, "Rua XV de Novembro, Curitiba", null));
        msg.TextoCorpo.Should().Be("Rua XV de Novembro, Curitiba; -25.4284,-49.2733");
    }

    [Fact]
    public void Eco_do_celular_nao_vira_entrada_do_cliente()
    {
        var raw = $$$"""{"event":"onselfmessage","session":"{{{Sessao}}}","id":{"_serialized":"true_5511999999999@c.us_ABC"},"fromMe":true,"to":"5511999999999@c.us","type":"chat","body":"Respondido pelo celular","t":1793000000}""";
        var entrada = WppConnectWebhookParser.Parse(raw).Entradas.Single();
        entrada.Mensagens.Should().BeEmpty();
        entrada.Ecos.Single().Para.Should().Be("5511999999999");
    }

    [Theory]
    [InlineData(1, "sent")]
    [InlineData(2, "delivered")]
    [InlineData(3, "read")]
    [InlineData(-1, "failed")]
    public void Ack_e_normalizado_sem_inventar_entrega(int ack, string esperado)
    {
        var raw = $$$"""{"event":"onack","session":"{{{Sessao}}}","id":{"_serialized":"msg-1","fromMe":true},"ack":{{{ack}}}}""";
        WppConnectWebhookParser.Parse(raw).Entradas.Single().Statuses.Single().Status.Should().Be(esperado);
    }

    [Fact]
    public void Ignora_grupos_e_nao_trata_identificador_LID_como_telefone()
    {
        var grupo = $$$"""{"event":"onmessage","session":"{{{Sessao}}}","id":"g1","from":"123@g.us","type":"chat","body":"grupo","t":1793000000}""";
        WppConnectWebhookParser.Parse(grupo).Entradas.Should().BeEmpty();
        var grupoSemId = $$$"""{"event":"onmessage","session":"{{{Sessao}}}","from":"123@g.us","type":"chat","t":1793000000}""";
        WppConnectWebhookParser.Parse(grupoSemId).Entradas.Should().BeEmpty();
        var lid = $$$"""{"event":"onmessage","session":"{{{Sessao}}}","id":"l1","from":"123@lid","type":"chat","body":"cliente","t":1793000000}""";
        var act = () => WppConnectWebhookParser.Parse(lid);
        act.Should().Throw<FormatException>();
        WppConnectWebhookParser.Parse(lid, "5511999999999").Entradas.Single().Mensagens.Single().De.Should().Be("5511999999999");
    }

    // #2118 I2: no eco o sender é a própria loja. Um "to" LID sem telefone resolvido é descartado (200, sem gravar), nunca
    // vira conversa nem lead com o número da loja, e não responde 400.
    [Theory]
    [InlineData("onmessage", false)]
    [InlineData("onmessage", true)]
    [InlineData("onselfmessage", false)]
    [InlineData("onselfmessage", true)]
    public void Eco_com_destino_LID_nao_resolvido_e_descartado_sem_cair_no_numero_da_loja(string evento, bool comSender)
    {
        var sender = comSender ? ""","sender":{"id":"5511888888888@c.us"}""" : "";
        var raw = $$$"""{"event":"{{{evento}}}","session":"{{{Sessao}}}","id":"e1","fromMe":true,"from":"5511888888888@c.us","to":"123@lid","type":"chat","body":"loja","t":1793000000{{{sender}}}}""";

        var normalizado = WppConnectWebhookParser.Parse(raw);

        normalizado.Entradas.Should().BeEmpty();
        normalizado.Descarte.Should().Be(WebhookSemEfeito.EcoSemDestino);
        WppConnectWebhookParser.Parse(raw, "5511999999999").Entradas.Single().Ecos.Single().Para.Should().Be("5511999999999");
    }

    // #2915: com onSelfMessage ligado, a nota que a loja manda para o próprio número não vira conversa nem lead da loja.
    [Fact]
    public void Eco_para_o_proprio_numero_da_loja_e_descartado()
    {
        var raw = $$$"""{"event":"onselfmessage","session":"{{{Sessao}}}","id":"e3","fromMe":true,"from":"5511888888888@c.us","to":"5511888888888@c.us","type":"chat","body":"nota","t":1793000000}""";

        var normalizado = WppConnectWebhookParser.Parse(raw);

        normalizado.Entradas.Should().BeEmpty();
        normalizado.Descarte.Should().Be(WebhookSemEfeito.EcoSemDestino);
    }

    // #2915: a nota da loja com o remetente em LID e o número da loja como destino também não abre conversa.
    [Fact]
    public void Eco_com_from_em_LID_para_o_proprio_numero_da_loja_e_descartado()
    {
        var raw = $$$"""{"event":"onselfmessage","session":"{{{Sessao}}}","id":"e4","fromMe":true,"from":"123@lid","to":"5511888888888@c.us","sender":{"id":"5511888888888@c.us"},"type":"chat","body":"nota","t":1793000000}""";

        var normalizado = WppConnectWebhookParser.Parse(raw);

        normalizado.Entradas.Should().BeEmpty();
        normalizado.Descarte.Should().Be(WebhookSemEfeito.EcoSemDestino);
    }

    // #2915: o vcard do WPPConnect chega como 'unsupported' com o texto no body: o texto precisa existir para contar.
    [Fact]
    public void Vcard_do_WPPConnect_guarda_o_corpo_como_texto()
    {
        var raw = $$$"""{"event":"onmessage","session":"{{{Sessao}}}","id":"v1","from":"5511999999999@c.us","type":"vcard","body":"BEGIN:VCARD\nFN:Fulano\nEND:VCARD","t":1793000000}""";

        var mensagem = WppConnectWebhookParser.Parse(raw).Entradas.Single().Mensagens.Single();

        mensagem.Tipo.Should().Be("unsupported");
        mensagem.TextoCorpo.Should().Be("BEGIN:VCARD\nFN:Fulano\nEND:VCARD");
    }

    /// <summary>Aviso de sistema da ponte traz body; não é fala do cliente, então não vira texto.</summary>
    [Theory]
    [InlineData("notification_template")]
    [InlineData("call_log")]
    [InlineData("gp2")]
    [InlineData("protocol")]
    public void Aviso_de_sistema_com_body_nao_vira_texto(string tipo)
    {
        var raw = $$$"""{"event":"onmessage","session":"{{{Sessao}}}","id":"sys1","from":"5511999999999@c.us","type":"{{{tipo}}}","body":"Aviso do WhatsApp","t":1793000000}""";

        var mensagem = WppConnectWebhookParser.Parse(raw).Entradas.Single().Mensagens.Single();

        mensagem.TextoCorpo.Should().BeNull();
    }

    [Fact]
    public void Enquete_do_cliente_guarda_a_pergunta_como_texto()
    {
        var raw = $$$"""{"event":"onmessage","session":"{{{Sessao}}}","id":"poll1","from":"5511999999999@c.us","type":"poll_creation","body":"","pollName":"Qual sabor?","t":1793000000}""";

        WppConnectWebhookParser.Parse(raw).Entradas.Single().Mensagens.Single().TextoCorpo.Should().Be("Qual sabor?");
    }

    [Fact]
    public void Resposta_de_lista_do_cliente_guarda_o_corpo_como_texto()
    {
        var raw = $$$"""{"event":"onmessage","session":"{{{Sessao}}}","id":"lista1","from":"5511999999999@c.us","type":"list_response","body":"Opção B","t":1793000000}""";

        WppConnectWebhookParser.Parse(raw).Entradas.Single().Mensagens.Single().TextoCorpo.Should().Be("Opção B");
    }

    // #2915: o eco anterior ao início da captura é histórico da loja, como a mensagem recebida.
    [Fact]
    public void Eco_anterior_ao_inicio_da_captura_e_descartado()
    {
        var raw = $$$"""{"event":"onselfmessage","session":"{{{Sessao}}}","id":"e4","fromMe":true,"from":"5511888888888@c.us","to":"5511999999999@c.us","type":"chat","body":"antigo","t":1793000000}""";

        var normalizado = WppConnectWebhookParser.Parse(raw, inicioDaCaptura: DateTimeOffset.FromUnixTimeSeconds(1793000100));

        normalizado.Entradas.Should().BeEmpty();
        normalizado.Descarte.Should().Be(WebhookSemEfeito.AnteriorACaptura);
    }

    [Fact]
    public void Sem_identificador_registra_so_os_nomes_das_chaves()
    {
        // #2590: a forma do evento que falha fica no log sem telefone nem texto do cliente.
        var raw = $$$"""{"event":"onmessage","session":"{{{Sessao}}}","from":"5511999999999@c.us","type":"chat","body":"Segredo","t":1793000000,"5511888888888":1,"0":"x","a@b":2}""";
        var act = () => WppConnectWebhookParser.Parse(raw);
        var erro = act.Should().Throw<FormatException>().Which.Message;
        erro.Should().Contain("evento onmessage").And.Contain("chaves: event,session,from,type,body,t");
        erro.Should().NotContain("5511999999999").And.NotContain("Segredo").And.NotContain("5511888888888").And.NotContain("a@b");
    }

    [Fact]
    public void Sessao_tem_que_conter_empresa_valida()
    {
        CredencialWppConnect.EmpresaDaSessao(Sessao).Should().Be(Empresa);
        CredencialWppConnect.EmpresaDaSessao("outra-sessao").Should().BeNull();
    }

    [Theory]
    [InlineData("onmessage")]
    [InlineData("unreadmessages")]
    public void Historico_anterior_ao_piloto_nao_dispara_resposta(string evento)
    {
        var raw = $$$"""{"event":"{{{evento}}}","session":"{{{Sessao}}}","id":"antiga","from":"5511999999999@c.us","type":"chat","body":"Histórico","t":1793000000}""";
        WppConnectWebhookParser.Parse(raw, inicioDaCaptura: DateTimeOffset.FromUnixTimeSeconds(1793000001))
            .Entradas.Should().BeEmpty();
        WppConnectWebhookParser.Parse(raw, inicioDaCaptura: DateTimeOffset.FromUnixTimeSeconds(1793000000))
            .Entradas.Single().Mensagens.Should().ContainSingle();
    }
}
