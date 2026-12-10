namespace FreedomMastering.Domain.Audio;

public sealed record AudioFileMetadata(
    string Container,
    string Codec,
    int SampleRateHz,
    int ChannelCount,
    int BitDepth,
    long FrameCount)
{
    public TimeSpan Duration => SampleRateHz > 0
        ? TimeSpan.FromSeconds((double)FrameCount / SampleRateHz)
        : TimeSpan.Zero;
}
