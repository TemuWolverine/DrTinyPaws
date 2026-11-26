using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace DrTinyPaws.Services.Sync;

internal sealed class GoogleDriveFileMetadata
{
    public string Name { get; set; } = string.Empty;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? Parents { get; set; }
}

[JsonSourceGenerationOptions(
    WriteIndented = false,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(SyncSnapshot))]
[JsonSerializable(typeof(GoogleDriveFileMetadata))]
[JsonSerializable(typeof(Dictionary<string, string>), TypeInfoPropertyName = "StringDictionary")]
internal partial class SyncJsonContext : JsonSerializerContext
{
}
