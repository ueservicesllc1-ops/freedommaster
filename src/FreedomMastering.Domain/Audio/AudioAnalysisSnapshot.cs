namespace FreedomMastering.Domain.Audio;

public sealed record TrackAnalysis(
    Guid TrackId,
    double IntegratedLufs,
    double SamplePeakDbfs,
    double TruePeakDbtp,
    double RmsDbfs,
    double CrestFactorDb,
    IReadOnlyList<double> BandEnergyDb,
    double StereoCorrelation,
    double StereoWidth,
    IReadOnlyList<SectionAnalysis> Sections);

public sealed record SectionAnalysis(string Label, TimeSpan Start, TimeSpan End, double IntegratedLufs);

public sealed record AudioAnalysisSnapshot(
    int SchemaVersion,
    int SampleRateHz,
    TimeSpan Duration,
    IReadOnlyList<TrackAnalysis> Tracks,
    double MixIntegratedLufs,
    double MixTruePeakDbtp,
    double MixStereoCorrelation,
    DateTimeOffset AnalyzedAt);
