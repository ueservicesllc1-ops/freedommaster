using FreedomMastering.Audio.Plugins;
using NAudio.Wave;

namespace FreedomMastering.Audio;

public enum MonitorSource { Original, Mix, Master }

/// <summary>
/// Real-time summing mixer with instant live faders/pan/width/mute/solo, live per-track meters,
/// stereo L/R peaks, live phase/correlation ring buffer, and lockstep A/M/B monitoring.
/// </summary>
public sealed class MixerEngine : ISampleProvider
{
    public const int SampleRate = 48000;

    private StemChannel[] _channels = [];
    private float[]? _mixBuffer;
    private float[]? _masterBuffer;
    private long _position; // frames
    private long _length;   // frames
    private long _loopStart;
    private long _loopEnd;

    public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(SampleRate, 2);
    public volatile bool Loop;

    public void SetLoopRegion(double startFraction, double endFraction)
    {
        var len = LengthFrames;
        var a = Math.Clamp((long)(Math.Min(startFraction, endFraction) * len), 0, len);
        var b = Math.Clamp((long)(Math.Max(startFraction, endFraction) * len), 0, len);
        Interlocked.Exchange(ref _loopStart, a);
        Interlocked.Exchange(ref _loopEnd, b > a + SampleRate / 4 ? b : 0);
    }

    public void ClearLoopRegion()
    {
        Interlocked.Exchange(ref _loopStart, 0);
        Interlocked.Exchange(ref _loopEnd, 0);
    }
    public volatile MonitorSource Source = MonitorSource.Original;
    public volatile float MonitorGain = 1f;

    /// <summary>Real-time Master Bus (0 ms response for EQ dragging, De-Esser, Multiband, Limiter, live faders).</summary>
    public RealtimeMasterBus MasterBus { get; } = new();

    // Master metering (linear), written by audio thread.
    public volatile float MasterPeakL, MasterPeakR, MasterRms, LiveCorrelation;

    public long LengthFrames => Interlocked.Read(ref _length);
    public double LengthSeconds => LengthFrames / (double)SampleRate;

    public double PositionSeconds
    {
        get => Interlocked.Read(ref _position) / (double)SampleRate;
        set => Interlocked.Exchange(ref _position, Math.Clamp((long)(value * SampleRate), 0, Math.Max(0, LengthFrames)));
    }

    public void SetChannels(IEnumerable<StemChannel> channels)
    {
        var arr = channels.ToArray();
        Interlocked.Exchange(ref _length, arr.Length == 0 ? 0 : arr.Max(c => c.Frames));
        Volatile.Write(ref _channels, arr);
    }

    public void SetMixBuffer(float[]? interleavedStereo) => Volatile.Write(ref _mixBuffer, interleavedStereo);
    public void SetMasterBuffer(float[]? interleavedStereo) => Volatile.Write(ref _masterBuffer, interleavedStereo);

    public int Read(Span<float> buffer)
    {
        var count = buffer.Length;
        var channels = Volatile.Read(ref _channels);
        var frames = count / 2;
        var length = Interlocked.Read(ref _length);
        var pos = Interlocked.Read(ref _position);
        var loopA = Interlocked.Read(ref _loopStart);
        var loopB = Interlocked.Read(ref _loopEnd);
        var hasAbLoop = Loop && loopB > loopA && loopB <= length;
        var endLimit = hasAbLoop ? loopB : length;

        if (length == 0) return 0;
        if (pos >= endLimit)
        {
            if (!Loop) return 0;
            pos = hasAbLoop ? loopA : 0;
        }

        var srcMode = Source;
        var useProcessedStems = srcMode != MonitorSource.Original;
        var applyMasterBus = srcMode == MonitorSource.Master;
        var monGain = MonitorGain;

        var produced = 0;
        buffer.Clear();
        while (produced < frames)
        {
            var n = (int)Math.Min(frames - produced, endLimit - pos);
            if (n <= 0) break;

            // Live summing in ALL modes (ORIG = raw stems, MIX/MASTER = post-FX stems + live faders/pan/width/S/M)!
            MixBlock(channels, buffer, produced * 2, pos, n, useProcessedStems);

            pos += n; produced += n;
            if (pos >= endLimit)
            {
                if (Loop) pos = hasAbLoop ? loopA : 0; else break;
            }
        }
        Interlocked.Exchange(ref _position, pos);

        // Run Real-time Master Bus directly on the audio stream in B · MASTER mode (0 ms latency like Studio One!)
        if (applyMasterBus && produced > 0)
            MasterBus.ProcessBlock(buffer, produced);

        if (monGain != 1f)
        {
            for (var i = 0; i < produced * 2; i++) buffer[i] *= monGain;
        }

        // Master L/R peaks, RMS & live stereo correlation.
        float pl = 0, pr = 0;
        double sum = 0, sumL = 0, sumR = 0, sumLR = 0;
        for (var i = 0; i < produced; i++)
        {
            var l = buffer[i * 2]; var r = buffer[i * 2 + 1];
            var al = Math.Abs(l); var ar = Math.Abs(r);
            if (al > pl) pl = al; if (ar > pr) pr = ar;
            sum += (l * l + r * r) * 0.5;
            sumL += l * l; sumR += r * r; sumLR += l * r;
        }
        MasterPeakL = pl; MasterPeakR = pr;
        MasterRms = produced > 0 ? (float)Math.Sqrt(sum / produced) : 0f;
        LiveCorrelation = sumL > 1e-9 && sumR > 1e-9 ? (float)(sumLR / Math.Sqrt(sumL * sumR)) : 0f;

        UpdateMeters(buffer.Slice(0, produced * 2));
        return produced * 2;
    }

