using System.IO;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using FreedomMastering.AI;
using FreedomMastering.App.Services;
using FreedomMastering.App.ViewModels;
using FreedomMastering.Audio;
using FreedomMastering.Audio.Dsp;
using FreedomMastering.Audio.Mixing;
using FreedomMastering.Audio.Plugins;
using FreedomMastering.Audio.Tools;
using Microsoft.Win32;

namespace FreedomMastering.App;

public partial class MainWindow : Window
{
    private static readonly string[] AudioExtensions = [".wav", ".aif", ".aiff", ".flac", ".mp3", ".m4a"];
    private readonly MainViewModel _vm = new();
    private readonly AudioPlayer _player = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly DispatcherTimer _autosaveTimer = new() { Interval = TimeSpan.FromSeconds(15) };
    private readonly float[] _monoFft = new float[Spectrum.FftSize];
    private readonly float[] _stereoScopeBuf = new float[256 * 2];
    private readonly Complex[] _fftWork = new Complex[Spectrum.FftSize];
    private readonly double[] _fftPower = new double[Spectrum.FftSize / 2 + 1];
    private readonly double[] _specBands = new double[24];
    private CancellationTokenSource? _analysisCts;
    private CancellationTokenSource? _masterCts;
    private AutoMixResult? _lastMix;
    private MasterRenderResult? _lastMaster;
    private float[] _origPeaks = [];
    private float[] _mixPeaks = [];
    private float[] _masterPeaks = [];
    private ReferenceProfile? _reference;
    private ReferenceEqCurve? _refEqCurve;
    private Measurements _lastOrigMeasurements = Measurements.Empty;
    private MasterManualOverrides _masterOverrides = new();
    private bool _hasManualEq;
    private bool _initialized;
    private bool _restoringSession;
    private string _toneVoicing = "MASTER";
    private AiEngineConfig _aiConfig = new();
    private string? _currentSessionPath;
    private bool _applyingAiFaders;
    private readonly Stack<List<(string Path, string Role, double Gain, double Pan, double Width, bool Muted, bool Solo)>> _undoStack = new();
    private readonly Stack<List<(string Path, string Role, double Gain, double Pan, double Width, bool Muted, bool Solo)>> _redoStack = new();
    private List<(string Path, string Role, double Gain, double Pan, double Width, bool Muted, bool Solo)> _lastSnapshot = [];

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _vm;
        _vm.Stems.CollectionChanged += (_, _) =>
            EmptyHint.Visibility = _vm.Stems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        Waveform.SeekRequested += f => _player.Mixer.PositionSeconds = f * _player.Mixer.LengthSeconds;
        Waveform.LoopRegionChanged += (a, b) =>
        {
            if (a < 0 || b <= a)
            {
                _player.Mixer.ClearLoopRegion();
                _vm.Status = "Loop A-B borrado (loop en canción completa).";
            }
            else
            {
                _player.Mixer.SetLoopRegion(a, b);
                LoopCheck.IsChecked = true;
                _player.Mixer.Loop = true;
                var len = _player.Mixer.LengthSeconds;
                _vm.Status = $"Loop A-B activo: {Format(a * len)} → {Format(b * len)} (doble clic derecho para borrar).";
            }
        };
        _player.Stopped += (_, _) => Dispatcher.Invoke(UpdateTransportState);
        _timer.Tick += (_, _) => OnTick();
        _timer.Start();
        _autosaveTimer.Tick += (_, _) => AutoSaveSession();
        _autosaveTimer.Start();
        Closing += (_, _) => AutoSaveSession();
        Closed += (_, _) => { _timer.Stop(); _autosaveTimer.Stop(); _analysisCts?.Cancel(); _masterCts?.Cancel(); _player.Dispose(); };

        AllowDrop = true;
        Drop += OnDrop;

        InputBindings.Add(new KeyBinding(new RelayCommand(NewSession), Key.N, ModifierKeys.Control));
        InputBindings.Add(new KeyBinding(new RelayCommand(AutoLabel), Key.L, ModifierKeys.Control));
        InputBindings.Add(new KeyBinding(new RelayCommand(() => OpenSession_Click(this, new RoutedEventArgs())), Key.O, ModifierKeys.Control));
        InputBindings.Add(new KeyBinding(new RelayCommand(() => SaveSession_Click(this, new RoutedEventArgs())), Key.S, ModifierKeys.Control));
        InputBindings.Add(new KeyBinding(new RelayCommand(() => SaveSessionAs_Click(this, new RoutedEventArgs())), Key.S, ModifierKeys.Control | ModifierKeys.Shift));
        InputBindings.Add(new KeyBinding(new RelayCommand(() => AiSettings_Click(this, new RoutedEventArgs())), Key.OemComma, ModifierKeys.Control));
        InputBindings.Add(new KeyBinding(new RelayCommand(Undo), Key.Z, ModifierKeys.Control));
        InputBindings.Add(new KeyBinding(new RelayCommand(Redo), Key.Y, ModifierKeys.Control));
        InputBindings.Add(new KeyBinding(new RelayCommand(Close), Key.Q, ModifierKeys.Control));

        _aiConfig = AiSettingsStore.LoadConfig();
        UpdateEngineBadge();
        UpdateMasterPluginButtons();
        RefreshRecentSessionsMenu();

        foreach (var k in new[] { KnobSens, KnobOutput, KnobLows, KnobMids, KnobHighs, KnobCompress })
            k.ValueChanged += _ => OnMasterToneChanged();

