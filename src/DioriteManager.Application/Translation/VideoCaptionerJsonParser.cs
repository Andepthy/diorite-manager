using System.Globalization;
using System.Text.Json;

namespace DioriteManager.Application.Translation;

public sealed record VideoCaptionerJsonSegment(
    long? StartMilliseconds,
    long? EndMilliseconds,
    string? TranslatedText);

public sealed record VideoCaptionerJsonDocument(
    IReadOnlyDictionary<int, VideoCaptionerJsonSegment> Segments,
    int ExtraKeyCount);

/// <summary>
/// Reads the JSON emitted by VideoCaptioner's subtitle command. The JSON is used as the
/// structured translation result; timing is checked separately and never trusted for the
/// final subtitle without comparing it with the source cues.
/// </summary>
public static class VideoCaptionerJsonParser
{
    public static VideoCaptionerJsonDocument Parse(string json, int expectedCount)
    {
        if (expectedCount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(expectedCount));
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException($"VideoCaptioner 返回的 JSON 无法解析：{exception.Message}", exception);
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException("VideoCaptioner 返回的 JSON 根节点不是对象。");
            }

            var segments = new Dictionary<int, VideoCaptionerJsonSegment>();
            var extraKeyCount = 0;
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (!int.TryParse(property.Name, NumberStyles.None, CultureInfo.InvariantCulture, out var key) ||
                    key <= 0 ||
                    key > expectedCount)
                {
                    extraKeyCount++;
                    continue;
                }

                if (property.Value.ValueKind != JsonValueKind.Object)
                {
                    segments[key] = new VideoCaptionerJsonSegment(null, null, null);
                    continue;
                }

                var translated = property.Value.TryGetProperty("translated_subtitle", out var translatedElement) &&
                                 translatedElement.ValueKind == JsonValueKind.String
                    ? translatedElement.GetString()
                    : null;
                segments[key] = new VideoCaptionerJsonSegment(
                    ReadMilliseconds(property.Value, "start_time"),
                    ReadMilliseconds(property.Value, "end_time"),
                    string.IsNullOrWhiteSpace(translated) ? null : translated);
            }

            return new VideoCaptionerJsonDocument(segments, extraKeyCount);
        }
    }

    private static long? ReadMilliseconds(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var value))
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.Number)
        {
            if (value.TryGetInt64(out var integer))
            {
                return integer;
            }

            if (value.TryGetDouble(out var number) && double.IsFinite(number))
            {
                try
                {
                    return checked((long)Math.Round(number));
                }
                catch (OverflowException)
                {
                    return null;
                }
            }
        }

        return null;
    }
}
