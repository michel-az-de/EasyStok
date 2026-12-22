namespace EasyStock.Domain.Integration;

/// <summary>Quem leva o pedido do canal até a cliente.</summary>
public enum QuemEntregaNoCanal
{
    /// <summary>A entrega é do próprio canal (ex.: entregador do iFood).</summary>
    Canal = 1,

    /// <summary>A entrega é da loja.</summary>
    Loja = 2,
}

/// <summary>
/// O que o pedido de um canal externo (iFood) traz e o <c>Pedido</c> não guarda (F1.4, #3860; ADR-0075). Tabela 1:1
/// com o pedido: o pedido não ganha coluna de canal. Único por empresa, canal e id externo. O documento da cliente e o
/// JSON bruto são dado pessoal e saem depois de 1 ano (D20, <see cref="Expurgar"/>); os valores ficam.
/// </summary>
public sealed class PedidoCanal
{
    public const int CanalMaximo = 20;
    public const int IdExternoMaximo = 120;
    public const int DisplayIdMaximo = 40;
    public const int CodigoColetaMaximo = 40;
    public const int DocumentoMaximo = 30;

    /// <summary>D20 (16/12): quanto tempo o documento e o JSON bruto ficam guardados.</summary>
    public const int RetencaoEmAnos = 1;

    public Guid Id { get; private set; }
    public Guid EmpresaId { get; private set; }
    public Guid PedidoId { get; private set; }
    public string Canal { get; private set; } = "";
    public string IdExterno { get; private set; } = "";
    public string? DisplayId { get; private set; }
    public bool EhTeste { get; private set; }
    public QuemEntregaNoCanal? QuemEntrega { get; private set; }
    public DateTime? PrazoAceiteEm { get; private set; }
    public DateTime? AceitoEm { get; private set; }

    /// <summary>Parte do desconto que o canal paga (patrocínio do iFood e afins).</summary>
    public decimal SubsidioCanal { get; private set; }

    /// <summary>Taxas que o canal cobra da cliente e fica com elas (ex.: taxa de pedido pequeno).</summary>
    public decimal TaxasCanal { get; private set; }

    /// <summary>Troco do pedido em dinheiro na entrega: valor com que a cliente vai pagar. Null sem troco.</summary>
    public decimal? Troco { get; private set; }
    public string? CodigoColeta { get; private set; }

    /// <summary>CPF ou CNPJ para a nota. Dado pessoal: some em <see cref="RetencaoEmAnos"/> ano.</summary>
    public string? DocumentoNota { get; private set; }

    /// <summary>Resposta do canal como chegou, sem segmentação. Dado pessoal: some em <see cref="RetencaoEmAnos"/> ano.</summary>
    public string? JsonBruto { get; private set; }
    public DateTime CriadoEm { get; private set; }

    /// <summary>Token de concorrência: xmin do Postgres.</summary>
    public uint Revisao { get; private set; }

    private PedidoCanal() { }

    public static PedidoCanal Criar(
        Guid empresaId, Guid pedidoId, string canal, string idExterno, DateTime agora,
        string? displayId = null, bool ehTeste = false, QuemEntregaNoCanal? quemEntrega = null,
        DateTime? prazoAceiteEm = null, decimal subsidioCanal = 0m, decimal taxasCanal = 0m, decimal? troco = null,
        string? codigoColeta = null, string? documentoNota = null, string? jsonBruto = null)
    {
        if (string.IsNullOrWhiteSpace(canal)) throw new RegraDeDominioVioladaException("O canal do pedido é obrigatório.");
        if (string.IsNullOrWhiteSpace(idExterno)) throw new RegraDeDominioVioladaException("O id do pedido no canal é obrigatório.");
        if (subsidioCanal < 0m || taxasCanal < 0m || troco < 0m)
            throw new RegraDeDominioVioladaException("Subsídio, taxas e troco do canal não podem ser negativos.");

        return new PedidoCanal
        {
            Id = Guid.NewGuid(),
            EmpresaId = empresaId,
            PedidoId = pedidoId,
            Canal = canal.Trim().ToLowerInvariant(),
            IdExterno = idExterno.Trim(),
            DisplayId = displayId,
            EhTeste = ehTeste,
            QuemEntrega = quemEntrega,
            PrazoAceiteEm = prazoAceiteEm,
            SubsidioCanal = subsidioCanal,
            TaxasCanal = taxasCanal,
            Troco = troco,
            CodigoColeta = codigoColeta,
            DocumentoNota = documentoNota,
            JsonBruto = jsonBruto,
            CriadoEm = agora,
        };
    }

    /// <summary>Só o que foi criado antes disto já passou da retenção.</summary>
    public static DateTime LimiteDeRetencao(DateTime agora) => agora.AddYears(-RetencaoEmAnos);

    /// <summary>Apaga o documento e o JSON bruto se passou a retenção; os valores ficam. Devolve se apagou algo.</summary>
    public bool Expurgar(DateTime agora)
    {
        if (CriadoEm >= LimiteDeRetencao(agora) || (DocumentoNota is null && JsonBruto is null)) return false;

        DocumentoNota = null;
        JsonBruto = null;
        return true;
    }
}
