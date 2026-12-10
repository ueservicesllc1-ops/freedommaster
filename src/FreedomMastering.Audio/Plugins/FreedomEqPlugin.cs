using FreedomMastering.Audio.Dsp;

namespace FreedomMastering.Audio.Plugins;

/// <summary>
/// Studio 5-band Parametric + Mid/Side EQ (Waves Q/F6 style):
/// HPF -> Low Shelf -> Mid Bell -> High-Mid Bell -> High Shelf -> optional Mid/Side polish.
/// </summary>
public sealed class FreedomEqPlugin : IAudioPlugin
{
    public string Name => "Freedom EQ-5";
    public bool Bypass { get; set; }

    public double HighPassHz { get; set; } = 0;
    public double LowShelfHz { get; set; } = 90;
    public double LowShelfDb { get; set; } = 0;
    public double LowMidHz { get; set; } = 280;
    public double LowMidQ { get; set; } = 1.1;
    public double LowMidDb { get; set; } = 0;
    public double PresenceHz { get; set; } = 3200;
    public double PresenceQ { get; set; } = 1.0;
    public double PresenceDb { get; set; } = 0;
    public double HighShelfHz { get; set; } = 9000;
    public double HighShelfDb { get; set; } = 0;

    // Optional Mid/Side bands
    public double MidCutHz { get; set; } = 280;
    public double MidCutDb { get; set; } = 0;
    public double SideAirHz { get; set; } = 11000;
    public double SideAirDb { get; set; } = 0;

    public void Reset() { }

    public string DescribeSettings()
    {
        var p = new List<string>();
        if (HighPassHz >= 20) p.Add($"HPF {HighPassHz:0} Hz");
        if (Math.Abs(LowShelfDb) >= 0.2) p.Add($"Low {LowShelfHz:0} Hz {LowShelfDb:+0.0;-0.0} dB");
        if (Math.Abs(LowMidDb) >= 0.2) p.Add($"LowMid {LowMidHz:0} Hz {LowMidDb:+0.0;-0.0} dB");
        if (Math.Abs(PresenceDb) >= 0.2) p.Add($"Pres {PresenceHz:0} Hz {PresenceDb:+0.0;-0.0} dB");
        if (Math.Abs(HighShelfDb) >= 0.2) p.Add($"High {HighShelfHz:0} Hz {HighShelfDb:+0.0;-0.0} dB");
        if (Math.Abs(MidCutDb) >= 0.2) p.Add($"M/S Mid {MidCutHz:0} Hz {MidCutDb:+0.0;-0.0} dB");
        if (Math.Abs(SideAirDb) >= 0.2) p.Add($"M/S Side {SideAirHz:0} Hz {SideAirDb:+0.0;-0.0} dB");
        return p.Count == 0 ? "Flat (no moves needed)" : string.Join(", ", p);
    }

    public void ProcessInPlace(float[] stereo, CancellationToken ct = default)
    {
        if (Bypass || stereo.Length == 0) return;
        const double sr = MixerEngine.SampleRate;
        var frames = stereo.Length / 2;

        var hpfL = HighPassHz >= 18 ? BiquadFilter.HighPass(sr, HighPassHz) : null;
        var hpfR = HighPassHz >= 18 ? BiquadFilter.HighPass(sr, HighPassHz) : null;
        var lowL = Math.Abs(LowShelfDb) >= 0.1 ? BiquadFilter.LowShelf(sr, LowShelfHz, LowShelfDb) : null;
        var lowR = Math.Abs(LowShelfDb) >= 0.1 ? BiquadFilter.LowShelf(sr, LowShelfHz, LowShelfDb) : null;
        var lmL = Math.Abs(LowMidDb) >= 0.1 ? BiquadFilter.Peaking(sr, LowMidHz, LowMidQ, LowMidDb) : null;
        var lmR = Math.Abs(LowMidDb) >= 0.1 ? BiquadFilter.Peaking(sr, LowMidHz, LowMidQ, LowMidDb) : null;
        var prL = Math.Abs(PresenceDb) >= 0.1 ? BiquadFilter.Peaking(sr, PresenceHz, PresenceQ, PresenceDb) : null;
        var prR = Math.Abs(PresenceDb) >= 0.1 ? BiquadFilter.Peaking(sr, PresenceHz, PresenceQ, PresenceDb) : null;
        var hiL = Math.Abs(HighShelfDb) >= 0.1 ? BiquadFilter.HighShelf(sr, HighShelfHz, HighShelfDb) : null;
        var hiR = Math.Abs(HighShelfDb) >= 0.1 ? BiquadFilter.HighShelf(sr, HighShelfHz, HighShelfDb) : null;

        var useMs = Math.Abs(MidCutDb) >= 0.1 || Math.Abs(SideAirDb) >= 0.1;
        var midF = Math.Abs(MidCutDb) >= 0.1 ? BiquadFilter.Peaking(sr, MidCutHz, 1.1, MidCutDb) : null;
        var sideF = Math.Abs(SideAirDb) >= 0.1 ? BiquadFilter.HighShelf(sr, SideAirHz, SideAirDb) : null;

        for (var i = 0; i < frames; i++)
        {
            if ((i & 0x7FFF) == 0) ct.ThrowIfCancellationRequested();
            double l = stereo[i * 2], r = stereo[i * 2 + 1];

            if (hpfL is not null) { l = hpfL.Process(l); r = hpfR!.Process(r); }
            if (lowL is not null) { l = lowL.Process(l); r = lowR!.Process(r); }
            if (lmL is not null) { l = lmL.Process(l); r = lmR!.Process(r); }
            if (prL is not null) { l = prL.Process(l); r = prR!.Process(r); }
            if (hiL is not null) { l = hiL.Process(l); r = hiR!.Process(r); }

            if (useMs)
            {
                var m = (l + r) * 0.5;
                var s = (l - r) * 0.5;
                if (midF is not null) m = midF.Process(m);
                if (sideF is not null) s = sideF.Process(s);
                l = m + s; r = m - s;
            }

            stereo[i * 2] = (float)l;
            stereo[i * 2 + 1] = (float)r;
        }
    }
}