        _vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(MainViewModel.Target))
            {
                // Live 0 ms target loudness shift in Master Bus
                PushRealtimeMasterParams();
                _vm.Status = $"Objetivo Master: {_vm.Target.Label} (activo en tiempo real).";
            }
        };
        PushRealtimeMasterParams();

        // Support double-clicking a .fmsession file in Windows Explorer, or auto-restore last session!
        Loaded += async (_, _) =>
        {
            var args = Environment.GetCommandLineArgs();
            if (args.Length > 1 && File.Exists(args[1]) && args[1].EndsWith(".fmsession", StringComparison.OrdinalIgnoreCase))
                OpenSessionFile(args[1]);
            else if (File.Exists(SessionFile.AutosavePath))
                OpenSessionFile(SessionFile.AutosavePath, isAutosave: true);

            // Silent background license refresh (works offline for 30 days)
            _ = await LicenseManager.SilentValidateAsync();
        };

        MasterEqView.EqChanged += () =>
        {
            _hasManualEq = true;
            SyncOverridesFromEqView();
            PushRealtimeMasterParams();
            if (_vm.CompareMode != "MASTER")
            {
                CmpMaster.IsChecked = true;
                _vm.CompareMode = "MASTER";
                ApplyCompareMonitoring();
            }
        };
        _initialized = true;
    }

    private MasterToneState CurrentToneState() => new(
        Enabled: ToneBypassBtn.IsChecked != true,
        Voicing: _toneVoicing,
        SensitivityDb: KnobSens.Value,
        LowsDb: KnobLows.Value,
        MidsDb: KnobMids.Value,
        HighsDb: KnobHighs.Value,
        Compress: KnobCompress.Value / 100.0,
        OutputDb: KnobOutput.Value);

    private void PushRealtimeMasterParams()
    {
        if (KnobSens is null || KnobCompress is null || ToneBypassBtn is null) return;
        // Live makeup adapts immediately when the user changes TARGET (e.g. -14 -> -11 -> -9 LUFS)
        var baseOrigLufs = double.IsFinite(_lastOrigMeasurements.IntegratedLufs) ? _lastOrigMeasurements.IntegratedLufs : -16.0;
        var makeup = _lastMaster is not null
            ? _lastMaster.AppliedMakeupDb + (_vm.Target.Lufs - _lastMaster.Params.TargetLufs)
            : Math.Clamp(_vm.Target.Lufs - baseOrigLufs, -12.0, 12.0);
        var width = _lastMaster?.Params.StereoWidth ?? 1.0;
        var midCut = _lastMaster?.Params.MidMudCutDb ?? 0.0;
        var sideAir = _lastMaster?.Params.SideAirDb ?? 0.0;
        var tone = CurrentToneState();
        var effectiveCeiling = _masterOverrides.CustomCeilingDbtp ?? (_vm.Target.Lufs >= -10.0 ? -0.3 : -1.0);
        var ov = _masterOverrides with { CustomCeilingDbtp = effectiveCeiling };

        _player.Mixer.MasterBus.UpdateParams(
            ov, makeup, width, midCut, sideAir,
            toneSensDb: tone.SensitivityDb,
            toneLowsDb: tone.LowsDb,
            toneMidsDb: tone.MidsDb,
            toneHighsDb: tone.HighsDb,
            toneCompress: tone.Compress,
            toneOutDb: tone.OutputDb,
            voicing: tone.Voicing,
            enableTone: tone.Enabled,
            refCurve: _refEqCurve,
            refAmount: 0.75);

        ToneBypassBtn.Content = tone.Enabled ? "ON" : "OFF";
        ToneLed.Fill = !tone.Enabled
            ? System.Windows.Media.Brushes.DimGray
            : KnobSens.Value > 7.0
                ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xE0, 0x3E, 0x36))
                : KnobSens.Value > 3.0
                    ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xF0, 0xB8, 0x2E))
                    : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x4C, 0xD9, 0x64));
    }

    private void OnMasterToneChanged()
    {
        if (!_initialized || _restoringSession) return;
        // Manually turning any Master Tone knob or selecting a voicing turns Master Tone ON automatically.
        if (ToneBypassBtn.IsChecked == true)
            ToneBypassBtn.IsChecked = false;
        PushRealtimeMasterParams();
        if (_vm.Stems.Count > 0 && _vm.CompareMode != "MASTER")
        {
            CmpMaster.IsChecked = true;
            _vm.CompareMode = "MASTER";
            ApplyCompareMonitoring();
        }
    }

    private void Voice_Click(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton rb && rb.Uid is { Length: > 0 } v)
        {
            ApplyVoicingPreset(v);
            _vm.Status = $"Freedom Master Tone: preset {v} cargado en las 6 perillas (en vivo).";
        }
    }

    private void ApplyVoicingPreset(string v)
    {
        _toneVoicing = v;
        var (sens, lows, mids, highs, comp, output) = v switch
        {
            "WARM" => (5.0, 4.0, 1.5, -2.5, 45.0, 0.0),
            "PUNCH" => (3.5, 2.5, 2.5, 1.5, 70.0, 1.0),
            "AIR" => (1.5, -1.5, -0.5, 5.0, 20.0, 0.0),
            "GLUE" => (3.0, 2.5, -2.2, 2.5, 80.0, 1.0),
            "CLEAN" => (0.0, 0.0, 0.0, 0.0, 0.0, 0.0),
            _ => (2.0, 1.5, 0.0, 2.0, 35.0, 0.0), // MASTER
        };
        KnobSens.Value = sens;
        KnobLows.Value = lows;
        KnobMids.Value = mids;
        KnobHighs.Value = highs;
        KnobCompress.Value = comp;
        KnobOutput.Value = output;
        OnMasterToneChanged();
    }

    private void ToneBypass_Changed(object sender, RoutedEventArgs e)
    {
        if (!_initialized || _restoringSession) return;
        PushRealtimeMasterParams();
        var enabled = ToneBypassBtn.IsChecked != true;
        if (enabled && _vm.Stems.Count > 0 && _vm.CompareMode != "MASTER")
        {
            CmpMaster.IsChecked = true;
            _vm.CompareMode = "MASTER";
            ApplyCompareMonitoring();
        }
        _vm.Status = enabled
            ? "Freedom Master Tone ENCENDIDO — masterizando manualmente en tiempo real (0 ms)."
            : "Freedom Master Tone APAGADO (bypass).";
    }

    private void MasterBypass_Changed(object sender, RoutedEventArgs e)
    {
        if (MasterBypassBtn is null) return;
        var bypassed = MasterBypassBtn.IsChecked == true;
        _player.Mixer.MasterBus.GlobalBypass = bypassed;
        MasterBypassBtn.Content = bypassed ? "BYPASSED" : "MASTER ON";
        _vm.Status = bypassed ? "Master Bus en BYPASS (0 ms)." : "Master Bus ACTIVO (0 ms).";
    }

    private void SyncOverridesFromEqView()
    {
        var n = MasterEqView.Nodes;
        _masterOverrides = _masterOverrides with
        {
            LowHz = n[0].FreqHz, LowDb = n[0].GainDb,
            LowMidHz = n[1].FreqHz, LowMidDb = n[1].GainDb,
            PresenceHz = n[2].FreqHz, PresenceDb = n[2].GainDb,
            HighHz = n[3].FreqHz, HighDb = n[3].GainDb,
        };
    }

    private void UpdateMasterPluginButtons()
    {
        DeEsserBtn.Content = _masterOverrides.EnableDeEsser
            ? $"De-Esser ({_masterOverrides.DeEsserAmount * 100:0}%)            ›"
            : "De-Esser (OFF)             ›";
        MultibandBtn.Content = _masterOverrides.EnableMultiband
            ? $"Multiband-3 ({_masterOverrides.MultibandStrength * 100:0}%)        ›"
            : "Multiband-3 (OFF)          ›";
        var ceil = _masterOverrides.CustomCeilingDbtp ?? -1.0;
        LimiterBtn.Content = _masterOverrides.EnableLimiter
            ? $"Limiter ({ceil:0.0} dBTP)        ›"
            : "Limiter (OFF)              ›";
    }

    private void EqTab_Click(object sender, RoutedEventArgs e)
    {
        SigFxOverlay.Visibility = TabSig.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        NotesOverlay.Visibility = TabNotes.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ResetEq_Click(object sender, RoutedEventArgs e)
    {
        MasterEqView.SetBands(90, 0, 280, 0, 2400, 0, 9500, 0);
        _hasManualEq = false;
        SyncOverridesFromEqView();
        PushRealtimeMasterParams();
        _vm.Status = "Master EQ restablecido a 0 dB (en vivo).";
    }

    private void UpdateEngineBadge()
    {
        EngineBadge.Content = _aiConfig.DisplayLabel;
        EngineBadge.Foreground = _aiConfig.Provider == AiProviderKind.BuiltInOffline
            ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x69, 0xC4, 0x7E))
            : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xF0, 0xA0, 0x2E));
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths) ImportFiles(paths);
    }

    private async void ImportFiles(IEnumerable<string> paths)
    {
        var files = paths.SelectMany(p => Directory.Exists(p) ? Directory.EnumerateFiles(p) : [p])
            .Where(f => AudioExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()))
            .Where(f => !_vm.Stems.Any(s => string.Equals(s.Path, f, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (files.Count == 0) { _vm.Status = "No se agregaron archivos de audio compatibles."; return; }

        int added = 0, failed = 0, i = 0;
        string? lastError = null;
        foreach (var f in files)
        {
            ShowProgress($"Cargando stems ({++i}/{files.Count}): {Path.GetFileName(f)}", 100.0 * i / files.Count);
            _vm.Status = $"Decodificando {i}/{files.Count}: {Path.GetFileName(f)} …";
            try
            {
                var (channel, fp) = await Task.Run(() =>
                {
                    var ch = StemDecoder.Load(f);
                    return (ch, StemFingerprinter.Classify(ch));
                });
                var stem = new StemViewModel(f, fp.Role) { Channel = channel };
                stem.PropertyChanged += (_, args) =>
                {
                    if (_applyingAiFaders) return;
                    if (args.PropertyName is nameof(StemViewModel.IsMuted) or nameof(StemViewModel.IsSolo))
                    {
                        stem.Apply();
                        UpdateSoloStatus();
                        return; // Instant real-time Mute/Solo in ORIG, MIX & MASTER — never re-renders!
                    }
                    if (args.PropertyName is nameof(StemViewModel.GainDb) or nameof(StemViewModel.Pan) or nameof(StemViewModel.Width))
                    {
                        stem.Apply(); // 0 ms live in ORIG, MIX & MASTER — no waiting!
                    }
                };
                _vm.Stems.Add(stem);
                added++;
            }
            catch (Exception ex)
            {
                failed++;
                lastError = $"{Path.GetFileName(f)}: {ex.Message}";
            }
        }

        HideProgress();
        await RefreshEngineAsync();
        _vm.Status = $"{added} stem(s) cargado(s){(failed > 0 ? $", {failed} con error ({lastError})" : "")} — " +
                     $"{_vm.Stems.Count} en la sesión, {_player.Mixer.LengthSeconds:0.0} s. Roles detectados por fingerprint de audio.";
    }

    /// <summary>Hands the current stems to the mixer and redraws the waveform.</summary>
    private async Task RefreshEngineAsync()
    {
        var channels = _vm.Stems.Where(s => s.Channel is not null).Select(s => s.Channel!).ToList();
        foreach (var s in _vm.Stems) s.Apply();
        _player.Mixer.SetChannels(channels);
        var peaks = await Task.Run(() => WaveformBuilder.Build(channels, 2400));
        _origPeaks = peaks;
        UpdateWaveformForMode();
        UpdateTransportState();
        _lastSnapshot = CaptureSnapshot();
        ScheduleAnalysis(immediate: true);
    }

    private List<(string Path, string Role, double Gain, double Pan, double Width, bool Muted, bool Solo)> CaptureSnapshot()
        => _vm.Stems.Select(s => (s.Path, s.Role, s.GainDb, s.Pan, s.Width, s.IsMuted, s.IsSolo)).ToList();

    private void PushUndoSnapshot()
    {
        if (_lastSnapshot.Count > 0) _undoStack.Push(_lastSnapshot);
        _redoStack.Clear();
        _lastSnapshot = CaptureSnapshot();
    }

    private void RestoreSnapshot(List<(string Path, string Role, double Gain, double Pan, double Width, bool Muted, bool Solo)> snap)
    {
        _applyingAiFaders = true;
        try
        {
            foreach (var item in snap)
            {
                var s = _vm.Stems.FirstOrDefault(x => string.Equals(x.Path, item.Path, StringComparison.OrdinalIgnoreCase));
                if (s is null) continue;
                s.Role = item.Role; s.GainDb = item.Gain; s.Pan = item.Pan;
                s.Width = item.Width; s.IsMuted = item.Muted; s.IsSolo = item.Solo;
                s.Apply();
            }
        }
        finally { _applyingAiFaders = false; }
        _lastSnapshot = CaptureSnapshot();
        PushRealtimeMasterParams();
    }

    private void Undo_Click(object sender, RoutedEventArgs e) => Undo();
    private void Redo_Click(object sender, RoutedEventArgs e) => Redo();

    private void Undo()
    {
        if (_undoStack.Count == 0) { _vm.Status = "Nada que deshacer."; return; }
        _redoStack.Push(CaptureSnapshot());
        RestoreSnapshot(_undoStack.Pop());
        _vm.Status = "Cambio deshecho (Undo).";
    }

    private void Redo()
    {
        if (_redoStack.Count == 0) { _vm.Status = "Nada que rehacer."; return; }
        _undoStack.Push(CaptureSnapshot());
        RestoreSnapshot(_redoStack.Pop());
        _vm.Status = "Cambio rehecho (Redo).";
    }

    private async void ScheduleAnalysis(bool immediate)
    {
        _analysisCts?.Cancel();
        var cts = new CancellationTokenSource();
        _analysisCts = cts;
        var channels = _vm.Stems.Where(s => s.Channel is not null).Select(s => s.Channel!).ToList();
        if (channels.Count == 0)
        {
            _lastOrigMeasurements = Measurements.Empty;
            _vm.SetMeasurements(Measurements.Empty);
            return;
        }

        try
        {
            if (!immediate) await Task.Delay(350, cts.Token);
            var m = await Task.Run(() =>
            {
                var rendered = OfflineMixer.Render(channels);
                return AudioAnalyzer.Analyze(rendered, cts.Token);
            }, cts.Token);
            if (!cts.IsCancellationRequested)
            {
                _lastOrigMeasurements = m;
                PushRealtimeMasterParams();
                if (_lastMaster is null || _vm.CompareMode == "ORIG")
                    _vm.SetMeasurements(m);
            }
        }
        catch (OperationCanceledException) { }
    }

    private void UpdateTransportState()
    {
        var has = _player.Mixer.LengthFrames > 0;
        PlayButton.IsEnabled = has;
        StopButton.IsEnabled = has;
        PlayButton.Content = _player.IsPlaying ? "❚❚  Pause" : "▶  Play";
    }

    private void Play_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_player.IsPlaying) _player.Pause(); else _player.Play();
        }
        catch (Exception ex)
        {
            _vm.Status = $"Error de audio: {ex.Message}";
        }
        UpdateTransportState();
    }

    private void Stop_Click(object sender, RoutedEventArgs e)
    {
        _player.Stop();
        _player.Mixer.LiveMeter.Reset();
        _vm.SetLiveLoudness(float.NegativeInfinity, float.NegativeInfinity);
        UpdateTransportState();
    }

    private void Loop_Changed(object sender, RoutedEventArgs e)
        => _player.Mixer.Loop = ((CheckBox)sender).IsChecked == true;

    private void OnTick()
    {
        var mixer = _player.Mixer;
        var len = mixer.LengthSeconds;
        var pos = mixer.PositionSeconds;
        Waveform.SetPosition(len > 0 ? pos / len : 0);
        TimeText.Text = $"{Format(pos)} / {Format(len)}";

        foreach (var s in _vm.Stems)
        {
            var c = s.Channel; if (c is null) continue;
            var peak = c.Peak; c.Peak = 0;
            var db = peak <= 1e-5f ? -60 : 20 * Math.Log10(peak);
            var target = Math.Clamp((db + 60) / 60, 0, 1);
            s.Level = target > s.Level ? target : Math.Max(target, s.Level - 0.04);
        }

        // Studio analog VU meter + vertical stereo L/R meters + live Correlation & Phase scope.
        var rms = mixer.MasterRms;
        var rdb = !_player.IsPlaying || rms <= 1e-5f ? -60 : 20 * Math.Log10(rms);
        var pkL = _player.IsPlaying ? mixer.MasterPeakL : 0f;
        var pkR = _player.IsPlaying ? mixer.MasterPeakR : 0f;
        VuMeter.UpdateLevel(rdb, Math.Max(pkL, pkR), _player.IsPlaying);
        ToneRoundMeter.UpdateLevel(rdb, _player.IsPlaying);

        static double PeakToNorm(float pk) => pk <= 1e-4f ? 0 : Math.Clamp((20 * Math.Log10(pk) + 36) / 36.0, 0, 1);
        MasterMeterL.Value = PeakToNorm(pkL);
        MasterMeterR.Value = PeakToNorm(pkR);

        // Live BS.1770-4 loudness + FFT spectrum + EQ background spectrum + Stereo Scope.
        if (_player.IsPlaying)
        {
            _vm.SetLiveLoudness(mixer.LiveMeter.MomentaryLufs, mixer.LiveMeter.ShortTermLufs);
            mixer.CopyRecentMono(_monoFft);
            Spectrum.PowerSpectrum(_monoFft, _fftWork, _fftPower);
            Spectrum.DisplayBands(_fftPower, _specBands);
            SpectrumPanel.UpdateBands(_specBands, active: true);
            MasterEqView.UpdateSpectrum(_specBands, active: true);

            mixer.CopyRecentStereo(_stereoScopeBuf);
            StereoScope.UpdateScope(mixer.LiveCorrelation, _stereoScopeBuf, active: true);
        }
        else
        {
            SpectrumPanel.UpdateBands([], active: false);
            MasterEqView.UpdateSpectrum([], active: false);
            StereoScope.UpdateScope(0, [], active: false);
        }
    }

    private static string Format(double seconds)
        => $"{(int)(seconds / 60)}:{seconds % 60:00.0}";

    private void AddStems_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Seleccionar stems",
            Filter = "Audio|*.wav;*.aif;*.aiff;*.flac;*.mp3;*.m4a|Todos|*.*",
            Multiselect = true,
        };
        if (dialog.ShowDialog(this) == true) ImportFiles(dialog.FileNames);
    }

    private void OpenStereoMix_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Abrir mezcla estéreo para Mastering",
            Filter = "Audio estéreo|*.wav;*.aif;*.aiff;*.flac;*.mp3;*.m4a|Todos|*.*",
            Multiselect = false,
        };
        if (dialog.ShowDialog(this) != true) return;
        NewSession();
        ImportFiles([dialog.FileName]);
        CmpMaster.IsChecked = true;
        _vm.CompareMode = "MASTER";
        ApplyCompareMonitoring();
        _vm.Status = $"Modo Mastering Estéreo listo: {Path.GetFileName(dialog.FileName)}. Ajusta EQ / Freedom Master Tone o pulsa AI MIX & MASTER.";
    }

    private void RemoveStem_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is StemViewModel stem)
        {
            _vm.Stems.Remove(stem);
            _ = RefreshEngineAsync();
        }
    }

    private void NewSession_Click(object sender, RoutedEventArgs e) => NewSession();
    private void AutoLabel_Click(object sender, RoutedEventArgs e) => AutoLabel();

    private void NewSession()
    {
        _player.Stop();
        _masterCts?.Cancel();
        _lastMix = null;
        _lastMaster = null;
        _origPeaks = [];
        _mixPeaks = [];
        _masterPeaks = [];
        _reference = null;
        _refEqCurve = null;
        _currentSessionPath = null;
        _player.Mixer.ClearLoopRegion();
        Waveform.ClearLoopRegion();
        _hasManualEq = false;
        _toneVoicing = "MASTER";
        ToneBypassBtn.IsChecked = true; // OFF by default so stems sound completely untouched
        _masterOverrides = new MasterManualOverrides();
        MasterEqView.SetBands(90, 0, 280, 0, 2400, 0, 9500, 0);
        UpdateMasterPluginButtons();
        RefButton.Content = "◎  Match Reference Track…";
        _player.Mixer.SetMixBuffer(null);
        _player.Mixer.SetMasterBuffer(null);
        _player.Mixer.Source = MonitorSource.Original;
        CmpOrig.IsChecked = true;
        _vm.CompareMode = "ORIG";
        _player.Mixer.MonitorGain = 1f;
        _player.Mixer.LiveMeter.Reset();
        _vm.SetLiveLoudness(float.NegativeInfinity, float.NegativeInfinity);
        _vm.Stems.Clear();
        _ = RefreshEngineAsync();
        _vm.Direction = "";
        _vm.EngineNotes = "Aún no hay decisiones del motor. Presiona AI MIX & MASTER para procesar.";
        UpdateWindowTitle();
        if (!_restoringSession) AutoSaveSession();
        _vm.Status = "Sesión nueva.";
    }

    private async void AutoLabel()
    {
        if (_vm.Stems.Count == 0) return;
        _vm.Status = "Analizando fingerprint de audio de cada stem …";
        var summary = new List<string>();
        foreach (var s in _vm.Stems.ToList())
        {
            if (s.Channel is null) continue;
            var fp = await Task.Run(() => StemFingerprinter.Classify(s.Channel));
            s.Role = fp.Role;
            summary.Add($"{s.FileName} → {fp.Role} ({fp.Confidence * 100:0}%)");
        }
        _vm.Status = $"Auto-label por audio completo: {string.Join(" · ", summary.Take(4))}{(summary.Count > 4 ? " …" : "")}";
    }

    private async void NormaliseStems_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.Stems.Count == 0) return;
        _vm.Status = "Normalizando niveles de stems a −18 LUFS …";
        foreach (var s in _vm.Stems.ToList())
        {
            if (s.Channel is null) continue;
            var m = await Task.Run(() => AudioAnalyzer.Analyze(s.Channel.Samples));
            if (double.IsFinite(m.IntegratedLufs) && m.IntegratedLufs > -65)
                s.GainDb = Math.Clamp(-18.0 - m.IntegratedLufs, -24.0, 12.0);
        }
        _vm.Status = "Niveles de stems normalizados a −18 LUFS.";
    }

    private void ResetFaders_Click(object sender, RoutedEventArgs e)
    {
        PushUndoSnapshot();
        foreach (var s in _vm.Stems) { s.GainDb = 0; s.Pan = 0; s.Width = 100; }
        _vm.Status = "Faders restablecidos.";
    }

    private void Fader_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is StemViewModel s) s.GainDb = 0;
    }

    private void OpenFxRack_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is not StemViewModel vm || vm.Channel is null) return;
        if (_vm.CompareMode == "ORIG")
        {
            CmpMaster.IsChecked = true;
            _vm.CompareMode = "MASTER";
            ApplyCompareMonitoring();
        }
        var win = new SignatureRackWindow(vm.FileName, vm.Role, vm.Channel) { Owner = this };
        win.Closed += (_, _) => vm.RefreshFxLabel();
        win.Show(); // Modeless so you can Play, Solo and turn vintage knobs in 0 ms real time!
    }

    private void Compare_Click(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton rb && rb.Uid is { Length: > 0 } mode)
        {
            _vm.CompareMode = mode;
            ApplyCompareMonitoring();
        }
    }

    private void LoudnessMatch_Changed(object sender, RoutedEventArgs e) => ApplyCompareMonitoring();

    private void UpdateSoloStatus()
    {
        var soloed = _vm.Stems.Where(s => s.IsSolo).Select(s => s.FileName).ToList();
        var muted = _vm.Stems.Where(s => s.IsMuted).Select(s => s.FileName).ToList();
        if (soloed.Count > 0)
            _vm.Status = $"SOLO activo ({string.Join(", ", soloed)}) — escuchando solo en {_vm.CompareMode} (desactiva S para volver a la mezcla completa).";
        else if (muted.Count > 0)
            _vm.Status = $"MUTE activo ({string.Join(", ", muted)}) en {_vm.CompareMode}.";
        else
            ApplyCompareMonitoring();
    }

    private void OpenMasterRack_Click(object sender, RoutedEventArgs e)
    {
        SyncOverridesFromEqView();
        var win = new MasterRackWindow(_masterOverrides) { Owner = this };
        if (win.ShowDialog() == true)
        {
            _masterOverrides = win.Result;
            UpdateMasterPluginButtons();
            PushRealtimeMasterParams();
            CmpMaster.IsChecked = true;
            _vm.CompareMode = "MASTER";
            ApplyCompareMonitoring();
            _vm.Status = "Master Bus actualizado al instante (tiempo real).";
        }
    }

    private async void ReMasterOnlyAsync()
    {
        _masterCts?.Cancel();
        var cts = new CancellationTokenSource();
        _masterCts = cts;

        var channels = _vm.Stems.Where(s => s.Channel is not null).Select(s => s.Channel!).ToList();
        if (channels.Count == 0) return;

        var targetLufs = _vm.Target.Lufs;
        var profile = _vm.Profile;
        var amount = _vm.EngineAmount / 100.0;
        var reference = _reference;
        var overrides = _masterOverrides;
        var baseMix = _lastMix?.MixAudio;

        ShowProgress("Aplicando cambios en Master Bus…", -1);
        try
        {
            var masterResult = await Task.Run(() =>
            {
                var input = baseMix ?? OfflineMixer.Render(channels);
                return MasterProcessor.Process(input, targetLufs, profile, amount, cts.Token, reference, null, overrides);
            }, cts.Token);

            if (cts.IsCancellationRequested) return;
            _lastMaster = masterResult;
            _player.Mixer.SetMasterBuffer(masterResult.Audio);
            CmpMaster.IsChecked = true;
            _vm.CompareMode = "MASTER";
            ApplyCompareMonitoring();
            _vm.Status = $"Master actualizado manualmente: {masterResult.After.IntegratedLufs:0.0} LUFS, TP {masterResult.After.TruePeakDbtp:0.00} dBTP.";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { _vm.Status = $"Error en Master: {ex.Message}"; }
        finally { HideProgress(); }
    }

    private void ApplyCompareMonitoring()
    {
        var src = _vm.CompareMode switch
        {
            "MASTER" => MonitorSource.Master,
            "MIX" => MonitorSource.Mix,
            _ => MonitorSource.Original,
        };
        _player.Mixer.Source = src;
        PushRealtimeMasterParams();

        var activeMeas = src switch
        {
            MonitorSource.Master when _lastMaster is not null => _lastMaster.After,
            MonitorSource.Mix when _lastMix is not null => _lastMix.MixMeasurements,
            _ => _lastOrigMeasurements,
        };

        // Loudness-match A/B: align to the quietest active stream so louder never cheats.
        if (_vm.LoudnessMatch && _lastMaster is not null && double.IsFinite(activeMeas.IntegratedLufs))
        {
            var candidates = new[]
            {
                _lastOrigMeasurements.IntegratedLufs,
                _lastMix?.MixMeasurements.IntegratedLufs ?? double.NaN,
                _lastMaster.After.IntegratedLufs,
            }.Where(double.IsFinite).ToArray();
            var refLufs = candidates.Length > 0 ? candidates.Min() : activeMeas.IntegratedLufs;
            var attenDb = Math.Max(0, activeMeas.IntegratedLufs - refLufs);
            _player.Mixer.MonitorGain = (float)Math.Pow(10.0, -attenDb / 20.0);
        }
        else
        {
            _player.Mixer.MonitorGain = 1f;
        }

        _vm.SetMeasurements(activeMeas);
        UpdateWaveformForMode();
        _vm.Status = $"Escuchando {src.ToString().ToUpperInvariant()} ({(double.IsFinite(activeMeas.IntegratedLufs) ? $"{activeMeas.IntegratedLufs:0.0} LUFS" : "—")}){(_vm.LoudnessMatch ? " — A/B igualado" : "")}.";
    }

    private void UpdateWaveformForMode()
    {
        if (_vm.CompareMode == "MASTER" && _masterPeaks.Length > 0)
            Waveform.SetPeaks(_masterPeaks, "B · MASTER", System.Windows.Media.Color.FromRgb(0xF5, 0xA6, 0x23));
        else if (_vm.CompareMode == "MIX" && _mixPeaks.Length > 0)
            Waveform.SetPeaks(_mixPeaks, "M · MIX", System.Windows.Media.Color.FromRgb(0x2F, 0xC4, 0xB2));
        else
            Waveform.SetPeaks(_origPeaks, "A · ORIG", System.Windows.Media.Color.FromRgb(0xB8, 0x86, 0x36));
    }

    private async void AiMix_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.Stems.Count == 0) { AddStems_Click(sender, e); return; }

        _masterCts?.Cancel();
        var cts = new CancellationTokenSource();
        _masterCts = cts;

        var inputs = _vm.Stems
            .Where(s => s.Channel is not null)
            .Select(s => new StemMixInput(s.Channel!, s.Role, s.FileName))
            .ToList();
        var targetLufs = _vm.Target.Lufs;
        var profile = _vm.Profile;
        var direction = _vm.Direction;
        var amount = _vm.EngineAmount / 100.0;

        AiMixButton.IsEnabled = false;
        AiMixButton.Content = "⏳  PROCESANDO…";
        ShowProgress("1/4 Analizando stems y mediciones…", 15);
        _vm.Status = _aiConfig.Provider == AiProviderKind.BuiltInOffline
            ? $"Analizando stems, mezclando y masterizando ({profile}, target {targetLufs:0} LUFS) …"
            : $"Midiendo stems y consultando {_aiConfig.DisplayLabel} (solo mediciones, sin audio) …";

        try
        {
            var (origMeas, stemSummaries) = await Task.Run(() =>
            {
                var raw = OfflineMixer.Render(inputs.Select(x => x.Channel).ToList());
                var orig = AudioAnalyzer.Analyze(raw, cts.Token);
                var sums = inputs.Select(x =>
                {
                    var sm = AudioAnalyzer.Analyze(x.Channel.Samples, cts.Token);
                    return new StemMeasurementSummary(x.DisplayName, x.Role, sm.IntegratedLufs, sm.CrestFactorDb, sm.StereoCorrelation, sm.BandBalance);
                }).ToList();
                return (orig, sums);
            }, cts.Token);

            LlmMixGuidance? llmGuidance = null;
            if (_aiConfig.Provider != AiProviderKind.BuiltInOffline)
            {
                ShowProgress($"2/4 Consultando {_aiConfig.DisplayLabel}…", 35);
                var promptCtx = new MixAnalysisPromptContext(
                    profile, targetLufs, direction, origMeas.IntegratedLufs, origMeas.CrestFactorDb, origMeas.StereoCorrelation, stemSummaries);
                llmGuidance = await LlmAudioPlanner.RequestGuidanceAsync(_aiConfig, AiSettingsStore.LoadApiKey(), promptCtx, cts.Token);
                _vm.Status = $"Plan IA recibido ({llmGuidance.Model}). Aplicando DSP y masterizando …";
            }

            var stemNudges = llmGuidance?.Stems
                .Select(s => new StemNudge(s.StemName, s.GainDeltaDb, s.PanOffset, s.PresenceDeltaDb, s.LowMidCutDeltaDb, s.ReverbScale, s.Reason))
                .ToList();
            var masterNudge = llmGuidance is not null
                ? new MasterNudge(llmGuidance.Master.LowShelfDeltaDb, llmGuidance.Master.MidMudDeltaDb, llmGuidance.Master.HighShelfDeltaDb, llmGuidance.Master.SideAirDeltaDb, llmGuidance.Master.WidthScale, llmGuidance.Master.Reason)
                : null;

            ShowProgress("2/4 Mezclando stems, unmasking y reverbs…", 50);
            var mixResult = await Task.Run(() =>
                AutoMixEngine.Process(inputs, profile, direction, amount, cts.Token, stemNudges), cts.Token);

            ShowProgress($"3/4 Masterizando a {targetLufs:0} LUFS + True-Peak…", 78);
            var manualArg = _hasManualEq ? _masterOverrides : _masterOverrides with { LowDb = 0, LowMidDb = 0, PresenceDb = 0, HighDb = 0 };
            var masterResult = await Task.Run(() =>
                MasterProcessor.Process(mixResult.MixAudio, targetLufs, profile, amount, cts.Token, _reference, masterNudge, _hasManualEq ? _masterOverrides : null), cts.Token);

            // Sync AI-chosen EQ & matching Master Tone voicing for the selected PROFILE!
            if (!_hasManualEq)
            {
                MasterEqView.SetBands(90, masterResult.Params.LowShelfDb, 280, masterResult.Params.MidMudCutDb, 2400, 0, 9500, masterResult.Params.HighShelfDb);
                SyncOverridesFromEqView();
            }
            var profileVoice = profile switch
            {
                "Rock / Live" => "PUNCH",
                "Acoustic" => "WARM",
                "Vocal-Forward" => "AIR",
                "Club" or "Hip-Hop" or "Bass-Heavy" => "GLUE",
                _ => "MASTER",
            };
            ToneBypassBtn.IsChecked = false; // AI MIX & MASTER automatically engages Master Tone
            ApplyVoicingPreset(profileVoice);

            ShowProgress("4/4 Aplicando resultados…", 98);

            var (mixPk, masterPk) = await Task.Run(() =>
                (WaveformBuilder.BuildFromStereo(mixResult.MixAudio, 2400),
                 WaveformBuilder.BuildFromStereo(masterResult.Audio, 2400)), cts.Token);

            if (cts.IsCancellationRequested) return;

            _lastOrigMeasurements = origMeas;
            _lastMix = mixResult;
            _lastMaster = masterResult;
            _mixPeaks = mixPk;
            _masterPeaks = masterPk;

            // Move faders & pan to reflect the engine's mix decisions.
            PushUndoSnapshot();
            _applyingAiFaders = true;
            try
            {
                foreach (var plan in mixResult.Plans)
                {
                    var vm = _vm.Stems.FirstOrDefault(s => ReferenceEquals(s.Channel, plan.Channel));
                    if (vm is null) continue;
                    vm.GainDb = plan.GainDb;
                    vm.Pan = plan.Pan * 100.0;
                    vm.Width = plan.Width * 100.0;
                    vm.Apply();
                    vm.RefreshFxLabel();
                }
            }
            finally { _applyingAiFaders = false; }

            _player.Mixer.SetMixBuffer(mixResult.MixAudio);
            _player.Mixer.SetMasterBuffer(masterResult.Audio);
            PushRealtimeMasterParams();
            CmpMaster.IsChecked = true;
            _vm.CompareMode = "MASTER";
            ApplyCompareMonitoring();

            var engineHeader = llmGuidance is not null
                ? $"ENGINE: {llmGuidance.Provider} ({llmGuidance.Model}) + local DSP\nAI SUMMARY: {llmGuidance.Summary}\n"
                : "ENGINE: Built-in mix + master engine (offline)\n";

            _vm.EngineNotes =
                engineHeader +
                $"PROFILE: {profile} · AMOUNT: {_vm.EngineAmount:0}%\n" +
                $"TARGET: {targetLufs:0.0} LUFS → ACHIEVED: {masterResult.After.IntegratedLufs:0.0} LUFS\n" +
                $"TRUE PEAK: {masterResult.After.TruePeakDbtp:0.00} dBTP (ceiling {masterResult.Params.CeilingDbtp:0.0})\n\n" +
                "MIX MOVES:\n" + string.Join("\n", mixResult.Notes.Select(n => "• " + n)) + "\n\n" +
                "MASTER MOVES:\n" + string.Join("\n", masterResult.Notes.Select(n => "• " + n));

            _vm.Status = $"Mezcla + Master listos: {masterResult.After.IntegratedLufs:0.0} LUFS, true peak {masterResult.After.TruePeakDbtp:0.00} dBTP. Compara A · ORIG / M · MIX / B · MASTER.";
        }
        catch (OperationCanceledException)
        {
            _vm.Status = "Proceso cancelado.";
        }
        catch (Exception ex)
        {
            // Never silently switch engines on LLM failure: preserve current mix and report clearly.
            _vm.Status = $"Error en {_aiConfig.DisplayLabel}: {ex.Message}";
            MessageBox.Show(this,
                $"El motor ({_aiConfig.DisplayLabel}) no pudo completar la solicitud:\n\n{ex.Message}\n\nTu mezcla actual se conservó intacta. Puedes reintentar o cambiar al motor offline en File → AI Engine Settings.",
                "Error del motor IA", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            AiMixButton.Content = "⚡  AI MIX & MASTER";
            AiMixButton.IsEnabled = true;
            HideProgress();
        }
    }

    private void ShowProgress(string text, double percent)
    {
        AiProgressPanel.Visibility = Visibility.Visible;
        AiProgressText.Text = text;
        AiProgressBar.IsIndeterminate = percent < 0;
        if (percent >= 0) AiProgressBar.Value = Math.Clamp(percent, 0, 100);
    }

    private void HideProgress()
    {
        AiProgressPanel.Visibility = Visibility.Collapsed;
        AiProgressBar.IsIndeterminate = false;
        AiProgressBar.Value = 0;
    }

    private async void MatchReference_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Seleccionar pista de referencia comercial",
            Filter = "Audio|*.wav;*.aif;*.aiff;*.flac;*.mp3;*.m4a|Todos|*.*",
            Multiselect = false,
        };
        if (dialog.ShowDialog(this) != true) return;

        _vm.Status = $"Analizando pista de referencia y calculando EQ Match (10 bandas ISO): {Path.GetFileName(dialog.FileName)} …";
        ShowProgress("Analizando referencia y calculando EQ Match…", -1);
        try
        {
            var channels = _vm.Stems.Where(s => s.Channel is not null).Select(s => s.Channel!).ToList();
            var (rf, curve) = await Task.Run(() =>
            {
                var r = ReferenceProfile.Load(dialog.FileName);
                ReferenceEqCurve? c = null;
                if (channels.Count > 0)
                {
                    var mix = LiveBounceRenderer.RenderMix(channels);
                    c = ReferenceEqCurve.Compute(mix, r.Samples, r.DisplayName);
                }
                return (r, c);
            });
            _reference = rf;
            _refEqCurve = curve;
            RefButton.Content = $"◎  Ref: {rf.DisplayName}";
            PushRealtimeMasterParams();
            if (curve is not null && _vm.Stems.Count > 0)
            {
                CmpMaster.IsChecked = true;
                _vm.CompareMode = "MASTER";
                ApplyCompareMonitoring();
            }
            _vm.Status = curve is not null
                ? $"{curve.Summary()} — activo en tiempo real en el Master Bus."
                : $"Referencia cargada ({rf.Measurements.IntegratedLufs:0.0} LUFS). Agrega stems para aplicar EQ Match.";
        }
        catch (Exception ex)
        {
            _vm.Status = $"No se pudo leer la referencia: {ex.Message}";
        }
        finally { HideProgress(); }
    }

    private async void ExportMasterWav_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.Stems.Count == 0) { _vm.Status = "Carga stems antes de exportar."; return; }
        var dialog = new SaveFileDialog
        {
            Title = "Exportar Master (100% fiel a tu escucha actual)",
            FileName = "FreedomMastering_Master.wav",
            Filter = "WAV 24-bit (TPDF dither)|*.wav|WAV 32-bit float|*.wav|AIFF 24-bit (Lossless)|*.aiff",
        };
        if (dialog.ShowDialog(this) != true) return;

        var isAiff = dialog.FilterIndex == 3 || dialog.FileName.EndsWith(".aiff", StringComparison.OrdinalIgnoreCase) || dialog.FileName.EndsWith(".aif", StringComparison.OrdinalIgnoreCase);
        var format = dialog.FilterIndex == 2 ? WavBitDepth.Float32 : WavBitDepth.Pcm24;
        var channels = _vm.Stems.Where(s => s.Channel is not null).Select(s => s.Channel!).ToList();
        SyncOverridesFromEqView();
        var effectiveCeiling = _masterOverrides.CustomCeilingDbtp ?? (_vm.Target.Lufs >= -10.0 ? -0.3 : -1.0);
        var overrides = _masterOverrides with { CustomCeilingDbtp = effectiveCeiling };
        var tone = CurrentToneState();
        var targetLufs = _vm.Target.Lufs;
        var liveMakeup = (double)_player.Mixer.MasterBus.MakeupDb;
        var globalBypass = _player.Mixer.MasterBus.GlobalBypass;
        var width = _lastMaster?.Params.StereoWidth ?? 1.0;
        var midCut = _lastMaster?.Params.MidMudCutDb ?? 0.0;
        var sideAir = _lastMaster?.Params.SideAirDb ?? 0.0;

        var mode = _vm.CompareMode;
        var modeLabel = mode switch { "ORIG" => "A · ORIG", "MIX" => "M · MIX", _ => "B · MASTER" };
        ShowProgress($"Exportando exactamente lo que suena en {modeLabel}…", -1);
        _vm.Status = $"Renderizando y verificando {Path.GetFileName(dialog.FileName)} ({modeLabel}) …";

        try
        {
            var verify = await Task.Run(() =>
            {
                var audio = mode switch
                {
                    "ORIG" => OfflineMixer.Render(channels),
                    "MIX" => LiveBounceRenderer.RenderMix(channels),
                    _ => LiveBounceRenderer.RenderExactLiveMaster(
                        channels, overrides, tone, liveMakeup, globalBypass,
                        width, midCut, sideAir, default, _refEqCurve, 0.75).Audio,
                };
                return isAiff
                    ? AiffExporter.ExportAndVerify(audio, dialog.FileName, applyDither: true)
                    : WavExporter.ExportAndVerify(audio, dialog.FileName, format, applyDither: format == WavBitDepth.Pcm24);
            });
            var m = verify.VerifiedMeasurements;
            DeliveryExporter.WriteDeliveryReport(dialog.FileName, $"{modeLabel} {(isAiff ? "AIFF 24-bit" : $"WAV ({format})")}", targetLufs, m, _vm.EngineNotes);
            _vm.Status = $"{modeLabel} {(isAiff ? "AIFF 24-bit" : format.ToString())} verificado: {m.IntegratedLufs:0.0} LUFS, true peak {m.TruePeakDbtp:0.00} dBTP ({verify.FileSizeBytes / 1048576.0:0.0} MB).";
        }
        catch (Exception ex)
        {
            _vm.Status = $"Error al exportar: {ex.Message}";
            MessageBox.Show(this, $"No se pudo exportar el archivo:\n{ex.Message}", "Error de exportación", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { HideProgress(); }
    }

    private async void ExportMixWav_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.Stems.Count == 0) { _vm.Status = "Carga stems antes de exportar."; return; }
        var channels = _vm.Stems.Where(s => s.Channel is not null).Select(s => s.Channel!).ToList();
        ShowProgress("Renderizando mezcla sin master…", -1);
        try
        {
            var mix = await Task.Run(() => LiveBounceRenderer.RenderMix(channels));
            HideProgress();
            await ExportBufferAsync(mix, "FreedomMastering_Mix.wav", "mezcla sin master");
        }
        finally { HideProgress(); }
    }

    private async Task ExportBufferAsync(float[] buffer, string defaultName, string label)
    {
        var dialog = new SaveFileDialog
        {
            Title = $"Exportar {label}",
            FileName = defaultName,
            Filter = "WAV 24-bit (TPDF dither)|*.wav|WAV 32-bit float|*.wav",
        };
        if (dialog.ShowDialog(this) != true) return;

        var format = dialog.FilterIndex == 2 ? WavBitDepth.Float32 : WavBitDepth.Pcm24;
        _vm.Status = $"Exportando y verificando {Path.GetFileName(dialog.FileName)} …";

        try
        {
            var verify = await Task.Run(() => WavExporter.ExportAndVerify(buffer, dialog.FileName, format, applyDither: format == WavBitDepth.Pcm24));
            var m = verify.VerifiedMeasurements;
            if (label == "master")
                DeliveryExporter.WriteDeliveryReport(dialog.FileName, "Master", _vm.Target.Lufs, m, _vm.EngineNotes);
            _vm.Status = $"Exportado y verificado ({format}): {m.IntegratedLufs:0.0} LUFS, true peak {m.TruePeakDbtp:0.00} dBTP ({verify.FileSizeBytes / 1048576.0:0.0} MB).";
        }
        catch (Exception ex)
        {
            _vm.Status = $"Error al exportar: {ex.Message}";
            MessageBox.Show(this, $"No se pudo exportar el archivo:\n{ex.Message}", "Error de exportación", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void ExportMasterMp3_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.Stems.Count == 0) { _vm.Status = "Carga stems antes de exportar."; return; }
        var dialog = new SaveFileDialog
        {
            Title = "Exportar Master (MP3 320 kbps — 100% fiel a tu escucha actual)",
            FileName = "FreedomMastering_Master.mp3",
            Filter = "MP3 320 kbps|*.mp3",
        };
        if (dialog.ShowDialog(this) != true) return;

        var channels = _vm.Stems.Where(s => s.Channel is not null).Select(s => s.Channel!).ToList();
        SyncOverridesFromEqView();
        var effectiveCeiling = _masterOverrides.CustomCeilingDbtp ?? (_vm.Target.Lufs >= -10.0 ? -0.3 : -1.0);
        var overrides = _masterOverrides with { CustomCeilingDbtp = effectiveCeiling };
        var tone = CurrentToneState();
        var targetLufs = _vm.Target.Lufs;
        var liveMakeup = (double)_player.Mixer.MasterBus.MakeupDb;
        var globalBypass = _player.Mixer.MasterBus.GlobalBypass;
        var width = _lastMaster?.Params.StereoWidth ?? 1.0;
        var midCut = _lastMaster?.Params.MidMudCutDb ?? 0.0;
        var sideAir = _lastMaster?.Params.SideAirDb ?? 0.0;

        var mode = _vm.CompareMode;
        var modeLabel = mode switch { "ORIG" => "A · ORIG", "MIX" => "M · MIX", _ => "B · MASTER" };
        ShowProgress($"Exportando MP3 exacto de {modeLabel}…", -1);
        _vm.Status = $"Renderizando y verificando {Path.GetFileName(dialog.FileName)} ({modeLabel}) …";
        try
        {
            var verify = await Task.Run(() =>
            {
                var audio = mode switch
                {
                    "ORIG" => OfflineMixer.Render(channels),
                    "MIX" => LiveBounceRenderer.RenderMix(channels),
                    _ => LiveBounceRenderer.RenderExactLiveMaster(
                        channels, overrides, tone, liveMakeup, globalBypass,
                        width, midCut, sideAir, default, _refEqCurve, 0.75).Audio,
                };
                return Mp3Exporter.ExportAndVerify(audio, dialog.FileName, 320000);
            });
            var m = verify.VerifiedMeasurements;
            DeliveryExporter.WriteDeliveryReport(dialog.FileName, $"{modeLabel} MP3 320 kbps (Live Parity)", targetLufs, m, _vm.EngineNotes);
            _vm.Status = $"MP3 ({modeLabel}) exportado y verificado: {m.IntegratedLufs:0.0} LUFS, true peak {m.TruePeakDbtp:0.00} dBTP ({verify.FileSizeBytes / 1048576.0:0.0} MB).";
        }
        catch (Exception ex)
        {
            _vm.Status = $"Error al exportar MP3: {ex.Message}";
            MessageBox.Show(this, $"No se pudo exportar MP3:\n{ex.Message}", "Error de exportación", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { HideProgress(); }
    }

    private async void ExportStemsZip_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.Stems.Count == 0) { _vm.Status = "Carga stems antes de exportar."; return; }
        var dialog = new SaveFileDialog
        {
            Title = "Exportar Stems Mezclados para Secuencia (ZIP)",
            FileName = "FreedomMastering_Stems_Secuencia.zip",
            Filter = "Paquete de Stems ZIP (WAV 24-bit)|*.zip",
        };
        if (dialog.ShowDialog(this) != true) return;

        var inputs = _vm.Stems.Where(s => s.Channel is not null).Select(s => new StemMixInput(s.Channel!, s.Role, s.FileName)).ToList();
        var includeProcessing = _vm.CompareMode != "ORIG";
        var notes = _vm.EngineNotes;

        ShowProgress("Exportando stems mezclados a ZIP…", 0);
        _vm.Status = $"Renderizando {inputs.Count} stems alineados para secuencia…";
        try
        {
            var result = await Task.Run(() => DeliveryExporter.ExportStemsZip(
                inputs,
                dialog.FileName,
                includeMixProcessing: includeProcessing,
                engineNotes: notes,
                onProgress: (cur, total, name) => Dispatcher.Invoke(() =>
                    ShowProgress($"Exportando stem {cur}/{total}: {name}", 100.0 * cur / Math.Max(1, total)))));

            _vm.Status = $"Secuencia ZIP lista: {result.StemCount} stems WAV 24-bit alineados ({result.DurationSeconds:0.0} s, {result.ZipSizeBytes / 1048576.0:0.0} MB) → {Path.GetFileName(result.ZipPath)}.";
        }
        catch (Exception ex)
        {
            _vm.Status = $"Error al exportar ZIP de stems: {ex.Message}";
            MessageBox.Show(this, $"No se pudo exportar el ZIP de stems:\n{ex.Message}", "Error de exportación", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { HideProgress(); }
    }

    private async void ExportStems_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.Stems.Count == 0) { _vm.Status = "Carga stems antes de exportar."; return; }
        var dialog = new OpenFolderDialog { Title = "Seleccionar carpeta para exportar stems" };
        if (dialog.ShowDialog(this) != true) return;

        var inputs = _vm.Stems.Where(s => s.Channel is not null).Select(s => new StemMixInput(s.Channel!, s.Role, s.FileName)).ToList();
        var includeProcessing = _vm.CompareMode != "ORIG";
        ShowProgress("Exportando stems mezclados…", 0);
        _vm.Status = $"Exportando y verificando {inputs.Count} stems …";
        try
        {
            var list = await Task.Run(() => DeliveryExporter.ExportStems(
                inputs,
                dialog.FolderName,
                includeMixProcessing: includeProcessing,
                onProgress: (cur, total, name) => Dispatcher.Invoke(() =>
                    ShowProgress($"Exportando stem {cur}/{total}: {name}", 100.0 * cur / Math.Max(1, total)))));
            _vm.Status = $"{list.Count} stem(s) exportado(s) y verificado(s) en {dialog.FolderName}.";
        }
        catch (Exception ex)
        {
            _vm.Status = $"Error al exportar stems: {ex.Message}";
        }
        finally { HideProgress(); }
    }

    private async void DeliverAlternate_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.Stems.Count == 0) { _vm.Status = "Carga stems primero."; return; }
        if (sender is not MenuItem mi || !Enum.TryParse<AlternateVersion>(mi.Uid, out var version)) return;

        var dialog = new SaveFileDialog
        {
            Title = $"Entregar versión {version}",
            FileName = $"FreedomMastering_{version}.wav",
            Filter = "WAV 24-bit (TPDF dither)|*.wav",
        };
        if (dialog.ShowDialog(this) != true) return;

        var inputs = _vm.Stems.Where(s => s.Channel is not null).Select(s => new StemMixInput(s.Channel!, s.Role, s.FileName)).ToList();
        var targetLufs = _vm.Target.Lufs;
        var profile = _vm.Profile;
        var direction = _vm.Direction;
        var amount = _vm.EngineAmount / 100.0;
        var reference = _reference;

        _vm.Status = $"Renderizando entrega {version} ({targetLufs:0} LUFS) …";
        try
        {
            var verify = await Task.Run(() =>
            {
                var res = DeliveryExporter.RenderAlternateVersion(inputs, version, profile, direction, targetLufs, amount, reference);
                var ver = WavExporter.ExportAndVerify(res.Audio, dialog.FileName, WavBitDepth.Pcm24, applyDither: true);
                DeliveryExporter.WriteDeliveryReport(dialog.FileName, version.ToString(), targetLufs, ver.VerifiedMeasurements, string.Join("\n", res.Notes));
                return ver;
            });
            _vm.Status = $"Entrega {version} lista y verificada: {verify.VerifiedMeasurements.IntegratedLufs:0.0} LUFS, TP {verify.VerifiedMeasurements.TruePeakDbtp:0.00} dBTP (+ informe).";
        }
        catch (Exception ex)
        {
            _vm.Status = $"Error en entrega {version}: {ex.Message}";
            MessageBox.Show(this, ex.Message, $"Entrega {version}", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void CleanStems_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.Stems.Count == 0) { _vm.Status = "Carga stems primero."; return; }
        _vm.Status = "Limpiando stems (DC offset, HPF 25 Hz y compuerta suave −52 dBFS) …";
        var reports = new List<string>();

        foreach (var s in _vm.Stems.ToList())
        {
            if (s.Channel is null) continue;
            var (cleaned, rep) = await Task.Run(() => StemCleaner.Clean(s.Channel, s.FileName));
            s.Channel = cleaned;
            reports.Add($"• {rep.StemName}: DC {rep.RemovedDcOffsetDb:0.0} dBFS, silencios limpiados {rep.GatedPercent:0.0}%");
        }

        HideProgress();
        await RefreshEngineAsync();
        _vm.Status = $"Clean Stems completado en {reports.Count} pista(s) (no destructivo).";
        MessageBox.Show(this, "Limpieza no destructiva aplicada en memoria (archivos originales intactos):\n\n" + string.Join("\n", reports),
            "Clean Stems", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private async void PitchReport_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.Stems.Count == 0) { _vm.Status = "Carga stems primero."; return; }
        _vm.Status = "Analizando afinación (YIN f0) en cada stem …";

        var lines = await Task.Run(() =>
        {
            var list = new List<string>();
            foreach (var s in _vm.Stems.ToList())
            {
                if (s.Channel is null) continue;
                var r = PitchDetector.Analyze(s.Channel, s.FileName, s.Role);
                list.Add("• " + r.Summary);
            }
            return list;
        });

        _vm.Status = "Pitch Report completado.";
        MessageBox.Show(this, "REPORTE DE AFINACIÓN (A4 = 440 Hz):\n\n" + string.Join("\n", lines),
            "Pitch Report", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void CopyNotes_Click(object sender, RoutedEventArgs e)
    {
        Clipboard.SetText(_vm.EngineNotes);
        _vm.Status = "Engine Notes copiadas al portapapeles.";
    }

    private void AiSettings_Click(object sender, RoutedEventArgs e)
    {
        var win = new AiSettingsWindow(_aiConfig) { Owner = this };
        if (win.ShowDialog() == true)
        {
            _aiConfig = win.ResultConfig;
            UpdateEngineBadge();
            _vm.Status = $"Motor IA configurado: {_aiConfig.DisplayLabel}.";
        }
    }

    private void SaveSession_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_currentSessionPath)) { SaveSessionAs_Click(sender, e); return; }
        WriteSessionTo(_currentSessionPath);
    }

    private void SaveSessionAs_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Guardar sesión",
            FileName = "mi_sesion.fmsession",
            Filter = "Freedom Mastering Session (*.fmsession)|*.fmsession",
        };
        if (dialog.ShowDialog(this) != true) return;
        _currentSessionPath = dialog.FileName;
        WriteSessionTo(_currentSessionPath);
    }

    private SessionFileData BuildSessionSnapshot()
    {
        SyncOverridesFromEqView();
        return new SessionFileData(
            SchemaVersion: 2,
            SavedAt: DateTimeOffset.Now,
            Direction: _vm.Direction,
            Profile: _vm.Profile,
            TargetLufs: _vm.Target.Lufs,
            EngineAmount: _vm.EngineAmount,
            LoudnessMatch: _vm.LoudnessMatch,
            ReferencePath: _reference?.FilePath,
            EngineNotes: _vm.EngineNotes,
            Stems: _vm.Stems.Select(s => new SessionStemData(
                s.Path, s.Role, s.Kind, s.GainDb, s.Pan, s.Width, s.IsMuted, s.IsSolo,
                s.Channel?.UseRealtimeStrip ?? false,
                s.Channel?.UseRealtimeStrip == true ? s.Channel.RealtimeStrip.Current : null)).ToList(),
            HasManualEq: _hasManualEq,
            MasterOverrides: _masterOverrides,
            MasterTone: CurrentToneState(),
            CompareMode: _vm.CompareMode,
            LinkedSessionPath: _currentSessionPath);
    }

    private void AutoSaveSession()
    {
        if (!_initialized || _restoringSession) return;
        try
        {
            if (_vm.Stems.Count == 0)
            {
                if (File.Exists(SessionFile.AutosavePath)) File.Delete(SessionFile.AutosavePath);
                return;
            }
            SessionFile.Save(SessionFile.AutosavePath, BuildSessionSnapshot());
        }
        catch { }
    }

    private void UpdateWindowTitle()
    {
        Title = string.IsNullOrWhiteSpace(_currentSessionPath)
            ? "Freedom Mastering — AI Mixing & Mastering"
            : $"Freedom Mastering — {Path.GetFileNameWithoutExtension(_currentSessionPath)}";
    }

    private void RefreshRecentSessionsMenu()
    {
        if (RecentSessionsMenu is null) return;
        RecentSessionsMenu.Items.Clear();
        var recents = SessionFile.LoadRecentSessions();
        if (recents.Count == 0)
        {
            RecentSessionsMenu.Items.Add(new MenuItem { Header = "(Sin sesiones recientes)", IsEnabled = false });
            return;
        }
        var idx = 0;
        foreach (var path in recents)
        {
            var exists = File.Exists(path);
            var item = new MenuItem
            {
                Header = $"{++idx}. {Path.GetFileName(path)}" + (exists ? "" : " (no encontrado)"),
                ToolTip = path,
                IsEnabled = exists,
            };
            var captured = path;
            item.Click += (_, _) => OpenSessionFile(captured);
            RecentSessionsMenu.Items.Add(item);
        }
        RecentSessionsMenu.Items.Add(new Separator());
        var clearItem = new MenuItem { Header = "Limpiar lista" };
        clearItem.Click += (_, _) =>
        {
            SessionFile.ClearRecentSessions();
            RefreshRecentSessionsMenu();
            _vm.Status = "Lista de últimas sesiones limpiada.";
        };
        RecentSessionsMenu.Items.Add(clearItem);
    }

    private void WriteSessionTo(string path)
    {
        try
        {
            var data = BuildSessionSnapshot();
            SessionFile.Save(path, data);
            SessionFile.Save(SessionFile.AutosavePath, data);
            SessionFile.AddRecentSession(path);
            RefreshRecentSessionsMenu();
            UpdateWindowTitle();
            _vm.Status = $"Sesión guardada: {Path.GetFileName(path)} (auto-guardado activo).";
        }
        catch (Exception ex)
        {
            _vm.Status = $"Error al guardar sesión: {ex.Message}";
        }
    }

    private void OpenSession_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Abrir sesión",
            Filter = "Freedom Mastering Session (*.fmsession)|*.fmsession|Todos|*.*",
        };
        if (dialog.ShowDialog(this) == true) OpenSessionFile(dialog.FileName);
    }

    private async void OpenSessionFile(string sessionPath, bool isAutosave = false)
    {
        try
        {
            var data = SessionFile.Load(sessionPath);
            _restoringSession = true;
            try
            {
                NewSession();
                _currentSessionPath = isAutosave ? data.LinkedSessionPath : sessionPath;
                _vm.Direction = data.Direction;
                if (_vm.Profiles.Contains(data.Profile)) _vm.Profile = data.Profile;
                var matchTarget = _vm.Targets.FirstOrDefault(t => Math.Abs(t.Lufs - data.TargetLufs) < 0.1);
                if (matchTarget is not null) _vm.Target = matchTarget;
                _vm.EngineAmount = data.EngineAmount;
                _vm.LoudnessMatch = data.LoudnessMatch;
                _vm.EngineNotes = data.EngineNotes;

                var missing = new List<string>();
                _applyingAiFaders = true;
                try
                {
                    foreach (var st in data.Stems)
                    {
                        if (!File.Exists(st.SourcePath)) { missing.Add(Path.GetFileName(st.SourcePath)); continue; }
                        _vm.Status = $"Cargando stem: {Path.GetFileName(st.SourcePath)} …";
                        var ch = await Task.Run(() => StemDecoder.Load(st.SourcePath));
                        var vm = new StemViewModel(st.SourcePath, st.Role)
                        {
                            Channel = ch, Kind = st.Kind, GainDb = st.GainDb, Pan = st.Pan,
                            Width = st.Width, IsMuted = st.IsMuted, IsSolo = st.IsSolo,
                        };
                        vm.PropertyChanged += (_, args) =>
                        {
                            if (_applyingAiFaders) return;
                            if (args.PropertyName is nameof(StemViewModel.IsMuted) or nameof(StemViewModel.IsSolo))
                            {
                                vm.Apply();
                                UpdateSoloStatus();
                                return;
                            }
                            if (args.PropertyName is nameof(StemViewModel.GainDb) or nameof(StemViewModel.Pan) or nameof(StemViewModel.Width))
                            {
                                vm.Apply(); // 0 ms live
                            }
                        };
                        if (st.UseRealtimeStrip && st.VintageStrip is not null)
                        {
                            ch.RealtimeStrip.Update(st.VintageStrip);
                            ch.UseRealtimeStrip = true;
                        }
                        vm.Apply();
                        vm.RefreshFxLabel();
                        _vm.Stems.Add(vm);
                    }
                }
                finally { _applyingAiFaders = false; }

                // Restore Master EQ, Master Rack & Freedom Master Tone (v2 sessions)
                if (data.MasterOverrides is not null)
                {
                    _masterOverrides = data.MasterOverrides;
                    _hasManualEq = data.HasManualEq;
                    MasterEqView.SetBands(
                        _masterOverrides.LowHz, _masterOverrides.LowDb,
                        _masterOverrides.LowMidHz, _masterOverrides.LowMidDb,
                        _masterOverrides.PresenceHz, _masterOverrides.PresenceDb,
                        _masterOverrides.HighHz, _masterOverrides.HighDb);
                    UpdateMasterPluginButtons();
                }
                if (data.MasterTone is not null)
                {
                    _toneVoicing = data.MasterTone.Voicing;
                    ToneBypassBtn.IsChecked = !data.MasterTone.Enabled;
                    KnobSens.Value = data.MasterTone.SensitivityDb;
                    KnobLows.Value = data.MasterTone.LowsDb;
                    KnobMids.Value = data.MasterTone.MidsDb;
                    KnobHighs.Value = data.MasterTone.HighsDb;
                    KnobCompress.Value = data.MasterTone.Compress * 100.0;
                    KnobOutput.Value = data.MasterTone.OutputDb;
                }

                if (!string.IsNullOrWhiteSpace(data.ReferencePath) && File.Exists(data.ReferencePath))
                {
                    _reference = await Task.Run(() => ReferenceProfile.Load(data.ReferencePath));
                    RefButton.Content = $"◎  Ref: {_reference.DisplayName}";
                }

                HideProgress();
                await RefreshEngineAsync();

                // Restore Compare Mode (ORIG / MIX / MASTER)
                _vm.CompareMode = data.CompareMode is "MIX" or "MASTER" ? data.CompareMode : "ORIG";
                CmpOrig.IsChecked = _vm.CompareMode == "ORIG";
                CmpMix.IsChecked = _vm.CompareMode == "MIX";
                CmpMaster.IsChecked = _vm.CompareMode == "MASTER";
                PushRealtimeMasterParams();
                ApplyCompareMonitoring();

                if (!isAutosave)
                {
                    SessionFile.AddRecentSession(sessionPath);
                    RefreshRecentSessionsMenu();
                }
                UpdateWindowTitle();

                var label = isAutosave
                    ? "Última sesión restaurada automáticamente"
                    : $"Sesión cargada: {Path.GetFileName(sessionPath)}";
                _vm.Status = missing.Count == 0
                    ? $"{label} ({_vm.Stems.Count} stems)."
                    : $"{label} con {missing.Count} archivo(s) faltante(s): {string.Join(", ", missing)}.";
            }
            finally { _restoringSession = false; }
        }
        catch (Exception ex)
        {
            _restoringSession = false;
            _vm.Status = $"Error al abrir sesión: {ex.Message}";
            if (!isAutosave)
                MessageBox.Show(this, $"No se pudo abrir la sesión:\n{ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void SavePreset_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(PresetStore.PresetsDir);
        var dialog = new SaveFileDialog
        {
            Title = "Guardar Preset de Master",
            InitialDirectory = PresetStore.PresetsDir,
            FileName = "MiPresetMaster.fmpreset",
            Filter = "Freedom Master Preset (*.fmpreset)|*.fmpreset",
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            SyncOverridesFromEqView();
            var preset = new MasterPresetData(1, Path.GetFileNameWithoutExtension(dialog.FileName), _vm.Profile, _vm.Target.Lufs, _masterOverrides, CurrentToneState());
            PresetStore.Save(dialog.FileName, preset);
            _vm.Status = $"Preset guardado: {preset.Name}.fmpreset";
        }
        catch (Exception ex) { _vm.Status = $"Error al guardar preset: {ex.Message}"; }
    }

    private void LoadPreset_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(PresetStore.PresetsDir);
        var dialog = new OpenFileDialog
        {
            Title = "Cargar Preset de Master",
            InitialDirectory = PresetStore.PresetsDir,
            Filter = "Freedom Master Preset (*.fmpreset)|*.fmpreset|Todos|*.*",
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var p = PresetStore.Load(dialog.FileName);
            if (_vm.Profiles.Contains(p.Profile)) _vm.Profile = p.Profile;
            var t = _vm.Targets.FirstOrDefault(x => Math.Abs(x.Lufs - p.TargetLufs) < 0.1);
            if (t is not null) _vm.Target = t;

            _masterOverrides = p.MasterOverrides;
            _hasManualEq = true;
            MasterEqView.SetBands(
                _masterOverrides.LowHz, _masterOverrides.LowDb,
                _masterOverrides.LowMidHz, _masterOverrides.LowMidDb,
                _masterOverrides.PresenceHz, _masterOverrides.PresenceDb,
                _masterOverrides.HighHz, _masterOverrides.HighDb);
            UpdateMasterPluginButtons();

            _toneVoicing = p.MasterTone.Voicing;
            ToneBypassBtn.IsChecked = !p.MasterTone.Enabled;
            KnobSens.Value = p.MasterTone.SensitivityDb;
            KnobLows.Value = p.MasterTone.LowsDb;
            KnobMids.Value = p.MasterTone.MidsDb;
            KnobHighs.Value = p.MasterTone.HighsDb;
            KnobCompress.Value = p.MasterTone.Compress * 100.0;
            KnobOutput.Value = p.MasterTone.OutputDb;

            PushRealtimeMasterParams();
            _vm.Status = $"Preset cargado y aplicado en vivo: {p.Name}.";
        }
        catch (Exception ex) { _vm.Status = $"Error al cargar preset: {ex.Message}"; }
    }

    private void License_Click(object sender, RoutedEventArgs e)
    {
        var win = new LicenseWindow { Owner = this };
        win.ShowDialog();
        _vm.Status = win.CurrentStatus.IsLicensed
            ? $"Licencia activa: {win.CurrentStatus.Summary}"
            : "Modo evaluación — activa tu llave en Help → Licencia / Activar…";
    }

    private void About_Click(object sender, RoutedEventArgs e)
        => MessageBox.Show(this, "Freedom Mastering — mezcla y masterización con IA para Windows.\nMotor en tiempo real (0 ms), Freedom Vintage Series, paridad total en exportación WAV/MP3 y sesiones v2.", "Acerca de");

    private void Exit_Click(object sender, RoutedEventArgs e) => Close();

    private sealed class RelayCommand(Action action) : ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => action();
    }
}
