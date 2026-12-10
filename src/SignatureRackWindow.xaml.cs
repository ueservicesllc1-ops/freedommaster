using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using FreedomMastering.Audio;
using FreedomMastering.Audio.Plugins;

namespace FreedomMastering.App;

/// <summary>
/// Live 0 ms vintage hardware window for Freedom Vintage Series (VX-Pro, B-Fat, DRM-Slam, GT-Tone).
/// Every knob turn and mode switch updates the stem's RealtimeChannelStrip immediately while audio plays!
/// </summary>
public partial class SignatureRackWindow : Window
{
    private static readonly (SignatureStripKind Kind, string Title)[] Units =
    [
        (SignatureStripKind.VoxPro, "Freedom VX-Pro (Vocals)"),
        (SignatureStripKind.BassFat, "Freedom B-Fat (Bass)"),
        (SignatureStripKind.DrumSlam, "Freedom DRM-Slam (Drums)"),
        (SignatureStripKind.GuitarTone, "Freedom GT-Tone (Guitar / Keys)"),
    ];

    private readonly StemChannel _channel;
    private readonly DispatcherTimer _meterTimer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private string _activeMode = "CONTOUR 1";
    private bool _loading = true;

    public SignatureRackWindow(string stemName, string role, StemChannel channel)
    {
        InitializeComponent();
        _channel = channel;
        StemTitle.Text = $"— {stemName} ({role})";
        KindBox.ItemsSource = Units.Select(u => u.Title).ToList();

        var initial = channel.UseRealtimeStrip
            ? channel.RealtimeStrip.Current
            : VintageStripParams.DefaultFor(SignatureStripSettings.KindForRole(role));

        var idx = Array.FindIndex(Units, u => u.Kind == initial.Kind);
        KindBox.SelectedIndex = idx >= 0 ? idx : 3;
        LoadParamsIntoUi(initial);
        _loading = false;

        foreach (var k in new[] { KnobSens, Knob1, Knob2, Knob3, KnobOut, KnobFx1, KnobFx2, KnobFx3, KnobFx4, KnobFx5 })
            k.ValueChanged += _ => PushLive();

        PushLive();

        _meterTimer.Tick += (_, _) =>
        {
            var pk = _channel.Peak;
            var db = pk <= 1e-5f ? -60 : 20 * Math.Log10(pk);
            LiveMeter.UpdateLevel(db, pk > 1e-4f);
        };
        _meterTimer.Start();
        Closed += (_, _) => _meterTimer.Stop();
    }

    private SignatureStripKind SelectedKind
        => KindBox.SelectedIndex >= 0 ? Units[KindBox.SelectedIndex].Kind : SignatureStripKind.GuitarTone;

