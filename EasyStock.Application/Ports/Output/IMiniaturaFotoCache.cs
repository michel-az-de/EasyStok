namespace EasyStock.Application.Ports.Output;

/// <summary>
/// Miniatura de foto guardada na memória do servidor que a serve (#3576). Uma única geração por chave:
/// pedidos simultâneos da mesma foto esperam a mesma tarefa; falha não fica guardada.
/// </summary>
public interface IMiniaturaFotoCache
{
    Task<T> ObterOuGerarAsync<T>(string chave, TimeSpan validade, Func<Task<T>> gerar);
}
