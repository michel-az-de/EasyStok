using EasyStock.Api.Data;
using EasyStock.Application.Ports.Output.Notifications;
using EasyStock.Application.Services.Notifications;
using EasyStock.Application.Services.Notifications.Anexos;
using EasyStock.Domain.Enums.Notifications;
using EasyStock.Infra.Notifications.Templating;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace EasyStock.Api.UnitTests.Notifications;

/// <summary>
/// #2211: os avisos da equipe saem do catálogo que o seed grava. Rotina ativa só no WhatsApp e só para quem a dona
/// inscreveu; sem inscrito ninguém recebe. O do pedido leva o canhoto em imagem.
/// </summary>
public class AvisosDaEquipeSeedTests
{
    public static TheoryData<string> Avisos() => new(AvisosDaEquipe.Todos.Select(a => a.Chave));

    [Theory]
    [MemberData(nameof(Avisos))]
    public void RotinaAtivaSoNoWhatsAppParaOsInscritos(string chave)
    {
        var aviso = AvisosDaEquipe.Todos.Single(a => a.Chave == chave);

        var rotina = NotificacoesGlobaisSeed.BuildDefaultRotinas().Should()
            .ContainSingle(r => r.TipoEvento == aviso.Tipo).Subject;
        rotina.Codigo.Should().Be(aviso.RotinaCodigo);
        rotina.TemplateCodigo.Should().Be(aviso.TemplateCodigo);
        rotina.Ativa.Should().BeTrue();
        rotina.CanaisOrdemFallbackJson.Should().Be("[\"WhatsApp\"]");
        rotina.ParametrosJson.Should().Contain("\"audiencia\":\"inscritos\"");

        var template = NotificacoesGlobaisSeed.BuildDefaultTemplates().Should()
            .ContainSingle(t => t.Codigo == aviso.TemplateCodigo).Subject;
        template.Canal.Should().Be(CanalNotificacao.WhatsApp);
        template.TipoEvento.Should().Be(aviso.Tipo);
    }

    [Fact]
    public void SoOAvisoDoPedidoLevaOCanhotoEmImagem()
    {
        var templates = NotificacoesGlobaisSeed.BuildDefaultTemplates().ToList();
        var pedido = templates.Single(t => t.Codigo == AvisosDaEquipe.PedidoComCanhoto.TemplateCodigo);
        pedido.MetadadosJson.Should().Contain($"\"{AnexadorMensagem.ChaveAnexo}\":").And.Contain(ModeloAnexoCanhoto.CodigoModelo)
            .And.Contain($"\"{AnexadorMensagem.ChaveFormato}\":\"png\"");

        templates.Where(t => t.Codigo is "aviso_equipe_atencao_atendimento_whatsapp_v1" or "aviso_equipe_problema_pagamento_whatsapp_v1")
            .Should().OnlyContain(t => !t.MetadadosJson!.Contains(AnexadorMensagem.ChaveAnexo));
    }

    [Theory]
    [InlineData("aviso_equipe_atencao_atendimento_whatsapp_v1", "Marina", "pediu para falar com uma pessoa")]
    [InlineData("aviso_equipe_pedido_canhoto_whatsapp_v1", "Marina", "AB12CD34")]
    [InlineData("aviso_equipe_problema_pagamento_whatsapp_v1", "Marina", "o pagamento foi recusado")]
    public async Task CorpoUsaAsChavesQueOPublicadorEnvia(string codigo, string esperado1, string esperado2)
    {
        var template = NotificacoesGlobaisSeed.BuildDefaultTemplates().Single(t => t.Codigo == codigo);
        var vars = new Dictionary<string, object?>
        {
            ["cliente"] = "Marina", ["motivo"] = "pediu para falar com uma pessoa", ["numero"] = "AB12CD34",
            ["total"] = "R$ 89,90", ["problema"] = "o pagamento foi recusado",
        };

        IRendererTemplate renderer = new ScribanRenderer(NullLogger<ScribanRenderer>.Instance);
        var corpo = await renderer.RenderizarAsync(template.CorpoTemplate, vars);

        corpo.Should().Contain(esperado1).And.Contain(esperado2).And.NotContain("{{");
    }