    internal static void ComputeGains(StemChannel c, bool anySolo, out float gl, out float gr)
    {
        var audible = !c.Muted && (!anySolo || c.Solo);
        var gain = audible ? (float)Math.Pow(10.0, c.GainDb / 20.0) : 0f;
        var angle = (c.Pan + 1f) * MathF.PI / 4f;
        gl = gain * MathF.Cos(angle) * 1.41421356f;
        gr = gain * MathF.Sin(angle) * 1.41421356f;
    }

    // ---- live metering (audio thread writes, UI reads) ----
    public LoudnessMeter LiveMeter { get; } = new(keepHistory: false);
    private readonly float[] _ringMono = new float[Spectrum.FftSize];
    private readonly float[] _ringStereo = new float[512 * 2];
    private int _ringWrite, _stereoWrite;

    public void CopyRecentMono(float[] dst)
    {
        var w = Volatile.Read(ref _ringWrite);
        for (var i = 0; i < dst.Length && i < _ringMono.Length; i++) dst[i] = _ringMono[(w + i) % _ringMono.Length];
    }

    public void CopyRecentStereo(float[] dstInterleaved)
    {
        var w = Volatile.Read(ref _stereoWrite);
        var len = _ringStereo.Length;
        for (var i = 0; i < dstInterleaved.Length && i < len; i++) dstInterleaved[i] = _ringStereo[(w + i) % len];
    }

    private void UpdateMeters(ReadOnlySpan<float> block)
    {
        LiveMeter.Process(block);
        var w = _ringWrite;
        var sw = _stereoWrite;
        for (var i = 0; i + 1 < block.Length; i += 2)
        {
            var l = block[i]; var r = block[i + 1];
            _ringMono[w] = (l + r) * 0.5f;
            if (++w >= _ringMono.Length) w = 0;
            _ringStereo[sw] = l;
            _ringStereo[sw + 1] = r;
            sw += 2;
            if (sw >= _ringStereo.Length) sw = 0;
        }
        Volatile.Write(ref _ringWrite, w);
        Volatile.Write(ref _stereoWrite, sw);
    }

    private static void UpdateTrackMetersOnly(StemChannel[] channels, long srcFrame, int frames)
    {
        foreach (var c in channels)
        {
            var src = c.ProcessedSamples ?? c.Samples;
            var srcFrames = src.Length / 2;
            long avail = Math.Max(0, Math.Min(frames, srcFrames - srcFrame));
            float peak = 0;
            for (var i = 0; i < avail; i += 4)
            {
                var si = (int)((srcFrame + i) * 2);
                var a = Math.Max(Math.Abs(src[si]), Math.Abs(src[si + 1]));
                if (a > peak) peak = a;
            }
            if (peak > c.Peak || avail == 0) c.Peak = peak;
        }
    }

    private static void MixProcessedBlock(StemChannel[] channels, Span<float> dst, int dstOffset, long srcFrame, int frames)
    {
        var anySolo = false;
        foreach (var c in channels) if (c.Solo) { anySolo = true; break; }

        foreach (var c in channels)
        {
            var audible = !c.Muted && (!anySolo || c.Solo);
            if (!audible) { c.Peak = 0; continue; }
            var src = c.ProcessedSamples ?? c.Samples;
            var srcFrames = src.Length / 2;
            long avail = Math.Max(0, Math.Min(frames, srcFrames - srcFrame));
            float peak = 0;
            for (var i = 0; i < avail; i++)
            {
                var si = (int)((srcFrame + i) * 2);
                var l = src[si]; var r = src[si + 1];
                var di = dstOffset + i * 2;
                dst[di] += l; dst[di + 1] += r;
                var a = Math.Max(Math.Abs(l), Math.Abs(r));
                if (a > peak) peak = a;
            }
            if (peak > c.Peak || avail == 0) c.Peak = peak;
        }
    }

    private static void MixBlock(StemChannel[] channels, Span<float> dst, int dstOffset, long srcFrame, int frames, bool useProcessed)
    {
        var anySolo = false;
        foreach (var c in channels) if (c.Solo) { anySolo = true; break; }

        foreach (var c in channels)
        {
            ComputeGains(c, anySolo, out var targetL, out var targetR);

            if (!c.GainInitialised) { c.CurGainL = targetL; c.CurGainR = targetR; c.GainInitialised = true; }
            var gl = c.CurGainL; var gr = c.CurGainR;
            var dl = (targetL - gl) / frames; var dr = (targetR - gr) / frames;

            var width = c.Width;
            var useRt = useProcessed && c.UseRealtimeStrip;
            var src = useRt ? c.Samples : ((useProcessed ? c.ProcessedSamples : null) ?? c.Samples);
            var srcFrames = src.Length / 2;
            long avail = Math.Max(0, Math.Min(frames, srcFrames - srcFrame));
            float peak = 0;

            for (var i = 0; i < avail; i++)
            {
                var si = (int)((srcFrame + i) * 2);
                var l = src[si]; var r = src[si + 1];
                if (useRt) c.RealtimeStrip.ProcessSample(ref l, ref r);
                if (width != 1f)
                {
                    var m = (l + r) * 0.5f; var s = (l - r) * 0.5f * width;
                    l = m + s; r = m - s;
                }
                gl += dl; gr += dr;
                l *= gl; r *= gr;
                var di = dstOffset + i * 2;
                dst[di] += l; dst[di + 1] += r;
                var a = Math.Max(Math.Abs(l), Math.Abs(r));
                if (a > peak) peak = a;
            }
            c.CurGainL = targetL; c.CurGainR = targetR;
            if (peak > c.Peak || avail == 0) c.Peak = peak;
        }
    }
}
