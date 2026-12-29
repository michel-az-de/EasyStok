using EasyStock.Application.Ports.Output.Persistence;
using FluentAssertions;
using Mono.Cecil;

namespace EasyStock.ArchitectureTests;

/// <summary>
/// #378: quem grava no Caixa toma a trava do dia (<see cref="ICaixaRepository.TravarSaidasAsync"/>), a mesma do
/// fechamento. Sem ela, um lançamento entra ou sai enquanto o dia fecha e o retrato do fechamento diverge do extrato.
/// Lê o IL e sobe de lambda e máquina async até o tipo escrito. O EasyStock.Worker não está na saída deste projeto.
/// Não enxerga movimento mudado direto no DbContext, como a edição pelo aparelho no sync (#4149).
/// </summary>
[Trait("Category", "Architecture")]
public class GravacaoNoCaixaTomaATravaIlTests
{
    private static readonly string Repositorio = typeof(ICaixaRepository).FullName!;

    private static readonly HashSet<string> Gravacoes = new(StringComparer.Ordinal)
    {
        nameof(ICaixaRepository.AddMovimentoAsync), nameof(ICaixaRepository.TryAddMovimentoAsync),
        nameof(ICaixaRepository.UpdateMovimentoAsync), nameof(ICaixaRepository.AddFechamentoAsync),
    };

    /// <summary>Gravam sem tomar a trava, cada um com o seu motivo. A lista só encolhe.</summary>
    private static readonly HashSet<string> SemTrava = new(StringComparer.Ordinal)
    {
        // Só roda dentro da transação do estorno de parcela, que já tomou a trava.
        "EasyStock.Application.UseCases.Financeiro.Pagamentos.EstornoDoMovimentoDaParcela",
        // Abertura automática, única por índice (ix_movimentos_caixa_abertura_unica). Roda com o pedido travado, e a trava
        // do Caixa vem sempre antes da do pedido (#4032): entra junto com o pagamento na #4149.
        "EasyStock.Application.UseCases.RegistrarPagamentoPedido.RegistrarPagamentoPedidoUseCase",
    };

    [Fact]
    public void Quem_grava_no_caixa_toma_a_trava_do_dia()
    {
        var chamadas = ChamadasAoRepositorio();
        var semTrava = chamadas.Where(c => c.Value.Overlaps(Gravacoes) && !c.Value.Contains(nameof(ICaixaRepository.TravarSaidasAsync)))
            .Select(c => c.Key).Order(StringComparer.Ordinal).ToList();

        chamadas.Should().NotBeEmpty("a varredura precisa enxergar os gravadores do Caixa");
        semTrava.Except(SemTrava).Should().BeEmpty(
            "gravação no Caixa fora da trava do dia corre com o fechamento: tome TravarSaidasAsync na transação, antes da trava do pedido");
        SemTrava.Except(semTrava).Should().BeEmpty("a lista só encolhe: tire dela quem passou a tomar a trava ou deixou de gravar");
    }

    private static Dictionary<string, HashSet<string>> ChamadasAoRepositorio()
    {
        var chamadas = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var caminho in Directory.GetFiles(AppContext.BaseDirectory, "EasyStock.*.dll")
                     .Where(p => !Path.GetFileNameWithoutExtension(p).Contains("Tests", StringComparison.Ordinal)))
        {
            using var modulo = ModuleDefinition.ReadModule(caminho);
            foreach (var tipo in modulo.GetTypes())
            foreach (var chamada in tipo.Methods.Where(m => m.HasBody).SelectMany(m => m.Body.Instructions)
                         .Select(i => i.Operand).OfType<MethodReference>().Where(m => m.DeclaringType.FullName == Repositorio))
            {
                var origem = TipoDeOrigem(tipo);
                if (!chamadas.TryGetValue(origem, out var metodos)) chamadas[origem] = metodos = new(StringComparer.Ordinal);
                metodos.Add(chamada.Name);
            }
        }
        return chamadas;
    }

    private static string TipoDeOrigem(TypeDefinition tipo)
    {
        while (tipo.IsNested && tipo.Name.StartsWith('<')) tipo = tipo.DeclaringType;
        return tipo.FullName.Replace('/', '+');
    }
}
