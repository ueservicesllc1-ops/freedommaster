using System.IO;
using System.Windows.Media;

namespace FreedomMastering.App.ViewModels;

public sealed class StemViewModel : ObservableObject
{
    private string _role;
    private string _kind = "Normal";
    private double _gainDb;
    private double _pan;
    private double _width = 100;
    private bool _isMuted;
    private bool _isSolo;

    public StemViewModel(string path, string role)
    {
        Path = path;
        _role = role;
    }

    public string Path { get; }

    /// <summary>Decoded audio bound to this strip (set after loading).</summary>
    public FreedomMastering.Audio.StemChannel? Channel { get; set; }

    private double _level;
    /// <summary>Meter 0..1 (display scale), updated by the UI timer.</summary>
    public double Level { get => _level; set => Set(ref _level, value); }

    /// <summary>Pushes fader/pan/width/mute/solo to the audio engine.</summary>
    public void Apply()
    {
        var c = Channel;
        if (c is null) return;
        c.GainDb = (float)_gainDb;
        c.Pan = (float)(_pan / 100.0);
        c.Width = (float)(_width / 100.0);
        c.Muted = _isMuted;
        c.Solo = _isSolo;
    }
    public string FileName => System.IO.Path.GetFileNameWithoutExtension(Path);

    public string Details
    {
        get
        {
            var info = new FileInfo(Path);
            return $"{info.Length / 1048576d:0.0} MB · {info.Extension.TrimStart('.').ToUpperInvariant()}";
        }
    }

    public string Role
    {
        get => _role;
        set
        {
            if (Set(ref _role, value))
            {
                Raise(nameof(AccentBrush));
                Raise(nameof(FxLabel));
            }
        }
    }

    public string FxLabel
    {
        get
        {
            var s = Channel?.SignatureStrip;
            if (s is null) return $"FX · {FreedomMastering.Audio.Plugins.SignatureStripSettings.KindForRole(Role) switch { FreedomMastering.Audio.Plugins.SignatureStripKind.VoxPro => "VoxPro", FreedomMastering.Audio.Plugins.SignatureStripKind.BassFat => "BassFat", FreedomMastering.Audio.Plugins.SignatureStripKind.DrumSlam => "DrumSlam", FreedomMastering.Audio.Plugins.SignatureStripKind.GuitarTone => "GuitarTone", _ => "Polish" }}";
            return s.Bypass ? $"FX · {s.ShortTag} (OFF)" : $"FX · {s.ShortTag}";
        }
    }

    public void RefreshFxLabel() => Raise(nameof(FxLabel));

    public string Kind { get => _kind; set => Set(ref _kind, value); }

    /// <summary>Fader in dB (-24..+12).</summary>
    public double GainDb
    {
        get => _gainDb;
        set { if (Set(ref _gainDb, Math.Round(value, 1))) Raise(nameof(GainText)); }
    }

    public string GainText => $"{(_gainDb >= 0 ? "+" : "")}{_gainDb:0.0} dB";

    /// <summary>Pan -100 (L) .. +100 (R).</summary>
    public double Pan
    {
        get => _pan;
        set { if (Set(ref _pan, Math.Round(value))) Raise(nameof(PanText)); }
    }

    public string PanText => _pan == 0 ? "C" : _pan < 0 ? $"L{-_pan:0}" : $"R{_pan:0}";

    /// <summary>Stereo width 0..200 %.</summary>
    public double Width
    {
        get => _width;
        set { if (Set(ref _width, Math.Round(value))) Raise(nameof(WidthText)); }
    }

    public string WidthText => $"{_width:0}%";

    public bool IsMuted { get => _isMuted; set => Set(ref _isMuted, value); }
    public bool IsSolo { get => _isSolo; set => Set(ref _isSolo, value); }

    public Brush AccentBrush => new SolidColorBrush(RoleColors.For(Role));
}

public static class RoleColors
{
    public static readonly string[] Roles =
        ["Drums", "Bass", "Vocals", "Synth", "Guitar", "Keys", "Strings", "FX", "Other"];

    public static Color For(string role) => role switch
    {
        "Drums" => Color.FromRgb(0xE0, 0x4F, 0x4F),
        "Bass" => Color.FromRgb(0x8E, 0x5B, 0xD6),
        "Vocals" => Color.FromRgb(0xE6, 0xA3, 0x3A),
        "Synth" => Color.FromRgb(0x1F, 0xBF, 0xB0),
        "Guitar" => Color.FromRgb(0x5B, 0x9B, 0xE0),
        "Keys" => Color.FromRgb(0x7F, 0xC8, 0x5A),
        "Strings" => Color.FromRgb(0xC8, 0x8A, 0x5A),
        "FX" => Color.FromRgb(0xE0, 0x4F, 0xA6),
        _ => Color.FromRgb(0x8A, 0x90, 0x96),
    };

    /// <summary>Placeholder until audio fingerprinting arrives (phase 5): uses the file name.</summary>
    public static string Guess(string fileName)
    {
        var t = System.IO.Path.GetFileNameWithoutExtension(fileName).ToLowerInvariant();
        if (t.Contains("drum") || t.Contains("perc") || t.Contains("kick") || t.Contains("snare") || t.Contains("bater")) return "Drums";
        if (t.Contains("bass") || t.Contains("bajo") || t.Contains("808")) return "Bass";
        if (t.Contains("vocal") || t.Contains("vox") || t.Contains("voz") || t.Contains("lead")) return "Vocals";
        if (t.Contains("synth") || t.Contains("pad") || t.Contains("arp")) return "Synth";
        if (t.Contains("guitar") || t.Contains("guitarra") || t.Contains("gtr")) return "Guitar";
        if (t.Contains("piano") || t.Contains("keys") || t.Contains("teclado")) return "Keys";
        if (t.Contains("string") || t.Contains("violin") || t.Contains("cuerda")) return "Strings";
        if (t.Contains("fx") || t.Contains("sfx") || t.Contains("riser") || t.Contains("efecto")) return "FX";
        return "Other";
    }
}
