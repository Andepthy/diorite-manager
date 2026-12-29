using System.Text.Json;
using System.Text.Json.Serialization;

namespace DioriteManager.Application.Settings;

/// <summary>
/// Serializes enum values as camelCase strings to keep the local settings file stable.
/// Kept explicit so source-generated JSON metadata stays trim and AOT safe.
/// </summary>
public sealed class CamelCaseEnumConverter<TEnum> : JsonConverter<TEnum>
    where TEnum : struct, Enum
{
    public override TEnum Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            var text = reader.GetString();
            if (!string.IsNullOrEmpty(text) &&
                Enum.TryParse<TEnum>(text, ignoreCase: true, out var value) &&
                Enum.IsDefined(value))
            {
                return value;
            }

            throw new JsonException($"无法将“{text}”解析为 {typeof(TEnum).Name}。");
        }

        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var number))
        {
            var value = (TEnum)Enum.ToObject(typeof(TEnum), number);
            if (Enum.IsDefined(value))
            {
                return value;
            }
        }

        throw new JsonException($"无法将 JSON 令牌解析为 {typeof(TEnum).Name}。");
    }

    public override void Write(Utf8JsonWriter writer, TEnum value, JsonSerializerOptions options)
    {
        writer.WriteStringValue(JsonNamingPolicy.CamelCase.ConvertName(value.ToString()));
    }
}
