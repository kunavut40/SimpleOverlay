using System.Windows;
using System.Windows.Media;
using SimpleOverlay.Services;

namespace SimpleOverlay;

public partial class SettingsWindow : Window
{
    private readonly HudSettings _settings;
    private readonly Action _onSettingsChanged;
    private readonly Action<OverlayCorner> _onSnapCorner;
    private readonly Action _onToggleMoveMode;
    private readonly Action _onResetDefaults;

    // Must start true so XAML Slider/CheckBox initialization events during InitializeComponent() are ignored
    private bool _loading = true;

    private static readonly SolidColorBrush ActiveBg = new(System.Windows.Media.Color.FromRgb(14, 165, 233));
    private static readonly SolidColorBrush ActiveBorder = new(System.Windows.Media.Color.FromRgb(56, 189, 248));
    private static readonly SolidColorBrush InactiveBg = new(System.Windows.Media.Color.FromRgb(34, 41, 56));
    private static readonly SolidColorBrush InactiveBorder = new(System.Windows.Media.Color.FromArgb(42, 255, 255, 255));

    public SettingsWindow(
        HudSettings settings,
        Action onSettingsChanged,
        Action<OverlayCorner> onSnapCorner,
        Action onToggleMoveMode,
        Action onResetDefaults)
    {
        _loading = true;
        _settings = settings;
        _onSettingsChanged = onSettingsChanged;
        _onSnapCorner = onSnapCorner;
        _onToggleMoveMode = onToggleMoveMode;
        _onResetDefaults = onResetDefaults;

        InitializeComponent();
        SyncFromSettings();
    }

    public void SyncFromSettings()
    {
        _loading = true;
        try
        {
            SliderOpacity.Value = Math.Round(_settings.BackgroundOpacity * 100);
            TxtOpacityVal.Text = $"{Math.Round(_settings.BackgroundOpacity * 100)}%";

            SliderScale.Value = Math.Round(_settings.Scale * 100);
            TxtScaleVal.Text = $"{Math.Round(_settings.Scale * 100)}%";

            ChkEdgeSnap.IsChecked = _settings.EdgeSnapEnabled;
            ChkShowFps.IsChecked = _settings.ShowFpsSection;
            ChkShowGraph.IsChecked = _settings.ShowFrametimeGraph;
            ChkShowGpu.IsChecked = _settings.ShowGpuSection;
            ChkShowMem.IsChecked = _settings.ShowMemorySection;
            ChkShowPerCore.IsChecked = _settings.ShowPerCoreSection;
            ChkShowFooter.IsChecked = _settings.ShowFooterHint;
            ChkThermalColors.IsChecked = _settings.ThermalAlertColors;
            ChkAutoStart.IsChecked = SettingsService.IsAutoStartEnabled();

            RefreshHighlights();
        }
        finally
        {
            _loading = false;
        }
    }

    private void RefreshHighlights()
    {
        SetActive(BtnThemeBlack, _settings.Theme == HudTheme.Black);
        SetActive(BtnThemeGray, _settings.Theme == HudTheme.Gray);
        SetActive(BtnThemeWhite, _settings.Theme == HudTheme.White);
        SetActive(BtnThemeMidnight, _settings.Theme == HudTheme.Midnight);
        SetActive(BtnThemeCyber, _settings.Theme == HudTheme.Cyber);
        SetActive(BtnThemeEmerald, _settings.Theme == HudTheme.Emerald);

        SetActive(BtnCorner0, _settings.CornerRadius <= 1);
        SetActive(BtnCorner4, _settings.CornerRadius > 1 && _settings.CornerRadius <= 6);
        SetActive(BtnCorner10, _settings.CornerRadius > 6);

        SetActive(BtnPoll250, _settings.PollingIntervalMs == 250);
        SetActive(BtnPoll500, _settings.PollingIntervalMs == 500);
        SetActive(BtnPoll1000, _settings.PollingIntervalMs == 1000);
    }

    private static void SetActive(System.Windows.Controls.Button btn, bool active)
    {
        btn.Background = active ? ActiveBg : InactiveBg;
        btn.BorderBrush = active ? ActiveBorder : InactiveBorder;
    }

    private void ApplyAndNotify()
    {
        if (_loading || !IsInitialized) return;
        RefreshHighlights();
        _onSettingsChanged();
    }

