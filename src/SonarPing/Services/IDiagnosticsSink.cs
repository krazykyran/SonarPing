using SonarPing.Models;

namespace SonarPing.Services;

/// <summary>
/// Signal-only diagnostics sink with Hostname column support.
/// </summary>
public interface IDiagnosticsSink
{
    void Add(
        DiagnosticSeverity severity,
        string hostname,
        string message,
        DiagnosticKind kind = DiagnosticKind.System,
        string? hostId = null,
        long? sampleId = null,
        DateTimeOffset? timestamp = null,
        bool persist = true);
}
