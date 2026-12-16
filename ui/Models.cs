namespace CodexLimitsWidget;

public sealed record LimitWindow(string Id, string Label, double? RemainingPercent, long? ResetAtUnix, int? WindowMinutes);
public sealed record UsageSnapshot(DateTimeOffset FetchedAt, string Status, string? Message, string? PlanType,
    IReadOnlyList<LimitWindow> Windows, string? CreditsText);