    [Theory]
    [InlineData(null, "Pedido AB12CD34 pago: Marina, R$ 27,00.", "aviso_equipe_pedido", "R$ 27,00")]
    [InlineData("R$ 20,00", "Pedido AB12CD34 na fila, a receber R$ 20,00: Marina, R$ 27,00.", "aviso_equipe_pedido_a_receber", "R$ 20,00")]
    public async Task AvisoDoPedidoSoDizPagoQuandoNadaFaltaReceber(string? aReceber, string texto, string modelo, string param3)
    {
        // #3002: o pedido que só entrou na fila (Pix direto, na entrega) saía como "pago".
        var template = NotificacoesGlobaisSeed.BuildDefaultTemplates()
            .Single(t => t.Codigo == AvisosDaEquipe.PedidoComCanhoto.TemplateCodigo);
        var vars = new Dictionary<string, object?>
        {
            ["numero"] = "AB12CD34", ["cliente"] = "Marina", ["total"] = "R$ 27,00",
        };
        // Quitado, a chave não vem: nula viraria texto vazio, que o Scriban lê como verdadeiro.
        if (aReceber is not null) vars["aReceber"] = aReceber;
        IRendererTemplate renderer = new ScribanRenderer(NullLogger<ScribanRenderer>.Instance);

        var corpo = await renderer.RenderizarAsync(template.CorpoTemplate, vars);
        var metadados = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(template.MetadadosJson!)!;

        corpo.Should().StartWith(texto);
        if (aReceber is not null) corpo.Should().NotContain("pago");
        (await renderer.RenderizarAsync(metadados["template"], vars)).Should().Be(modelo);
        (await renderer.RenderizarAsync(metadados["param3"], vars)).Should().Be(param3);
        (await renderer.RenderizarAsync(metadados[AnexadorMensagem.ChaveAnexo], vars)).Should().Be(ModeloAnexoCanhoto.CodigoModelo);
        template.Versao.Should().BeGreaterThan(1, "o seed só republica o template quando a versão sobe");
    }

    [Theory]
    [InlineData(false, "na fila, a receber R$ 27,00", "aviso_equipe_pedido_a_receber", "canhoto")]
    [InlineData(true, "aguardando pagamento", "aviso_equipe_atencao", "")]
    public async Task AvisoDoRegistroLevaOPedidoCompletoEOLink(bool aguardando, string situacao, string modelo, string anexo)
    {
        // #3539: a equipe recebe o pedido inteiro no registro; aguardando pagamento sai sem canhoto e no modelo de atenção.
        var template = NotificacoesGlobaisSeed.BuildDefaultTemplates()
            .Single(t => t.Codigo == AvisosDaEquipe.PedidoComCanhoto.TemplateCodigo);
        const string link = "https://app.easystok.online/#/cozinha/pedido/abc";
        var vars = new Dictionary<string, object?>
        {
            ["registrado"] = "sim", ["numero"] = "AB12CD34", ["cliente"] = "Marina Souza", ["telefone"] = "(11) 99999-8888",
            ["itens"] = "- 2x Brigadeiro (sem granulado): R$ 20,00", ["frete"] = "R$ 7,00", ["total"] = "R$ 27,00",
            ["entrega"] = "sex 09/10, das 12:00 às 14:00", ["endereco"] = "Rua das Flores, 10", ["pagamento"] = "na entrega",
            ["observacoes"] = "Interfone 12", ["link"] = link,
        };
        if (aguardando) vars["aguardando"] = "sim"; else vars["aReceber"] = "R$ 27,00";
        IRendererTemplate renderer = new ScribanRenderer(NullLogger<ScribanRenderer>.Instance);
        var metadados = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(template.MetadadosJson!)!;

        var corpo = await renderer.RenderizarAsync(template.CorpoTemplate, vars);

        corpo.Should().ContainAll("AB12CD34", situacao, "Marina Souza", "(11) 99999-8888", "2x Brigadeiro (sem granulado)",
            "Frete: R$ 7,00", "Total: R$ 27,00", "Rua das Flores, 10", "sex 09/10, das 12:00 às 14:00", "Pagamento: na entrega",
            "Interfone 12", link);
        corpo.Should().NotContain("{{").And.NotContain("canhoto");
        (await renderer.RenderizarAsync(metadados["template"], vars)).Should().Be(modelo);
        (await renderer.RenderizarAsync(metadados[AnexadorMensagem.ChaveAnexo], vars)).Should().Be(anexo);
        var param2 = await renderer.RenderizarAsync(metadados["param2"], vars);
        var param3 = await renderer.RenderizarAsync(metadados["param3"], vars);
        if (aguardando)
        {
            param2.Should().ContainAll("AB12CD34", "aguardando pagamento", link).And.NotContain("\n");
            param3.Should().BeEmpty("o modelo de atenção só tem duas variáveis");
        }
        else
        {
            param2.Should().Be("Marina Souza");
            param3.Should().Be("R$ 27,00");
        }

        // Campo sem valor não vai no payload e a linha dele some.
        vars.Remove("telefone");
        vars.Remove("endereco");
        vars.Remove("observacoes");
        (await renderer.RenderizarAsync(template.CorpoTemplate, vars)).Should()
            .NotContain("Telefone").And.NotContain("Endereço").And.NotContain("Observações");
        template.Versao.Should().Be(3);
    }

