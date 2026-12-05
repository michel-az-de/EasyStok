namespace EasyStock.Domain.Enums.Operacao;

/// <summary>Urgência de uma <see cref="Entities.Operacao.DeckMensagem"/> (#3612). Persistido como int.</summary>
public enum NivelDeckMensagem
{
    Info = 1,
    Aviso = 2,
    Urgente = 3,
}
