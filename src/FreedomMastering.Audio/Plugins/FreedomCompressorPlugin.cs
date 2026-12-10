namespace FreedomMastering.Audio.Plugins;

/// <summary>
/// Studio VCA/Bus Compressor (Waves SSL/RComp style): soft-knee RMS/peak hybrid detector,
/// stereo-linked gain reduction, makeup gain, and parallel Wet/Dry mix for NY punch.
/// </summary>
public sealed class FreedomCompressorPlugin : IAudioPlugin
{
    public string Name => "Freedom Bus Comp";
    public bool Bypass { get; set; }

    public double ThresholdDb { get; set; } = -18.0;
    public double Ratio { get; set; } = 2.0;
    public double KneeDb { get; set; } = 6.0;
    public double AttackMs { get; set; } = 20.0;
    public double ReleaseMs { get; set; } = 140.0;
    public double MakeupDb { get; set; } = 0.0;
    /// <summary>1.0 = 100% wet (normal), 0.15..0.35 = NY parallel compression.</summary>
    public double Mix { get; set; } = 1.0;

    public double LastMaxGrDb { get; private set; }

    public void Reset() => LastMaxGrDb = 0;

    public string DescribeSettings()
        => $"{Ratio:0.0}:1 @ {ThresholdDb:0.0} dBFS (att {AttackMs:0} ms, rel {ReleaseMs:0} ms, mix {Mix * 100:0}%, peak GR −{LastMaxGrDb:0.1} dB)";

    public void ProcessInPlace(float[] stereo, CancellationToken ct = default)
    {
        LastMaxGrDb = 0;
        if (Bypass || Ratio <= 1.01 || Mix <= 0.005 || stereo.Length == 0) return;

        const double sr = MixerEngine.SampleRate;
        var frames = stereo.Length / 2;
        var att = Math.Exp(-1.0 / (Math.Max(0.5, AttackMs) * 0.001 * sr));
        var rel = Math.Exp(-1.0 / (Math.Max(10.0, ReleaseMs) * 0.001 * sr));
        var makeup = Math.Pow(10.0, MakeupDb / 20.0);
        var halfKnee = KneeDb * 0.5;
        var wet = Math.Clamp(Mix, 0.0, 1.0);
        var dry = 1.0 - wet;

        double envDb = -90.0;
        double maxGr = 0;

        for (var i = 0; i < frames; i++)
        {
            if ((i & 0x7FFF) == 0) ct.ThrowIfCancellationRequested();
            double inL = stereo[i * 2], inR = stereo[i * 2 + 1];
            var det = Math.Max(Math.Abs(inL), Math.Abs(inR));
            var detDb = det <= 1e-9 ? -90.0 : 20.0 * Math.Log10(det);

            envDb = detDb > envDb
                ? att * envDb + (1.0 - att) * detDb
                : rel * envDb + (1.0 - rel) * detDb;

            double grDb = 0;
            var over = envDb - ThresholdDb;
            if (KneeDb > 0.1 && over > -halfKnee && over < halfKnee)
            {
                var x = over + halfKnee;
                grDb = (1.0 - 1.0 / Ratio) * x * x / (2.0 * KneeDb);
            }
            else if (over >= halfKnee)
            {
                grDb = over * (1.0 - 1.0 / Ratio);
            }

            if (grDb > maxGr) maxGr = grDb;
            var g = Math.Pow(10.0, -grDb / 20.0) * makeup;

            stereo[i * 2] = (float)(inL * dry + inL * g * wet);
            stereo[i * 2 + 1] = (float)(inR * dry + inR * g * wet);
        }

        LastMaxGrDb = maxGr;
    }
}
