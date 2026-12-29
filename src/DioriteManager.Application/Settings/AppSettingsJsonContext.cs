using System.Text.Json.Serialization;

namespace DioriteManager.Application.Settings;

/// <summary>Source-generated JSON metadata for the local application settings file.</summary>
[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(AppSettings))]
public partial class AppSettingsJsonContext : JsonSerializerContext
{
}
