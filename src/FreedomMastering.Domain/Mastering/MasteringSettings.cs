namespace FreedomMastering.Domain.Sessions;

public enum LoudnessProfile { Streaming, Club, Broadcast, Custom }

public sealed record MasteringSettings(
    LoudnessProfile Profile = LoudnessProfile.Streaming,
    double TargetIntegratedLufs = -14,
    double MaximumTruePeakDbtp = -1,
    bool EnableEqualization = true,
    bool EnableBusCompression = true,
    bool EnableSaturation = false,
    bool EnableTruePeakLimiter = true,
    int ExportBitDepth = 24,
    bool ApplyDither = true);
