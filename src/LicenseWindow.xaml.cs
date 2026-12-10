using System.Windows;
using System.Windows.Media;
using FreedomMastering.App.Services;

namespace FreedomMastering.App;

public partial class LicenseWindow : Window
{
    public LicenseStatus CurrentStatus { get; private set; }

    public LicenseWindow()
    {
        InitializeComponent();
        CurrentStatus = LicenseManager.LoadLocalStatus();
        ServerUrlBox.Text = CurrentStatus.ServerUrl;
        if (CurrentStatus.Payload is not null)
            KeyBox.Text = CurrentStatus.Payload.LicenseKey;
        RefreshUi();
    }

    private void RefreshUi()
    {
        var mid = LicenseManager.GetMachineId();
        MachineIdText.Text = $"Hardware ID de esta PC ({Environment.MachineName}): {mid[..16]}…";

        if (CurrentStatus.IsLicensed && CurrentStatus.Payload is not null)
        {
            StatusTitle.Text = $"✓  LICENCIA PRO ACTIVA ({CurrentStatus.ActiveDevices}/{CurrentStatus.MaxDevices} equipos)";
            StatusTitle.Foreground = new SolidColorBrush(Color.FromRgb(0x4C, 0xD9, 0x64));
            StatusSub.Text = $"Registrada a: {CurrentStatus.Payload.Email} · Plan {CurrentStatus.Payload.Plan} · Válida offline hasta {CurrentStatus.Payload.ValidUntilUtc.ToLocalTime():dd/MM/yyyy}";
            DeactivateBtn.IsEnabled = true;
        }
        else
        {
            StatusTitle.Text = "Licencia no activada";
            StatusTitle.Foreground = new SolidColorBrush(Color.FromRgb(0xF5, 0xA6, 0x23));
            StatusSub.Text = "Ingresa la llave que recibiste al pagar con Stripe para activar esta computadora (hasta 2 PCs por licencia).";
            DeactivateBtn.IsEnabled = false;
        }
    }

    private void Paste_Click(object sender, RoutedEventArgs e)
    {
        if (Clipboard.ContainsText())
            KeyBox.Text = Clipboard.GetText().Trim().ToUpperInvariant();
    }

    private async void Activate_Click(object sender, RoutedEventArgs e)
    {
        var key = KeyBox.Text.Trim();
        var url = ServerUrlBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(key))
        {
            FeedbackText.Text = "Ingresa tu llave de licencia (formato FM-XXXX-XXXX-XXXX-XXXX).";
            return;
        }

        ActivateBtn.IsEnabled = false;
        FeedbackText.Foreground = new SolidColorBrush(Color.FromRgb(0xF5, 0xA6, 0x23));
        FeedbackText.Text = "Validando llave y registrando Hardware ID en el servidor…";
        try
        {
            var (ok, msg, status) = await LicenseManager.ActivateAsync(url, key);
            CurrentStatus = status;
            FeedbackText.Foreground = ok
                ? new SolidColorBrush(Color.FromRgb(0x4C, 0xD9, 0x64))
                : new SolidColorBrush(Color.FromRgb(0xF0, 0x6B, 0x62));
            FeedbackText.Text = msg;
            RefreshUi();
        }
        catch (Exception ex)
        {
            FeedbackText.Foreground = new SolidColorBrush(Color.FromRgb(0xF0, 0x6B, 0x62));
            FeedbackText.Text = $"No se pudo conectar al servidor de licencias: {ex.Message}";
        }
        finally
        {
            ActivateBtn.IsEnabled = true;
        }
    }

    private async void Deactivate_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "¿Desactivar la licencia en esta computadora para liberar el cupo?", "Desactivar PC",
            MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

        DeactivateBtn.IsEnabled = false;
        var (_, msg) = await LicenseManager.DeactivateAsync();
        CurrentStatus = LicenseManager.LoadLocalStatus();
        FeedbackText.Foreground = new SolidColorBrush(Color.FromRgb(0xF5, 0xA6, 0x23));
        FeedbackText.Text = msg;
        RefreshUi();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
