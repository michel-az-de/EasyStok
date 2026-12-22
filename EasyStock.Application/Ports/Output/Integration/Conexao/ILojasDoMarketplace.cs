namespace EasyStock.Application.Ports.Output.Integration.Conexao;

/// <summary>Uma loja que a conta do integrador está autorizada a operar no marketplace.</summary>
public sealed record LojaDoMarketplace(string Id, string? Nome);

/// <summary>A consulta ao marketplace falhou (rede, 5xx, credencial recusada): não dá para dizer se a loja é autorizada.</summary>
public sealed class LojasIndisponiveisException(string mensagem, Exception? causa = null) : Exception(mensagem, causa);

/// <summary>
/// Lojas que as credenciais do integrador alcançam no marketplace (B-2). É a prova de posse do identificador digitado.
/// </summary>
public interface ILojasDoMarketplace
{
    /// <summary>
    /// As lojas autorizadas, ou nulo quando não há como conferir (cliente desligado por falta de credencial, ou provedor sem
    /// suporte): quem chama grava a conexão sem teste. Falha da consulta lança <see cref="LojasIndisponiveisException"/>.
    /// </summary>
    Task<IReadOnlyList<LojaDoMarketplace>?> ListarAsync(string provedor, CancellationToken ct = default);
}
