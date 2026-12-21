using EasyStock.Application.UseCases.Atendimento.Comanda;
using EasyStock.Domain.Entities.Atendimento;

namespace EasyStock.Application.Services.Atendimento.Assistente;

/// <summary>
/// #3900: o que identifica loja, conversa e cliente num turno. Quem monta é o turno (nunca o modelo): o executor das
/// ferramentas só usa estes valores, qualquer id de empresa, cliente ou telefone vindo do modelo é ignorado.
/// </summary>
/// <param name="Cardapio">Já carregado; ver <see cref="CardapioParaPrompt.De"/>.</param>
/// <param name="Agora">Data e hora no fuso da loja.</param>
/// <param name="SlaRespostaMinutos">Prazo de resposta da equipe dentro do horário.</param>
public sealed record ContextoFerramentasAssistente(
    Guid EmpresaId,
    Conversa Conversa,
    EstadoAssistenteConversa Estado,
    IReadOnlyList<ItemCardapioPrompt> Cardapio,
    DateTimeOffset Agora,
    TimeOnly HumanoDas,
    TimeOnly HumanoAte,
    int SlaRespostaMinutos);

/// <summary>Converte o cardápio da comanda no cardápio do prompt: item sem porção = Guid do item; com porções, uma linha por porção (<c>item/porcao</c>).</summary>
public static class CardapioParaPrompt
{
    public static IReadOnlyList<ItemCardapioPrompt> De(CardapioDaComandaResult cardapio)
    {
        var linhas = new List<ItemCardapioPrompt>();
        foreach (var item in cardapio.Itens)
        {
            if (!cardapio.Porcoes.TryGetValue(item.Id, out var porcoes) || porcoes.Count == 0)
            {
                linhas.Add(new ItemCardapioPrompt(item.Id.ToString(), item.Nome, item.PrecoCentavos / 100m, Unidade(item.PesoExibicao), item.Disponivel, item.Descricao));
                continue;
            }

            linhas.AddRange(porcoes.Select(p => new ItemCardapioPrompt(
                $"{item.Id}/{p.Id}", $"{item.Nome} ({p.Rotulo})", p.Preco, "un", item.Disponivel && p.Disponivel, item.Descricao)));
        }

        return linhas;
    }

    private static string Unidade(string? pesoExibicao) =>
        pesoExibicao?.Contains("kg", StringComparison.OrdinalIgnoreCase) == true ? "kg" : "un";
}
