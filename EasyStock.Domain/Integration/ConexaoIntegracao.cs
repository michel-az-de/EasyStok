namespace EasyStock.Domain.Integration;

/// <summary>Como a conexão da loja com o provedor se comporta (eixo separado da saúde, I5.1).</summary>
public enum ModoConexaoIntegracao
{
    /// <summary>Em produção: o provedor pode ser chamado.</summary>
    Producao = 1,

    /// <summary>Desconectada com pedido ainda aberto: só leitura e fechamento até o último pedido terminar.</summary>
    SomenteConsulta = 2,

    /// <summary>Desconectado de vez. Libera o identificador externo para outra empresa.</summary>
    Desconectado = 3,
}

/// <summary>Resultado do último teste da conexão (eixo separado do modo, I5.1).</summary>
public enum SaudeConexaoIntegracao
{
    /// <summary>Nunca testada: fica fora do polling até o primeiro teste passar.</summary>
    SemTeste = 0,
    Saudavel = 1,
    Falhando = 2,
    Vencida = 3,
}

/// <summary>
/// Uma loja conectada a um provedor (F1.1, #3857; I5.1). Um identificador externo (ex.: o merchant do iFood)
/// nunca pertence a duas empresas ao mesmo tempo: o índice único global por provedor e identificador, nas linhas
/// não desconectadas, é quem garante. Não guarda segredo.
/// </summary>
public sealed class ConexaoIntegracao
{
    public const int ProvedorMaximo = 40;
    public const int IdentificadorMaximo = 120;

    public Guid Id { get; private set; }
    public Guid EmpresaId { get; private set; }
    public string Provedor { get; private set; } = "";
    public string IdentificadorExterno { get; private set; } = "";
    public ModoConexaoIntegracao Modo { get; private set; }
    public SaudeConexaoIntegracao Saude { get; private set; }
    public DateTime? UltimoTesteEm { get; private set; }
    public int FalhasSeguidas { get; private set; }
    public DateTime CriadaEm { get; private set; }
    public DateTime AlteradaEm { get; private set; }

    /// <summary>Token de concorrência: xmin do Postgres (#3876).</summary>
    public uint Revisao { get; private set; }

    private ConexaoIntegracao() { }

    /// <summary>
    /// Entra no polling: já testada com sucesso e em produção ou em somente consulta (UC02 E.1: a conexão em
    /// desvinculação segue no polling até o último pedido concluir ou cancelar).
    /// </summary>
    public bool EntraNoPolling =>
        (Modo is ModoConexaoIntegracao.Producao or ModoConexaoIntegracao.SomenteConsulta) && Saude == SaudeConexaoIntegracao.Saudavel;

    public static ConexaoIntegracao Criar(Guid empresaId, string provedor, string identificadorExterno, DateTime agora) => new()
    {
        Id = Guid.NewGuid(),
        EmpresaId = empresaId,
        Provedor = provedor,
        IdentificadorExterno = identificadorExterno,
        Modo = ModoConexaoIntegracao.Producao,
        Saude = SaudeConexaoIntegracao.SemTeste,
        CriadaEm = agora,
        AlteradaEm = agora,
    };

    /// <summary>
    /// Conecta de novo (ou troca o identificador): volta a Producao e sem teste. Já em Producao com o mesmo
    /// identificador não muda nada e devolve false. Em somente consulta com o mesmo identificador, só o modo muda (#3917):
    /// a conexão já testada segue no polling e o pedido aberto continua recebendo os eventos.
    /// </summary>
    public bool Reconectar(string identificadorExterno, DateTime agora)
    {
        if (Modo == ModoConexaoIntegracao.Producao && IdentificadorExterno == identificadorExterno) return false;

        var religaAMesmaLoja = Modo == ModoConexaoIntegracao.SomenteConsulta && IdentificadorExterno == identificadorExterno;
        IdentificadorExterno = identificadorExterno;
        Modo = ModoConexaoIntegracao.Producao;
        AlteradaEm = agora;
        if (religaAMesmaLoja) return true;

        Saude = SaudeConexaoIntegracao.SemTeste;
        UltimoTesteEm = null;
        FalhasSeguidas = 0;
        return true;
    }

    /// <summary>
    /// Desconecta e devolve se algo mudou. Com pedido aberto vai a <see cref="ModoConexaoIntegracao.SomenteConsulta"/>;
    /// sem pedido aberto, a <see cref="ModoConexaoIntegracao.Desconectado"/>. Já desconectada, ou já em somente
    /// consulta com pedido ainda aberto, não muda nada.
    /// </summary>
    public bool Desconectar(bool temPedidoAberto, DateTime agora)
    {
        var novo = temPedidoAberto ? ModoConexaoIntegracao.SomenteConsulta : ModoConexaoIntegracao.Desconectado;
        if (Modo == ModoConexaoIntegracao.Desconectado || Modo == novo) return false;

        Modo = novo;
        AlteradaEm = agora;
        return true;
    }
}
