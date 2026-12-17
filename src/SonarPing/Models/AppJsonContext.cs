using System.Text.Json.Serialization;

namespace SonarPing.Models;

[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(AppSettings))]
[JsonSerializable(typeof(WorkspaceProfile))]
[JsonSerializable(typeof(ExportDocument))]
internal sealed partial class AppJsonContext : JsonSerializerContext
{
}
