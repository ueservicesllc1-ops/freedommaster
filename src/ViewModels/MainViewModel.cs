using System.Collections.ObjectModel;
using FreedomMastering.Audio;

namespace FreedomMastering.App.ViewModels;

public sealed record LoudnessTarget(string Label, double Lufs)
{
    public override string ToString() => Label;
}

public sealed class MainViewModel : ObservableObject
{
    private string _direction = "";
    private string _profile = "Balanced";
    private LoudnessTarget _target;
    private string _status = "Listo. Agrega stems para comenzar.";
    private string _compareMode = "ORIG";
    private double _engineAmount = 100;
    private bool _loudnessMatch = false;
    private string _engineNotes = "Aún no hay decisiones del motor. Presiona AI MIX & MASTER cuando el motor esté conectado.";

    public MainViewModel()
    {
        _target = Targets[0];
    }

    public ObservableCollection<StemViewModel> Stems { get; } = new();

    public string[] Roles => RoleColors.Roles;
    public string[] Kinds { get; } = ["Normal", "Mono", "Stereo print"];

    public string[] Profiles { get; } =
        ["Balanced", "Acoustic", "Rock / Live", "Bass-Heavy", "Vocal-Forward", "Club", "Hip-Hop"];

    public LoudnessTarget[] Targets { get; } =
    [
        new("Streaming −14 LUFS (Máx. calidad)", -14),
        new("Commercial −11 LUFS (Potente)", -11),
        new("Apple Music −16 LUFS", -16),
        new("Club / DJ −9 LUFS", -9),
        new("CD / Loud −8 LUFS", -8),
        new("EBU R 128 −23 LUFS (TV)", -23),
        new("ATSC A/85 −24 LUFS (TV)", -24),
    ];

    public string Direction { get => _direction; set => Set(ref _direction, value); }
    public string Profile { get => _profile; set => Set(ref _profile, value); }

    public LoudnessTarget Target
    {
        get => _target;
        set { if (Set(ref _target, value)) Raise(nameof(TargetText)); }
    }

    public string TargetText => $"{_target.Lufs:0.0}";

    public string Status { get => _status; set => Set(ref _status, value); }
    public string CompareMode { get => _compareMode; set => Set(ref _compareMode, value); }
    public double EngineAmount { get => _engineAmount; set { if (Set(ref _engineAmount, Math.Round(value))) Raise(nameof(EngineAmountText)); } }
    public string EngineAmountText => $"{_engineAmount:0}%";
    public bool LoudnessMatch { get => _loudnessMatch; set => Set(ref _loudnessMatch, value); }
    public string EngineNotes { get => _engineNotes; set => Set(ref _engineNotes, value); }

    private string _integratedLufs = "—";
    private string _truePeak = "true peak — dBTP";
    private string _liveLoudness = "M — · S —";
    private string _mixDetails = "Crest — · LRA — · Corr —";

    // Measurements populated by the Phase 3 analysis engine.
    public string IntegratedLufs { get => _integratedLufs; set => Set(ref _integratedLufs, value); }
    public string TruePeak { get => _truePeak; set => Set(ref _truePeak, value); }
    public string LiveLoudness { get => _liveLoudness; set => Set(ref _liveLoudness, value); }
    public string MixDetails { get => _mixDetails; set => Set(ref _mixDetails, value); }

    public void SetMeasurements(Measurements m)
    {
        if (m.DurationSeconds <= 0 || double.IsNegativeInfinity(m.IntegratedLufs))
        {
            IntegratedLufs = "—";
            TruePeak = "true peak — dBTP";
            MixDetails = "Crest — · LRA — · Corr —";
            return;
        }
        IntegratedLufs = $"{m.IntegratedLufs:0.0}";
        TruePeak = $"true peak {m.TruePeakDbtp:0.00} dBTP";
        MixDetails = $"Crest {m.CrestFactorDb:0.0} dB · LRA {m.LoudnessRangeLu:0.0} LU · Corr {m.StereoCorrelation:+0.00;-0.00;0.00}";
    }

    public void SetLiveLoudness(float momentary, float shortTerm)
    {
        var m = float.IsFinite(momentary) && momentary > -70 ? $"{momentary:0.0}" : "—";
        var s = float.IsFinite(shortTerm) && shortTerm > -70 ? $"{shortTerm:0.0}" : "—";
        LiveLoudness = $"M {m} · S {s} LUFS";
    }
}
