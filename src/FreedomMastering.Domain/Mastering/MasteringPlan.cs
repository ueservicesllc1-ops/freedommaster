namespace FreedomMastering.Domain.Sessions;

public sealed record MasteringPlan(
    int SchemaVersion,
    MasteringSettings Settings,
    string Summary,
    IReadOnlyList<string> MeasuredReasons,
    string? Provider = null,
    string? Model = null);
