namespace EasyStock.Infra.Async.Atendimento;

/// <summary>Chave estável de advisory lock (<c>bigint</c>) derivada do id da conversa (#3900): um turno por conversa por vez.</summary>
public static class ChaveDeTravaDaConversa
{
    private const long Sal = 0x3900_A551_57E4_0001;

    public static long De(Guid conversaId)
    {
        var bytes = conversaId.ToByteArray();
        return BitConverter.ToInt64(bytes, 0) ^ BitConverter.ToInt64(bytes, 8) ^ Sal;
    }
}
