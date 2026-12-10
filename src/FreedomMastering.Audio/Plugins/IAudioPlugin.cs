namespace FreedomMastering.Audio.Plugins;

/// <summary>
/// Common contract for every built-in studio processor (EQ, Compressor, Multiband, Delay, Stereo, Limiter).
/// Mirrors a DAW/Waves-style plugin rack: named, bypassable, deterministic, and inspectable by the AI planner.
/// </summary>
public interface IAudioPlugin
{
    string Name { get; }
    bool Bypass { get; set; }
    string DescribeSettings();
    void Reset();
    void ProcessInPlace(float[] interleavedStereo, CancellationToken ct = default);
}
