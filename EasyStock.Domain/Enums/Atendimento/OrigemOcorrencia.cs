namespace EasyStock.Domain.Enums.Atendimento;

/// <summary>Quem abriu a ocorrência (S27): avaliação negativa ou a dona (<c>Agente</c> só existe em ocorrência antiga).</summary>
public enum OrigemOcorrencia
{
    Avaliacao = 0,
    Agente = 1,
    Dona = 2,
}
