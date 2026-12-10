using FreedomMastering.Domain.Audio;
using FreedomMastering.Domain.Sessions;

namespace FreedomMastering.Audio;

public interface IAudioAnalyzer
{
    Task<AudioAnalysisSnapshot> AnalyzeAsync(MixSession session, IProgress<double>? progress, CancellationToken cancellationToken);
}

public interface IAudioRenderer
{
    Task<RenderResult> RenderMixAsync(MixSession session, MixPlan plan, string outputPath, IProgress<double>? progress, CancellationToken cancellationToken);
    Task<RenderResult> RenderMasterAsync(string stereoInputPath, MasteringPlan plan, string outputPath, IProgress<double>? progress, CancellationToken cancellationToken);
}

public sealed record RenderResult(string OutputPath, AudioAnalysisSnapshot Measurements, string RenderFingerprint);
