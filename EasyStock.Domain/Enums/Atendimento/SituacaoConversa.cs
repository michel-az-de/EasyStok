namespace EasyStock.Domain.Enums.Atendimento;

/// <summary>
/// Assumida: conversa aberta, atendida pela equipe (o valor 1, da antiga Automatica, foi aposentado).
/// Encerrada: terminal; a proxima mensagem do contato abre outra conversa.
/// O valor numerico e persistido e usado no indice parcial "uma conversa aberta por contato".
/// </summary>
public enum SituacaoConversa
{
    Assumida = 2,
    Encerrada = 3
}
