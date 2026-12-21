using EasyStock.Api.Data;
using EasyStock.Infra.Notifications.Templating;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;

namespace EasyStock.Api.UnitTests.Notifications;

/// <summary>#3918: o lembrete mostra a hora de Brasília e a versão sobe para o seed trocar o template já gravado.</summary>
public class LembretePedidoAgendadoSeedTests
{
    [Theory]
    [InlineData("pedido_agendado_hoje_inapp_v1")]
    [InlineData("pedido_agendado_1h_inapp_v1")]
    [InlineData("pedido_agendado_10min_inapp_v1")]
    public async Task LembreteMostraAHoraDeBrasiliaENaoOInstanteUtc(string codigo)
    {
        var template = NotificacoesGlobaisSeed.BuildDefaultTemplates().Single(t => t.Codigo == codigo);
        var vars = new Dictionary<string, object?>
        {
            ["clienteNome"] = "Maria", ["scheduledFor"] = "2026-12-21T18:00:00Z", ["horaEntrega"] = "15:00"
        };

        var corpo = await new ScribanRenderer(NullLogger<ScribanRenderer>.Instance).RenderizarAsync(template.CorpoTemplate, vars);

        corpo.Should().Contain("Maria").And.Contain("(15:00)").And.NotContain("18:00");
        vars.Remove("horaEntrega");
        (await new ScribanRenderer(NullLogger<ScribanRenderer>.Instance).RenderizarAsync(template.CorpoTemplate, vars))
            .Should().NotContain("()", "o worker antigo ainda no ar não manda a hora");
        template.Versao.Should().Be(2, "o seed só atualiza o template gravado quando a versão sobe");
    }
}
