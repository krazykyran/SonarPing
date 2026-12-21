namespace SonarPing.Models;

public readonly record struct ChartPoint(DateTimeOffset TimestampUtc, bool Success, long? RttMs);
