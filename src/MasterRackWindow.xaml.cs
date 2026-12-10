using System.Windows;
using FreedomMastering.Audio.Dsp;

namespace FreedomMastering.App;

public partial class MasterRackWindow : Window
{
    private readonly MasterManualOverrides _base;
    private bool _loading = true;

    public MasterManualOverrides Result { get; private set; }

    public MasterRackWindow(MasterManualOverrides current)
    {
        InitializeComponent();
        _base = current;
        Result = current;

        DeEsserCheck.IsChecked = current.EnableDeEsser;
        DeEsserSlider.Value = current.DeEsserAmount * 100.0;
        MultibandCheck.IsChecked = current.EnableMultiband;
        MultibandSlider.Value = current.MultibandStrength * 100.0;
        LimiterCheck.IsChecked = current.EnableLimiter;
        CeilingSlider.Value = current.CustomCeilingDbtp ?? -1.0;

        _loading = false;
        UpdateLabels();
    }

    private void Val_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) => UpdateLabels();

    private void UpdateLabels()
    {
        if (_loading) return;
        DeEsserVal.Text = $"{DeEsserSlider.Value:0}%";
        MultibandVal.Text = $"{MultibandSlider.Value:0}%";
        CeilingVal.Text = $"{CeilingSlider.Value:0.0} dBTP";
    }

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        Result = _base with
        {
            EnableDeEsser = DeEsserCheck.IsChecked == true,
            DeEsserAmount = Math.Round(DeEsserSlider.Value / 100.0, 2),
            EnableMultiband = MultibandCheck.IsChecked == true,
            MultibandStrength = Math.Round(MultibandSlider.Value / 100.0, 2),
            EnableLimiter = LimiterCheck.IsChecked == true,
            CustomCeilingDbtp = Math.Round(CeilingSlider.Value, 1),
        };
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
