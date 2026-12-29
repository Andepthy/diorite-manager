using System.Text.Json.Serialization;
using DioriteManager.Application.Settings;

namespace DioriteManager.Application.Translation;

/// <summary>Source-generated JSON metadata for task snapshots of the custom replacement list.</summary>
[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(TextReplacementRule[]))]
public partial class TextReplacementSnapshotJsonContext : JsonSerializerContext
{
}
