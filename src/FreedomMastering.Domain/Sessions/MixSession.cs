namespace FreedomMastering.Domain.Sessions;

public sealed record MixSession(
    Guid Id,
    int SchemaVersion,
    string Name,
    DateTimeOffset CreatedAt,
    IReadOnlyList<StemTrack> Stems,
    string? StereoMasterSourcePath = null,
    MixBusSettings? MixBus = null,
    MasteringSettings? Master = null);
