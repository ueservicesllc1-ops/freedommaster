namespace FreedomMastering.Domain.Sessions;

/// <summary>Values are engineering controls, not unbounded prose emitted by an AI model.</summary>
public sealed record ChannelMixSettings(
    double GainDb = 0,
    double Pan = 0,
    double Width = 1,
    double HighPassHz = 0,
    double LowShelfDb = 0,
    double PresenceDb = 0,
    double HighShelfDb = 0,
    double CompressorRatio = 1,
    double CompressorThresholdDb = 0,
    double CompressorAttackMs = 20,
    double CompressorReleaseMs = 120)
{
    public void Validate()
    {
        Require(GainDb, -60, 12, nameof(GainDb));
        Require(Pan, -1, 1, nameof(Pan));
        Require(Width, 0, 2, nameof(Width));
        Require(HighPassHz, 0, 1000, nameof(HighPassHz));
        Require(LowShelfDb, -12, 12, nameof(LowShelfDb));
        Require(PresenceDb, -12, 12, nameof(PresenceDb));
        Require(HighShelfDb, -12, 12, nameof(HighShelfDb));
        Require(CompressorRatio, 1, 20, nameof(CompressorRatio));
        Require(CompressorThresholdDb, -60, 0, nameof(CompressorThresholdDb));
        Require(CompressorAttackMs, 0.1, 200, nameof(CompressorAttackMs));
        Require(CompressorReleaseMs, 5, 2000, nameof(CompressorReleaseMs));
    }

    private static void Require(double value, double min, double max, string name)
    {
        if (!double.IsFinite(value) || value < min || value > max)
            throw new ArgumentOutOfRangeException(name, value, $"Must be between {min} and {max}.");
    }
}
