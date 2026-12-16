using SonarPing.Models;

namespace SonarPing.Services;

/// <summary>
/// Stable app-facing API for writing diagnostics.
/// Contract: severity + message (+ optional timestamp). Extra columns later.
/// </summary>
public interface IDiagnosticsSink
{
    void Add(
        DiagnosticSeverity severity,
        string message,
        DateTimeOffset? timestamp = null);
}
