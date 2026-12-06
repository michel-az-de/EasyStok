namespace EasyStock.Application.Services.Atendimento;

/// <summary>
/// Janela da retirada na loja (#3449, decisão da dona em 06/12): das 10h às 18h, as duas pontas inclusive, todos os dias.
/// Constante no código por ora: o expediente da loja é do atendimento (padrão 8h-22h) e não é o da retirada.
/// </summary>
public static class JanelaDeRetirada
{
    public static readonly TimeOnly Abre = new(10, 0);
    public static readonly TimeOnly Fecha = new(18, 0);

    public static bool Contem(TimeOnly horario) => horario >= Abre && horario <= Fecha;
}
