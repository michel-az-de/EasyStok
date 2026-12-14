using System.Collections.Concurrent;
using EasyStock.Application.Ports.Output.Pagamentos;
using NSubstitute;

namespace EasyStock.Api.IntegrationTests.Atendimento;

public sealed partial class PedidoConversaConcorrenciaTests
{
    // Apenas fronteiras externas controladas; o resto é real.
    private sealed class EstornosBrowserControlados
    {
        private readonly ConcurrentDictionary<string, EstornoMercadoPagoResult> _porChave = new();
        private int _id = 900000;
        private string _modo = "approved";
        private readonly ConcurrentDictionary<string, string> _modos = new();
        public EstornosBrowserControlados(IMercadoPagoClient mp)
        {
            mp.ListarEstornosAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(c =>
                (IReadOnlyList<EstornoMercadoPagoResult>)_porChave.Values.Where(e => e.PagamentoId == c.Arg<string>()).ToArray());
            mp.EstornarAsync(Arg.Any<string>(), Arg.Any<decimal>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(c =>
                _porChave.GetOrAdd(c.ArgAt<string>(2), _ => new EstornoMercadoPagoResult(Interlocked.Increment(ref _id).ToString(),
                    c.Arg<decimal>(), _modos.GetValueOrDefault(c.ArgAt<string>(0), _modo), c.ArgAt<string>(0), DateTime.UtcNow)));
            mp.ConsultarEstornoAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(c =>
                _porChave.Values.SingleOrDefault(e => e.PagamentoId == c.ArgAt<string>(0) && e.EstornoId == c.ArgAt<string>(1)));
        }
        public void DefinirModo(string situacao, IEnumerable<string>? pagamentos = null)
        {
            if (situacao is not ("pending" or "approved" or "rejected")) throw new ArgumentException("Situação controlada inválida.");
            if (pagamentos is null) _modo = situacao;
            else foreach (var id in pagamentos) _modos[id] = situacao;
        }
        public void Conciliar(string pagamentoId, string situacao)
        {
            DefinirModo(situacao, [pagamentoId]);
            foreach (var entrada in _porChave.Where(p => p.Value.PagamentoId == pagamentoId))
                _porChave[entrada.Key] = entrada.Value with { Status = situacao };
        }
    }
}
