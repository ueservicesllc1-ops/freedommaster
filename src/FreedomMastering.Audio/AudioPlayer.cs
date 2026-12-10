using NAudio.Wave;

namespace FreedomMastering.Audio;

/// <summary>Wraps the mixer with a Windows output device.</summary>
public sealed class AudioPlayer : IDisposable
{
    private IWavePlayer? _out;

    public AudioPlayer() { Mixer = new MixerEngine(); }

    public MixerEngine Mixer { get; }
    public bool IsPlaying => _out?.PlaybackState == PlaybackState.Playing;
    public event EventHandler? Stopped;

    public void Play()
    {
        if (Mixer.LengthFrames == 0) return;
        if (_out is null)
        {
#pragma warning disable CS0618 // WasapiOut is battle-tested and verified with MixerEngine
            _out = new WasapiOut(NAudio.CoreAudioApi.AudioClientShareMode.Shared, 100);
#pragma warning restore CS0618
            _out.Init(Mixer);
            _out.PlaybackStopped += (_, _) => Stopped?.Invoke(this, EventArgs.Empty);
        }
        if (Mixer.PositionSeconds >= Mixer.LengthSeconds - 0.01) Mixer.PositionSeconds = 0;
        _out.Play();
    }

    public void Pause() => _out?.Pause();

    public void Stop()
    {
        _out?.Stop();
        Mixer.PositionSeconds = 0;
    }

    public void Dispose()
    {
        _out?.Dispose();
        _out = null;
    }
}
