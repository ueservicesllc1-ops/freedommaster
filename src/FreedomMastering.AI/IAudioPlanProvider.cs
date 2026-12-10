using FreedomMastering.Domain.Audio;
using FreedomMastering.Domain.Sessions;

namespace FreedomMastering.AI;

public interface IAudioPlanProvider
{
    Task<MixPlan> CreateMixPlanAsync(AudioAnalysisSnapshot analysis, string musicalDirection, CancellationToken cancellationToken);
    Task<MasteringPlan> CreateMasteringPlanAsync(AudioAnalysisSnapshot analysis, string musicalDirection, LoudnessProfile profile, CancellationToken cancellationToken);
}