    // Corpo da versão 2, a que já estava no ar: sem o ramo do registro, então o "pago" dele vale para tudo sem aReceber.
    private const string CorpoCanhotoV2 =
        "Pedido {{ numero }} {{ if aReceber }}na fila, a receber {{ aReceber }}{{ else }}pago{{ end }}: {{ cliente ?? \"cliente\" }}, {{ total }}. O canhoto segue na imagem.";

    [Fact]
    public async Task ModeloV2AntigoNaoDizPagoParaPedidoAguardandoPagamento()
    {
        // #3539: o registro manda o total como a receber também para pedido aguardando pagamento; o modelo antigo não pode dizer "pago".
        var vars = new Dictionary<string, object?>
        {
            ["registrado"] = "sim", ["aguardando"] = "sim", ["numero"] = "AB12CD34", ["cliente"] = "Marina Souza",
            ["total"] = "R$ 27,00", ["aReceber"] = "R$ 27,00",
        };
        IRendererTemplate renderer = new ScribanRenderer(NullLogger<ScribanRenderer>.Instance);

        var corpo = await renderer.RenderizarAsync(CorpoCanhotoV2, vars);

        corpo.Should().Be("Pedido AB12CD34 na fila, a receber R$ 27,00: Marina Souza, R$ 27,00. O canhoto segue na imagem.");
        System.Text.RegularExpressions.Regex.IsMatch(corpo, @"\bpago\b").Should().BeFalse();
    }

    /// <summary>#4106: alerta sem o nome do cliente sai com "cliente", nunca com "()" nem com parâmetro vazio no WhatsApp.</summary>
    [Fact]
    public async Task ProblemaDoPagamentoSemNomeNaoDeixaTrechoVazio()
    {
        var notificador = Substitute.For<INotificadorService>();
        await new PublicadorAvisoEquipe(notificador).ProblemaNoPagamentoAsync(
            Guid.NewGuid(), Guid.NewGuid(), cliente: null, "o pagamento foi recusado", "chave-1");
        var vars = ConstrutorMensagemOutbox.LerVariaveis((string)notificador.ReceivedCalls().Single().GetArguments()[2]!);
        var template = NotificacoesGlobaisSeed.BuildDefaultTemplates()
            .Single(t => t.Codigo == AvisosDaEquipe.ProblemaNoPagamento.TemplateCodigo);
        var metadados = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(template.MetadadosJson!)!;
        IRendererTemplate renderer = new ScribanRenderer(NullLogger<ScribanRenderer>.Instance);

        (await renderer.RenderizarAsync(template.CorpoTemplate, vars)).Should().Contain("(cliente)").And.NotContain("()");
        (await renderer.RenderizarAsync(metadados["param2"], vars)).Should().Be("cliente");
    }
}
