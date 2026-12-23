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
    /// <summary>Índice único global do merchant ativo: a Application distingue a recusa de merchant alheio de qualquer outra violação de unicidade (B-4, #3985).</summary>
    public const string IndiceIdentificadorAtivo = "ix_conexao_integracao_provedor_identificador_ativa";

    /// <summary>Índice único de uma linha por empresa e provedor: o primeiro Conectar em duas abas viola este, não o do merchant.</summary>
    public const string IndiceEmpresaProvedor = "ix_conexao_integracao_empresa_provedor";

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

    /// <summary>
    /// Quando o identificador externo foi conferido no provedor pela primeira vez (B-2). Só a conexão verificada alguma
    /// vez prende o identificador no índice global; a saúde atual não solta o dono. Trocar de loja zera.
    /// </summary>
    public DateTime? VerificadaEm { get; private set; }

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

    public static ConexaoIntegracao Criar(Guid empresaId, string provedor, string identificadorExterno, DateTime agora)
    {
        if (empresaId == Guid.Empty) throw new ArgumentException("EmpresaId é obrigatório.");
        return new()
        {
            Id = Guid.NewGuid(),
            EmpresaId = empresaId,
            Provedor = NormalizarProvedor(provedor),
            IdentificadorExterno = NormalizarIdentificador(identificadorExterno),
            Modo = ModoConexaoIntegracao.Producao,
            Saude = SaudeConexaoIntegracao.SemTeste,
            CriadaEm = agora,
            AlteradaEm = agora,
        };
    }

    public static string NormalizarProvedor(string? valor)
    {
        var p = (valor ?? "").Trim().ToLowerInvariant();
        if (p.Length is 0 or > ProvedorMaximo)
            throw new ArgumentException($"Provedor é obrigatório, até {ProvedorMaximo} caracteres.");
        return p;
    }

    /// <summary>
    /// Só UUID, gravado em minúsculas (formato D): o índice global diferencia maiúsculas e o merchant do iFood é UUID,
    /// então a mesma loja digitada de outro jeito não pode virar duas linhas.
    /// </summary>
    public static string NormalizarIdentificador(string? valor)
    {
        if (!Guid.TryParse(valor?.Trim(), out var id) || id == Guid.Empty)
            throw new ArgumentException("O identificador da loja deve ser um UUID válido.");
        return id.ToString("D");
    }

    /// <summary>
    /// Conecta de novo (ou troca o identificador): volta a Producao e sem teste. Já em Producao com o mesmo
    /// identificador não muda nada e devolve false. Em somente consulta com o mesmo identificador, só o modo muda (#3917):
    /// a conexão já testada segue no polling e o pedido aberto continua recebendo os eventos.
    /// </summary>
    public bool Reconectar(string identificadorExterno, DateTime agora)
    {
        identificadorExterno = NormalizarIdentificador(identificadorExterno);
        if (Modo == ModoConexaoIntegracao.Producao && IdentificadorExterno == identificadorExterno) return false;

        var religaAMesmaLoja = Modo == ModoConexaoIntegracao.SomenteConsulta && IdentificadorExterno == identificadorExterno;
        IdentificadorExterno = identificadorExterno;
        Modo = ModoConexaoIntegracao.Producao;
        AlteradaEm = agora;
        if (religaAMesmaLoja) return true;

        Saude = SaudeConexaoIntegracao.SemTeste;
        UltimoTesteEm = null;
        FalhasSeguidas = 0;
        VerificadaEm = null;
        return true;
    }

    /// <summary>
    /// Registra o resultado de um teste (B-1). Sucesso: saudável, zera as falhas e marca a verificação na primeira vez.
    /// Falha: falhando e mais uma falha seguida; a verificação anterior fica (o dono continua dono).
    /// </summary>
    public void RegistrarTeste(bool ok, DateTime agora)
    {
        UltimoTesteEm = agora;
        AlteradaEm = agora;
        if (ok)
        {
            Saude = SaudeConexaoIntegracao.Saudavel;
            FalhasSeguidas = 0;
            VerificadaEm ??= agora;
            return;
        }

        Saude = SaudeConexaoIntegracao.Falhando;
        FalhasSeguidas++;
    }

    /// <summary>A credencial ou a autorização do provedor venceu (B-1). Sai do polling; a verificação fica.</summary>
    public void MarcarVencida(DateTime agora)
    {
        Saude = SaudeConexaoIntegracao.Vencida;
        AlteradaEm = agora;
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