    private void Kind_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        _loading = true;
        LoadParamsIntoUi(VintageStripParams.DefaultFor(SelectedKind));
        _loading = false;
        PushLive();
    }

    private void LoadParamsIntoUi(VintageStripParams p)
    {
        _activeMode = p.Mode;
        BypassBtn.IsChecked = p.Bypass;
        KnobSens.Value = p.SensitivityDb;
        KnobOut.Value = p.OutputDb;

        ConfigureUnitLayout(p.Kind, p.Mode);

        Knob1.Value = p.Knob1;
        Knob2.Value = p.Knob2;
        Knob3.Value = p.Knob3;
        KnobFx1.Value = p.Knob4;
        KnobFx2.Value = p.DelayMs;
        KnobFx3.Value = p.DelayMix * 100.0;
        KnobFx4.Value = p.Decay * 100.0;
        KnobFx5.Value = p.VrbTone * 100.0;
    }

    private void ConfigureUnitLayout(SignatureStripKind kind, string mode)
    {
        string[] modes = kind switch
        {
            SignatureStripKind.VoxPro => ["CONTOUR 1", "CONTOUR 2", "CONTOUR 3"],
            SignatureStripKind.BassFat => ["DI", "SYNTH"],
            SignatureStripKind.DrumSlam => ["KICK", "SNARE", "HI-HAT", "TOMS", "OVERHEADS", "ROOM"],
            _ => ["CLEAN", "CHORUS", "HEAVY", "THICK", "FLANGE"],
        };

        ModeGrid.Children.Clear();
        var activeBrush = (Brush)Application.Current.Resources["AccentBrush"];
        var darkText = new SolidColorBrush(Color.FromRgb(0x12, 0x0E, 0x06));
        var lightText = new SolidColorBrush(Color.FromRgb(0xEC, 0xEF, 0xF4));
        foreach (var m in modes)
        {
            var isSel = string.Equals(m, mode, StringComparison.OrdinalIgnoreCase);
            var rb = new RadioButton
            {
                Content = m,
                Uid = m,
                GroupName = "vmode",
                IsChecked = isSel,
                Style = (Style)Application.Current.Resources["SmallToggle"],
                Tag = activeBrush,
                Foreground = isSel ? darkText : lightText,
                Padding = new Thickness(6, 5, 6, 5),
                Margin = new Thickness(3, 0, 3, 0),
            };
            rb.Click += ModeBtn_Click;
            ModeGrid.Children.Add(rb);
        }

        // Exact knob labels & ranges per vintage unit!
        switch (kind)
        {
            case SignatureStripKind.VoxPro:
                Knob1.Label = "BASS"; Knob1.Minimum = -6; Knob1.Maximum = 6;
                Knob2.Label = mode == "CONTOUR 3" ? "AIR" : "COMPRESS"; Knob2.Minimum = 0; Knob2.Maximum = 100;
                Knob3.Label = "TREBLE"; Knob3.Minimum = -6; Knob3.Maximum = 6;
                KnobFx1.Label = "FX"; KnobFx1.Visibility = Visibility.Visible;
                KnobFx2.Label = "DLY"; KnobFx2.Visibility = Visibility.Visible;
                KnobFx3.Label = "DLY MIX"; KnobFx3.Visibility = Visibility.Visible;
                KnobFx4.Label = "DECAY"; KnobFx4.Visibility = Visibility.Visible;
                KnobFx5.Label = "VRB TONE"; KnobFx5.Visibility = Visibility.Visible;
                ModeHint.Text = mode switch
                {
                    "CONTOUR 2" => "CONTOUR 2 — Cámara amplia para baladas y voces con espacio.",
                    "CONTOUR 3" => "CONTOUR 3 — Voz al frente (Pop/Rap); la perilla COMPRESS cambia a AIR.",
                    _ => "CONTOUR 1 — Estudio íntimo con compresión vocal y delay/reverb equilibrado.",
                };
                break;

            case SignatureStripKind.BassFat:
                Knob1.Label = "BASS"; Knob1.Minimum = -6; Knob1.Maximum = 6;
                Knob2.Label = "TREBLE"; Knob2.Minimum = -6; Knob2.Maximum = 6;
                Knob3.Label = "FX TONE"; Knob3.Minimum = 0; Knob3.Maximum = 100;
                KnobFx1.Label = "FX LEVEL"; KnobFx1.Visibility = Visibility.Visible;
                KnobFx2.Visibility = KnobFx3.Visibility = KnobFx4.Visibility = KnobFx5.Visibility = Visibility.Collapsed;
                ModeHint.Text = mode == "SYNTH"
                    ? "SYNTH — Engorda con armónicos estéreo y buzz estilo sintetizador clásico."
                    : "DI — Redondez, peso de sub-bajo y definición para bajo eléctrico o acústico.";
                break;

            case SignatureStripKind.DrumSlam:
                Knob1.Label = "THUMP"; Knob1.Minimum = -6; Knob1.Maximum = 6;
                Knob2.Label = "SNAP"; Knob2.Minimum = 0; Knob2.Maximum = 100;
                Knob3.Label = "TREBLE"; Knob3.Minimum = -6; Knob3.Maximum = 6;
                KnobFx1.Visibility = KnobFx2.Visibility = KnobFx3.Visibility = KnobFx4.Visibility = KnobFx5.Visibility = Visibility.Collapsed;
                ModeHint.Text = $"{mode} — Curva de peso (THUMP), transitorios (SNAP) y brillo afinada para {mode}.";
                break;

            default: // GuitarTone
                Knob1.Label = "PRESENCE"; Knob1.Minimum = -6; Knob1.Maximum = 6;
                Knob2.Label = "TAME"; Knob2.Minimum = 0; Knob2.Maximum = 100;
                Knob3.Label = "FX MIX"; Knob3.Minimum = 0; Knob3.Maximum = 100;
                KnobFx1.Label = "DEPTH"; KnobFx1.Visibility = mode is "CHORUS" or "FLANGE" ? Visibility.Visible : Visibility.Collapsed;
                KnobFx2.Visibility = KnobFx3.Visibility = KnobFx4.Visibility = KnobFx5.Visibility = Visibility.Collapsed;
                ModeHint.Text = mode switch
                {
                    "CHORUS" => "CHORUS — Apertura estéreo modulada estilo chorus analógico clásico.",
                    "HEAVY" => "HEAVY — Drive saturado y medios al frente para guitarras potentes.",
                    "THICK" => "THICK — Cuerpo extra para guitarras rítmicas.",
                    "FLANGE" => "FLANGE — Modulación flanger suave para movimiento estéreo.",
                    _ => "CLEAN — Presencia clara y compresión suave (TAME) para limpios.",
                };
                break;
        }

        foreach (var k in new[] { Knob1, Knob2, Knob3, KnobFx1 }) k.InvalidateVisual();
    }

    private void ModeBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton rb || rb.Uid is not { Length: > 0 } m) return;
        _activeMode = m;
        ConfigureUnitLayout(SelectedKind, m);

        // Move all knobs physically to each mode's tailored studio preset (0 ms live!)
        _loading = true;
        switch (SelectedKind)
        {
            case SignatureStripKind.DrumSlam:
                var (ds, d1, d2, d3, do_) = m switch
                {
                    "SNARE" => (3.0, 2.0, 85.0, 3.5, 0.5),
                    "HI-HAT" => (1.0, -3.0, 30.0, 4.5, 0.0),
                    "TOMS" => (2.5, 3.5, 55.0, 1.0, 0.0),
                    "OVERHEADS" => (1.5, -1.0, 40.0, 3.0, 0.0),
                    "ROOM" => (4.5, 2.5, 90.0, 0.5, 0.0),
                    _ => (2.5, 4.5, 65.0, 1.5, 0.0), // KICK
                };
                KnobSens.Value = ds; Knob1.Value = d1; Knob2.Value = d2; Knob3.Value = d3; KnobOut.Value = do_;
                break;

            case SignatureStripKind.VoxPro:
                var (vs, v1, v2, v3, vo, fx, dly, dmix, dec, vtone) = m switch
                {
                    "CONTOUR 2" => (2.5, 1.2, 55.0, 2.5, 0.0, 38.0, 165.0, 35.0, 70.0, 65.0),
                    "CONTOUR 3" => (3.5, -1.0, 75.0, 3.0, 0.5, 15.0, 80.0, 20.0, 25.0, 75.0),
                    _ => (2.0, 0.5, 40.0, 2.0, 0.0, 22.0, 110.0, 25.0, 40.0, 55.0), // CONTOUR 1
                };
                KnobSens.Value = vs; Knob1.Value = v1; Knob2.Value = v2; Knob3.Value = v3; KnobOut.Value = vo;
                KnobFx1.Value = fx; KnobFx2.Value = dly; KnobFx3.Value = dmix; KnobFx4.Value = dec; KnobFx5.Value = vtone;
                break;

            case SignatureStripKind.BassFat:
                var (bs, b1, b2, b3, b4, bo) = m == "SYNTH"
                    ? (4.0, 4.0, 2.0, 65.0, 55.0, 0.0)
                    : (2.5, 3.5, 1.0, 40.0, 0.0, 0.0);
                KnobSens.Value = bs; Knob1.Value = b1; Knob2.Value = b2; Knob3.Value = b3; KnobFx1.Value = b4; KnobOut.Value = bo;
                break;

            default: // GuitarTone
                var (gs, g1, g2, g3, g4, go) = m switch
                {
                    "CHORUS" => (2.0, 2.0, 35.0, 55.0, 60.0, 0.0),
                    "HEAVY" => (6.0, 3.5, 65.0, 0.0, 20.0, -0.5),
                    "THICK" => (3.5, 1.5, 50.0, 0.0, 20.0, 0.0),
                    "FLANGE" => (2.5, 2.0, 40.0, 50.0, 70.0, 0.0),
                    _ => (1.5, 2.5, 30.0, 0.0, 20.0, 0.0), // CLEAN
                };
                KnobSens.Value = gs; Knob1.Value = g1; Knob2.Value = g2; Knob3.Value = g3; KnobFx1.Value = g4; KnobOut.Value = go;
                break;
        }
        _loading = false;
        PushLive();
    }

    private void UiChanged(object sender, RoutedEventArgs e) => PushLive();

    private void PushLive()
    {
        if (_loading || BypassBtn is null) return;
        var bypass = BypassBtn.IsChecked == true;
        BypassBtn.Content = bypass ? "BYPASS" : "ON";

        SensLed.Fill = bypass
            ? Brushes.DimGray
            : KnobSens.Value > 7.0
                ? new SolidColorBrush(Color.FromRgb(0xE0, 0x3E, 0x36))
                : KnobSens.Value > 3.0
                    ? new SolidColorBrush(Color.FromRgb(0xF0, 0xB8, 0x2E))
                    : new SolidColorBrush(Color.FromRgb(0x4C, 0xD9, 0x64));

        var p = new VintageStripParams(
            Kind: SelectedKind,
            Mode: _activeMode,
            Bypass: bypass,
            SensitivityDb: KnobSens.Value,
            Knob1: Knob1.Value,
            Knob2: Knob2.Value,
            Knob3: Knob3.Value,
            Knob4: KnobFx1.Value,
            OutputDb: KnobOut.Value,
            DelayMs: KnobFx2.Value,
            DelayMix: KnobFx3.Value / 100.0,
            Decay: KnobFx4.Value / 100.0,
            VrbTone: KnobFx5.Value / 100.0);

        _channel.RealtimeStrip.Update(p);
        _channel.UseRealtimeStrip = !bypass;
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
