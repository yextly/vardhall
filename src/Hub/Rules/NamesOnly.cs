using System.Text.Json;
using System.Text.Json.Serialization;

namespace Yextly.Vardhall.Hub.Rules;

/// <summary>Takes one name. Not a number, because a later version can give it to another name, and not several names, because the usual converter makes another value of them.</summary>
internal sealed class NamesOnly<T> : JsonConverter<T>
    where T : struct, Enum
{
    public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var text = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
        return Enum.GetNames<T>().FirstOrDefault(x => x.Equals(text, StringComparison.OrdinalIgnoreCase)) is { } name ? Enum.Parse<T>(name) : throw new JsonException();
    }

    public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) => writer.WriteStringValue(value.ToString());
}
