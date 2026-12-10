namespace FreedomMastering.Domain.Sessions;

public sealed record MixBusSettings(
    double HeadroomDb = -6,
    bool EnableBusCompressor = false,
    double BusCompressorRatio = 1.2,
    double BusCompressorThresholdDb = -12,
    double StereoWidth = 1);
