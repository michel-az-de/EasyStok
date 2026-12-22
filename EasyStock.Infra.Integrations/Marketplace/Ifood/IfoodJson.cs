using System.Text.Json;
using System.Text.Json.Serialization;

namespace EasyStock.Infra.Integrations.Marketplace.Ifood;

internal static class IfoodJson
{
    public static readonly JsonSerializerOptions Opcoes = Criar();

    private static JsonSerializerOptions Criar()
    {
        var opcoes = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        opcoes.Converters.Add(new EnumTolerante());
        return opcoes;
    }

    /// <summary>
    /// A doc do iFood manda tolerar enum novo (02 §2.7): valor que o enum não conhece vira <c>default</c>, que o DTO
    /// declara como <c>Desconhecido = 0</c>, e a leitura não quebra.
    /// </summary>
    private sealed class EnumTolerante : JsonConverterFactory
    {
        public override bool CanConvert(Type tipo) => tipo.IsEnum;

        public override JsonConverter CreateConverter(Type tipo, JsonSerializerOptions opcoes) =>
            (JsonConverter)Activator.CreateInstance(typeof(Conversor<>).MakeGenericType(tipo))!;

        private sealed class Conversor<T> : JsonConverter<T> where T : struct, Enum
        {
            public override T Read(ref Utf8JsonReader reader, Type tipo, JsonSerializerOptions opcoes)
            {
                switch (reader.TokenType)
                {
                    case JsonTokenType.String when Enum.TryParse<T>(reader.GetString(), ignoreCase: true, out var nome):
                        return nome;
                    case JsonTokenType.Number when reader.TryGetInt64(out var numero)
                                                   && Enum.IsDefined(typeof(T), Enum.ToObject(typeof(T), numero)):
                        return (T)Enum.ToObject(typeof(T), numero);
                    default:
                        reader.Skip();
                        return default;
                }
            }

            public override void Write(Utf8JsonWriter writer, T valor, JsonSerializerOptions opcoes) =>
                writer.WriteStringValue(valor.ToString());
        }
    }
}
