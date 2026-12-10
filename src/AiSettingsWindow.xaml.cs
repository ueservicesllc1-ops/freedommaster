using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FreedomMastering.AI;
using FreedomMastering.App.Services;

namespace FreedomMastering.App;

public partial class AiSettingsWindow : Window
{
    private static readonly (AiProviderKind Kind, string Label, string DefaultModel)[] Providers =
    [
        (AiProviderKind.BuiltInOffline, "Built-in Engine (100% Offline)", "Motor local sin internet"),
        (AiProviderKind.OpenAI, "OpenAI (BYO API Key)", "gpt-4o-mini"),
        (AiProviderKind.Anthropic, "Anthropic Claude (BYO API Key)", "claude-3-5-sonnet-latest"),
        (AiProviderKind.Gemini, "Google Gemini (BYO API Key)", "gemini-2.5-flash"),
        (AiProviderKind.OpenAICompatible, "OpenAI-Compatible / Ollama / Local", "llama3.1"),
    ];

    private bool _syncingKey;
    public AiEngineConfig ResultConfig { get; private set; }

    public AiSettingsWindow(AiEngineConfig current)
    {
        InitializeComponent();
        ResultConfig = current;

        ProviderBox.ItemsSource = Providers.Select(p => p.Label).ToList();
        var idx = Array.FindIndex(Providers, p => p.Kind == current.Provider);
        ProviderBox.SelectedIndex = idx >= 0 ? idx : 0;

        ModelBox.Text = current.Model;
        BaseUrlBox.Text = string.IsNullOrWhiteSpace(current.BaseUrl) ? "http://localhost:11434/v1" : current.BaseUrl;

        var savedKey = AiSettingsStore.LoadApiKey();
        _syncingKey = true;
        ApiKeyBox.Password = savedKey;
        ApiKeyPlainBox.Text = savedKey;
        _syncingKey = false;

        UpdateFieldStates();
    }

    private AiProviderKind SelectedProvider
        => ProviderBox.SelectedIndex >= 0 ? Providers[ProviderBox.SelectedIndex].Kind : AiProviderKind.BuiltInOffline;

    private string CurrentKey => ShowKeyBtn.IsChecked == true ? ApiKeyPlainBox.Text.Trim() : ApiKeyBox.Password.Trim();

    private AiEngineConfig BuildConfig() => new(
        Provider: SelectedProvider,
        Model: ModelBox.Text.Trim(),
        BaseUrl: BaseUrlBox.Text.Trim(),
        TimeoutSeconds: 30);

    private void Provider_Changed(object sender, SelectionChangedEventArgs e) => UpdateFieldStates();

    private void UpdateFieldStates()
    {
        if (ModelHint is null || BaseUrlPanel is null || ApiKeyPanel is null) return;
        var kind = SelectedProvider;
        var isRemote = kind != AiProviderKind.BuiltInOffline;
        var info = Providers.First(p => p.Kind == kind);

        ModelHint.Text = isRemote ? $"Recomendado: {info.DefaultModel}" : "Offline (no requiere API key)";
        ModelBox.IsEnabled = isRemote;
        BaseUrlPanel.Visibility = kind == AiProviderKind.OpenAICompatible ? Visibility.Visible : Visibility.Collapsed;
        ApiKeyPanel.Visibility = isRemote ? Visibility.Visible : Visibility.Collapsed;
        TestButton.IsEnabled = isRemote;
    }

    private void ApiKeyBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_syncingKey) return;
        _syncingKey = true;
        ApiKeyPlainBox.Text = ApiKeyBox.Password;
        _syncingKey = false;
    }

    private void ApiKeyPlainBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_syncingKey) return;
        _syncingKey = true;
        ApiKeyBox.Password = ApiKeyPlainBox.Text;
        _syncingKey = false;
    }

    private void ShowKey_Changed(object sender, RoutedEventArgs e)
    {
        var show = ShowKeyBtn.IsChecked == true;
        ApiKeyPlainBox.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        ApiKeyBox.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        ShowKeyBtn.Content = show ? "Ocultar" : "Ver";
    }

    private void PasteKey_Click(object sender, RoutedEventArgs e)
    {
        if (!Clipboard.ContainsText()) return;
        var text = Clipboard.GetText().Trim();
        _syncingKey = true;
        ApiKeyBox.Password = text;
        ApiKeyPlainBox.Text = text;
        _syncingKey = false;
        TestStatus.Foreground = (Brush)Application.Current.Resources["MutedBrush"];
        TestStatus.Text = "API key pegada. Pulsa “Test Connection” para verificarla o “Save” para guardarla cifrada.";
    }

    private async void Test_Click(object sender, RoutedEventArgs e)
    {
        var cfg = BuildConfig();
        TestButton.IsEnabled = false;
        TestStatus.Foreground = (Brush)Application.Current.Resources["AccentBrush"];
        TestStatus.Text = $"Probando conexión con {cfg.Provider} ({cfg.EffectiveModel}) …";
        try
        {
            var msg = await LlmAudioPlanner.TestConnectionAsync(cfg, CurrentKey);
            TestStatus.Foreground = new SolidColorBrush(Color.FromRgb(0x5F, 0xD4, 0x83));
            TestStatus.Text = "✓ " + msg;
        }
        catch (Exception ex)
        {
            TestStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xE8, 0x62, 0x58));
            TestStatus.Text = $"✕ Error: {ex.Message}";
        }
        finally
        {
            TestButton.IsEnabled = SelectedProvider != AiProviderKind.BuiltInOffline;
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        ResultConfig = BuildConfig();
        AiSettingsStore.SaveConfig(ResultConfig);
        AiSettingsStore.SaveApiKey(CurrentKey);
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
