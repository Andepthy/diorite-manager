namespace DioriteManager.Application.Translation;

/// <summary>Converts Traditional Chinese characters to Simplified Chinese.</summary>
public interface ITraditionalToSimplifiedConverter
{
    string Convert(string text);
}

/// <summary>
/// Wraps the pure managed OpenCC t→cn conversion (character shapes plus OpenCC's
/// disambiguation phrases, without Taiwan/Hong Kong regional vocabulary conversion).
/// </summary>
public sealed class OpenCcTraditionalToSimplifiedConverter : ITraditionalToSimplifiedConverter
{
    private static readonly Lazy<Func<string, string>> Converter = new(
        () => global::OpenCC.OpenCC.Converter("t", "cn"),
        LazyThreadSafetyMode.ExecutionAndPublication);

    private readonly object _gate = new();

    public string Convert(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text;
        }

        lock (_gate)
        {
            return Converter.Value(text);
        }
    }
}
