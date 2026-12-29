using System.Text.Json.Serialization;
using DioriteManager.Application.Backups;

namespace DioriteManager.Infrastructure.Backups;

/// <summary>Source-generated JSON metadata for the backup manifest.</summary>
[JsonSourceGenerationOptions(
    PropertyNameCaseInsensitive = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    WriteIndented = true,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(BackupManifest))]
internal partial class BackupJsonContext : JsonSerializerContext
{
}
