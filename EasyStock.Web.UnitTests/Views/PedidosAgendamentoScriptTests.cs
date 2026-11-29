using System.Diagnostics;
using System.Text;
using System.Text.Json;
using FluentAssertions;

namespace EasyStock.Web.UnitTests.Views;

// #3475: roda no Node o JavaScript real do modal "Novo pedido" (o <script> de Pedidos/Index.cshtml), trocando
// so o que o Razor preencheria e a rede. O Node ja vem no runner do CI; sem ele o teste falha, nao pula.
public class PedidosAgendamentoScriptTests
{
    private const string Arnes = """
        const view = require('node:fs').readFileSync(process.argv.at(-1), 'utf8');
        const inicio = view.indexOf('function novoPedidoModal()');
        const fim = view.indexOf('</script>', inicio);
        if (inicio < 0 || fim < 0) throw new Error('script do modal nao achado em Pedidos/Index.cshtml');

        let js = view.slice(inicio, fim);
        const razor = '@Html.Raw(';
        for (let i = js.indexOf(razor); i >= 0; i = js.indexOf(razor)) {
            let j = i + razor.length;
            for (let abertos = 1; abertos > 0 && j < js.length; j++) abertos += js[j] === '(' ? 1 : js[j] === ')' ? -1 : 0;
            js = js.slice(0, i) + '[]' + js.slice(j);
        }

        const envios = [];
        globalThis.document = { querySelector: () => ({ value: 'token' }) };
        globalThis.esFetch = async (url, opcoes) => {
            envios.push({ url, corpo: JSON.parse(opcoes.body) });
            return { ok: true, status: 200, text: async () => JSON.stringify({ success: true, id: '0'.repeat(36) }) };
        };
        console.log = console.warn = console.error = console.group = console.groupEnd = console.table = () => {};
        const novoPedidoModal = new Function(js + '\nreturn novoPedidoModal;')();

        const botao = tela => tela.submit();
        const atalho = async tela => {
            const original = tela.submit;
            let envio;
            tela.submit = function () { return envio = original.call(this); };
            tela.handleKeydown({ key: 'Enter', ctrlKey: true, preventDefault() {} });
            await envio;
        };

        async function caso(form, modal = {}, acao = botao) {
            const tela = Object.assign(novoPedidoModal(), { open: true, $refs: {} }, modal);
            const item = { produtoId: 'produto', nome: 'Lasanha', quantidade: 1, precoUnitario: 10 };
            Object.assign(tela.form, { clienteId: 'cliente', itens: [item] }, form);
            const pode = tela.podeEnviar();
            const motivos = tela.motivosBloqueio();
            envios.length = 0;
            await acao(tela);
            return { pode, motivos, erro: tela.erroMsg, envios: [...envios] };
        }

        (async () => {
            const semData = { agendarAtivo: true, agendadoParaEm: '' };
            process.stdout.write(JSON.stringify({
                deslocamento: new Date(2026, 11, 5, 10).getTimezoneOffset(),
                semData: await caso(semData),
                atalhoSemData: await caso(semData, {}, atalho),
                comData: await caso({ agendarAtivo: true, agendadoParaEm: '2026-12-05T10:00' }),
                desmarcado: await caso({ agendarAtivo: false, agendadoParaEm: '2026-12-05T10:00' }),
                balcao: await caso({}, { vendaBalcao: true }),
            }));
        })().catch(e => { process.stderr.write(String(e.stack || e)); process.exit(1); });
        """;

    private static string CaminhoDaView()
    {
        var relativo = Path.Combine("EasyStock.Web", "Views", "Pedidos", "Index.cshtml");
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, relativo)))
            dir = dir.Parent;
        dir.Should().NotBeNull("a view de Pedidos precisa existir na arvore do repositorio");
        return Path.Combine(dir!.FullName, relativo);
    }

    private static async Task<JsonElement> RodarTela(string fusoDoAparelho)
    {
        var inicio = new ProcessStartInfo("node")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        inicio.ArgumentList.Add("-");
        inicio.ArgumentList.Add(CaminhoDaView());
        inicio.Environment["TZ"] = fusoDoAparelho;

        using var node = Process.Start(inicio)!;
        var saida = node.StandardOutput.ReadToEndAsync();
        var erro = node.StandardError.ReadToEndAsync();
        await node.StandardInput.WriteAsync(Arnes);
        node.StandardInput.Close();
        using var limite = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await node.WaitForExitAsync(limite.Token);

        node.ExitCode.Should().Be(0, "{0}", await erro);
        using var json = JsonDocument.Parse(await saida);
        return json.RootElement.Clone();
    }

    [Theory]
    [InlineData("semData")]
    [InlineData("atalhoSemData")]
    public async Task Agendar_sem_data_trava_o_envio_e_diz_o_motivo(string caso)
    {
        var resultado = (await RodarTela("America/Sao_Paulo")).GetProperty(caso);

        resultado.GetProperty("envios").GetArrayLength().Should().Be(0, "sem data o pedido sairia para agora");
        resultado.GetProperty("pode").GetBoolean().Should().BeFalse("o botao e o atalho dependem de podeEnviar()");
        resultado.GetProperty("motivos").EnumerateArray().Select(m => m.GetString())
            .Should().ContainSingle().Which.Should().Contain("data e a hora");
    }

    // O form tambem chama submit() direto (x-on:submit), sem passar pelo estado do botao.
    [Fact]
    public async Task Agendar_sem_data_pelo_submit_do_formulario_mostra_o_motivo()
    {
        var resultado = (await RodarTela("America/Sao_Paulo")).GetProperty("semData");

        resultado.GetProperty("erro").GetString().Should().Contain("data e a hora");
    }

    [Theory]
    [InlineData("America/Sao_Paulo", 180)]
    [InlineData("UTC", 0)]
    [InlineData("Asia/Tokyo", -540)]
    public async Task A_tela_envia_a_hora_digitada_em_qualquer_fuso_do_aparelho(string fuso, int deslocamentoEmMinutos)
    {
        var tela = await RodarTela(fuso);

        tela.GetProperty("deslocamento").GetInt32().Should().Be(deslocamentoEmMinutos, "o Node precisa ter assumido o fuso do caso");
        var envio = tela.GetProperty("comData").GetProperty("envios")[0];
        envio.GetProperty("url").GetString().Should().Be("/pedidos/json");
        envio.GetProperty("corpo").GetProperty("agendadoParaEm").GetString().Should().Be("2026-12-05T10:00");
    }

    [Fact]
    public async Task Pedido_sem_agendamento_e_venda_balcao_seguem_como_antes()
    {
        var tela = await RodarTela("America/Sao_Paulo");

        var desmarcado = tela.GetProperty("desmarcado").GetProperty("envios")[0];
        desmarcado.GetProperty("url").GetString().Should().Be("/pedidos/json");
        desmarcado.GetProperty("corpo").GetProperty("agendadoParaEm").ValueKind.Should().Be(JsonValueKind.Null);
        var balcao = tela.GetProperty("balcao").GetProperty("envios")[0];
        balcao.GetProperty("url").GetString().Should().Be("/pedidos/balcao.json");
        balcao.GetProperty("corpo").TryGetProperty("agendadoParaEm", out _).Should().BeFalse();
    }
}
