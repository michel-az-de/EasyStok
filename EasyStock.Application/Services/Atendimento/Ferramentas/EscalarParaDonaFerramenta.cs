using System.Text.Json;
using EasyStock.Domain.Enums.Atendimento;

namespace EasyStock.Application.Services.Atendimento.Ferramentas;

/// <summary><c>escalar_para_dona(motivo, categoria)</c>: a conversa sai do automático e a dona é avisada (aviso completo na S07).</summary>
public sealed class EscalarParaDonaFerramenta(IEscaladorConversa escalador) : IFerramentaAgente
{
    // #3682: o enum fechado do schema; o texto é o valor que o modelo envia.
    private static readonly (string Valor, CategoriaEscalada Categoria)[] Categorias =
    [
        ("duvida_produto", CategoriaEscalada.DuvidaProduto), ("outro", CategoriaEscalada.Outro),
        ("pediu_pessoa", CategoriaEscalada.PediuPessoa), ("dinheiro", CategoriaEscalada.Dinheiro),
        ("reclamacao", CategoriaEscalada.Reclamacao)
    ];

    public string Nome => "escalar_para_dona";

    public string Descricao =>
        "Passa a conversa para a dona. Depois disso você não responde mais nesta conversa, " +
        "exceto em duvida_produto e outro, informados de fato: a dona só é avisada e você segue atendendo. " +
        "O sistema manda a mensagem ao cliente: não escreva outra.";

    public string SchemaJson =>
        """{"type":"object","properties":{"motivo":{"type":"string","description":"Por que a dona precisa entrar, em uma frase"},"categoria":{"type":"string","enum":["duvida_produto","outro","pediu_pessoa","dinheiro","reclamacao"],"description":"Tipo do assunto: duvida_produto (prato, ingrediente, disponibilidade, preparo), pediu_pessoa, dinheiro (cobrança, estorno, valor), reclamacao, outro"}},"required":["motivo","categoria"],"additionalProperties":false}""";

    public async Task<string> ExecutarAsync(ContextoTurnoAgente contexto, JsonElement entrada, CancellationToken ct = default)
    {
        var motivo = FerramentaJson.LerTexto(entrada, "motivo") ?? "pedido do agente";
        // Ausente ou inválida cai em "outro": o turno não quebra por categoria mal escrita.
        var valor = FerramentaJson.LerTexto(entrada, "categoria");
        var achada = Array.Find(Categorias, c => c.Valor == valor);
        var categoria = achada.Valor is not null ? achada.Categoria : CategoriaEscalada.Outro;
        // #3682: só duvida_produto e outro, informados de fato, avisam a equipe e o atendimento segue; ausente, inválida e o resto param o Assistente.
        var segue = achada.Valor is not null && categoria is CategoriaEscalada.DuvidaProduto or CategoriaEscalada.Outro;
        if (segue)
        {
            await escalador.AvisarOuPararAsync(contexto.EmpresaId, contexto.Conversa, motivo, contexto.Agora, ct, categoria.ToString());
            contexto.RegistrarAviso();
        }
        else
            await escalador.EscalarAsync(contexto.EmpresaId, contexto.Conversa, motivo, contexto.Agora, ct);
        // Só depois de escalar: se a escalada falhar, o caminho de falha não herda a categoria.
        contexto.RegistrarCategoriaEscalada(categoria);
        return FerramentaJson.Serializar(new { escalado = contexto.Conversa.Situacao != SituacaoConversa.Automatica });
    }
}
