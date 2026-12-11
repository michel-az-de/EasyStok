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
        "Passa a conversa para a dona. Depois disso você não responde mais nesta conversa. " +
        "O sistema manda a mensagem ao cliente: não escreva outra.";

    public string SchemaJson =>
        """{"type":"object","properties":{"motivo":{"type":"string","description":"Por que a dona precisa entrar, em uma frase"},"categoria":{"type":"string","enum":["duvida_produto","outro","pediu_pessoa","dinheiro","reclamacao"],"description":"Tipo do assunto: duvida_produto (prato, ingrediente, disponibilidade, preparo), pediu_pessoa, dinheiro (cobrança, estorno, valor), reclamacao, outro"}},"required":["motivo","categoria"],"additionalProperties":false}""";

    public async Task<string> ExecutarAsync(ContextoTurnoAgente contexto, JsonElement entrada, CancellationToken ct = default)
    {
        var motivo = FerramentaJson.LerTexto(entrada, "motivo") ?? "pedido do agente";
        // Ausente ou inválida cai em "outro": o turno não quebra por categoria mal escrita.
        var valor = FerramentaJson.LerTexto(entrada, "categoria");
        await escalador.EscalarAsync(contexto.EmpresaId, contexto.Conversa, motivo, contexto.Agora, ct);
        // Só depois de escalar: se a escalada falhar, o caminho de falha não herda a categoria.
        contexto.RegistrarCategoriaEscalada(Array.Find(Categorias, c => c.Valor == valor) is { Valor: not null } achada
            ? achada.Categoria : CategoriaEscalada.Outro);
        return FerramentaJson.Serializar(new { escalado = true });
    }
}