    private void BtnThemeBlack_Click(object sender, RoutedEventArgs e) { _settings.Theme = HudTheme.Black; ApplyAndNotify(); }
    private void BtnThemeGray_Click(object sender, RoutedEventArgs e) { _settings.Theme = HudTheme.Gray; ApplyAndNotify(); }
    private void BtnThemeWhite_Click(object sender, RoutedEventArgs e) { _settings.Theme = HudTheme.White; ApplyAndNotify(); }
    private void BtnThemeMidnight_Click(object sender, RoutedEventArgs e) { _settings.Theme = HudTheme.Midnight; ApplyAndNotify(); }
    private void BtnThemeCyber_Click(object sender, RoutedEventArgs e) { _settings.Theme = HudTheme.Cyber; ApplyAndNotify(); }
    private void BtnThemeEmerald_Click(object sender, RoutedEventArgs e) { _settings.Theme = HudTheme.Emerald; ApplyAndNotify(); }

    private void SliderOpacity_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || !IsInitialized || TxtOpacityVal == null) return;
        _settings.BackgroundOpacity = Math.Clamp(e.NewValue / 100.0, 0.25, 1.0);
        TxtOpacityVal.Text = $"{Math.Round(e.NewValue)}%";
        ApplyAndNotify();
    }

    private void SliderScale_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || !IsInitialized || TxtScaleVal == null) return;
        _settings.Scale = Math.Clamp(e.NewValue / 100.0, 0.70, 1.40);
        TxtScaleVal.Text = $"{Math.Round(e.NewValue)}%";
        ApplyAndNotify();
    }

    private void BtnCorner0_Click(object sender, RoutedEventArgs e) { _settings.CornerRadius = 0; ApplyAndNotify(); }
    private void BtnCorner4_Click(object sender, RoutedEventArgs e) { _settings.CornerRadius = 4; ApplyAndNotify(); }
    private void BtnCorner10_Click(object sender, RoutedEventArgs e) { _settings.CornerRadius = 10; ApplyAndNotify(); }

    private void BtnPosTopLeft_Click(object sender, RoutedEventArgs e) => _onSnapCorner(OverlayCorner.TopLeft);
    private void BtnPosTopRight_Click(object sender, RoutedEventArgs e) => _onSnapCorner(OverlayCorner.TopRight);
    private void BtnPosBottomLeft_Click(object sender, RoutedEventArgs e) => _onSnapCorner(OverlayCorner.BottomLeft);
    private void BtnPosBottomRight_Click(object sender, RoutedEventArgs e) => _onSnapCorner(OverlayCorner.BottomRight);
    private void BtnToggleMoveMode_Click(object sender, RoutedEventArgs e) => _onToggleMoveMode();

    private void BtnPoll250_Click(object sender, RoutedEventArgs e) { _settings.PollingIntervalMs = 250; ApplyAndNotify(); }
    private void BtnPoll500_Click(object sender, RoutedEventArgs e) { _settings.PollingIntervalMs = 500; ApplyAndNotify(); }
    private void BtnPoll1000_Click(object sender, RoutedEventArgs e) { _settings.PollingIntervalMs = 1000; ApplyAndNotify(); }

    private void OptionChanged(object sender, RoutedEventArgs e)
    {
        if (_loading || !IsInitialized) return;
        _settings.EdgeSnapEnabled = ChkEdgeSnap.IsChecked == true;
        _settings.ShowFpsSection = ChkShowFps.IsChecked == true;
        _settings.ShowFrametimeGraph = ChkShowGraph.IsChecked == true;
        _settings.ShowGpuSection = ChkShowGpu.IsChecked == true;
        _settings.ShowMemorySection = ChkShowMem.IsChecked == true;
        _settings.ShowPerCoreSection = ChkShowPerCore.IsChecked == true;
        _settings.ShowFooterHint = ChkShowFooter.IsChecked == true;
        _settings.ThermalAlertColors = ChkThermalColors.IsChecked == true;
        ApplyAndNotify();
    }

    private void ChkAutoStart_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading || !IsInitialized) return;
        SettingsService.SetAutoStart(ChkAutoStart.IsChecked == true);
    }

    private void BtnReset_Click(object sender, RoutedEventArgs e)
    {
        _onResetDefaults();
        SyncFromSettings();
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
