namespace FreedomMastering.Domain.Sessions;

public sealed record TrackMixDecision(Guid TrackId, ChannelMixSettings Settings, string Rationale);

public sealed record MixPlan(
    int SchemaVersion,
    IReadOnlyList<TrackMixDecision> TrackDecisions,
    MixBusSettings BusSettings,
    string Summary,
    string? Provider = null,
    string? Model = null);
