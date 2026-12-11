namespace EasyStock.Domain.Enums.Atendimento;

/// <summary>#3682: por que o Assistente passou a conversa para a dona; só <see cref="DuvidaProduto"/> muda o texto ao cliente.</summary>
public enum CategoriaEscalada
{
    DuvidaProduto,
    Outro,
    PediuPessoa,
    Dinheiro,
    Reclamacao
}
