namespace FreedomMastering.Domain.Sessions;

public enum StemRole { Unknown, Drums, Bass, LeadVocal, BackingVocal, Guitar, Keys, Strings, Percussion, Effects, Other }

public sealed record StemTrack(
    Guid Id,
    string DisplayName,
    string SourcePath,
    StemRole Role,
    ChannelMixSettings MixSettings,
    bool IsMuted = false,
    bool IsSolo = false);
