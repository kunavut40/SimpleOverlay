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
    private readonly Action<bool> _onTriggerCharacterAnim;
    private readonly Func<UpdateCheckResult, IProgress<string>, Task<(bool Ok, string Message)>> _onInstallUpdate;

    private UpdateCheckResult? _pendingRelease;
    private bool _isUpdating;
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
        Action onResetDefaults,
        Action<bool> onTriggerCharacterAnim,
        Func<UpdateCheckResult, IProgress<string>, Task<(bool Ok, string Message)>> onInstallUpdate,
        UpdateCheckResult? initialUpdateResult = null)
    {
        _loading = true;
        _settings = settings;
        _onSettingsChanged = onSettingsChanged;
        _onSnapCorner = onSnapCorner;
        _onToggleMoveMode = onToggleMoveMode;
        _onResetDefaults = onResetDefaults;
        _onTriggerCharacterAnim = onTriggerCharacterAnim;
        _onInstallUpdate = onInstallUpdate;
        _pendingRelease = initialUpdateResult;

        InitializeComponent();
        TxtAppVersion.Text = UpdateService.GetCurrentVersionString();
        SyncFromSettings();

        if (_pendingRelease != null)
        {
            ApplyUpdateCheckUi(_pendingRelease);
        }
    }

    public void SyncFromSettings()
    {
        _loading = true;
        try
        {
            SliderOpacity.Value = Math.Round(_settings.BackgroundOpacity * 100);
            TxtOpacityVal.Text = $"{Math.Round(_settings.BackgroundOpacity * 100)}%";

            SliderTextOpacity.Value = Math.Round(_settings.TextOpacity * 100);
            TxtTextOpacityVal.Text = $"{Math.Round(_settings.TextOpacity * 100)}%";

            SliderScale.Value = Math.Round(_settings.Scale * 100);
            TxtScaleVal.Text = $"{Math.Round(_settings.Scale * 100)}%";

            ChkTextOutline.IsChecked = _settings.TextOutlineShadow;
            ChkTopEdgeFit.IsChecked = _settings.TopEdgeFit;
            ChkEdgeSnap.IsChecked = _settings.EdgeSnapEnabled;

            ChkShowGraph.IsChecked = _settings.ShowFrametimeGraph;
            ChkShowCoresGraph.IsChecked = _settings.ShowCoresGraph;
            ChkShowPower.IsChecked = _settings.ShowPower;
            ChkShowClock.IsChecked = _settings.ShowClock;
            ChkShowMem.IsChecked = _settings.ShowMemorySection;
            ChkShowCharacter.IsChecked = _settings.ShowBottomCharacter;

            ChkThermalColors.IsChecked = _settings.ThermalAlertColors;
            ChkAutoCheckUpd.IsChecked = _settings.AutoCheckUpdates;
            ChkAutoInstallUpd.IsChecked = _settings.AutoInstallUpdates;
            ChkAutoStart.IsChecked = SettingsService.IsAutoStartEnabled();

            RefreshHighlights();
        }
        finally
        {
            _loading = false;
        }
    }

    public void TriggerUpdateCheckFromExternal()
    {
        _ = CheckUpdatesAsync();
    }

    private void RefreshHighlights()
    {
        SetActive(BtnLayoutPill, _settings.LayoutMode == HudLayoutMode.MicroPill);
        SetActive(BtnLayoutHud, _settings.LayoutMode != HudLayoutMode.MicroPill);

        SetActive(BtnThemeClassic, _settings.Theme == HudTheme.Classic);
        SetActive(BtnThemeOrange, _settings.Theme == HudTheme.AfterburnerOrange);
        SetActive(BtnThemeCyan, _settings.Theme == HudTheme.RivaCyan);
        SetActive(BtnThemeGreen, _settings.Theme == HudTheme.MatrixGreen);
        SetActive(BtnThemeYellow, _settings.Theme == HudTheme.FrapsYellow);
        SetActive(BtnThemeWhite, _settings.Theme == HudTheme.PureWhite);

        SetActive(BtnFontSharp, _settings.CrispTextMode);
        SetActive(BtnFontSmooth, !_settings.CrispTextMode);

        SetActive(BtnCorner0, _settings.CornerRadius <= 1);
        SetActive(BtnCorner6, _settings.CornerRadius > 1 && _settings.CornerRadius <= 8);
        SetActive(BtnCorner12, _settings.CornerRadius > 8);

        SetActive(BtnPoll250, _settings.PollingIntervalMs == 250);
        SetActive(BtnPoll500, _settings.PollingIntervalMs == 500);
        SetActive(BtnPoll1000, _settings.PollingIntervalMs == 1000);

        SetActive(BtnCharPsyduck, _settings.SelectedCharacter == OverlayCharacter.PsyduckXmas);
        SetActive(BtnCharGreymon, _settings.SelectedCharacter == OverlayCharacter.Greymon);
        SetActive(BtnCharCubone, _settings.SelectedCharacter == OverlayCharacter.Cubone);
        SetActive(BtnCharSnorlax, _settings.SelectedCharacter == OverlayCharacter.SnorlaxXmas);
    }

    private static void SetActive(System.Windows.Controls.Button btn, bool active)
    {
        btn.Background = active ? ActiveBg : InactiveBg;
        btn.BorderBrush = active ? ActiveBorder : InactiveBorder;
    }

    private void ApplyAndNotify(bool animateCharacter = false, bool reverseDirection = false)
    {
        if (_loading || !IsInitialized) return;
        RefreshHighlights();
        _onSettingsChanged();
        if (animateCharacter) _onTriggerCharacterAnim(reverseDirection);
    }

    // Layout Presets
    private void BtnLayoutPill_Click(object sender, RoutedEventArgs e) { _settings.LayoutMode = HudLayoutMode.MicroPill; ApplyAndNotify(); }
    private void BtnLayoutHud_Click(object sender, RoutedEventArgs e) { _settings.LayoutMode = HudLayoutMode.CompactHud; ApplyAndNotify(); }

    // 6 MSI Afterburner Text Color Themes
    private void BtnThemeClassic_Click(object sender, RoutedEventArgs e) { _settings.Theme = HudTheme.Classic; ApplyAndNotify(true, reverseDirection: true); }
    private void BtnThemeOrange_Click(object sender, RoutedEventArgs e) { _settings.Theme = HudTheme.AfterburnerOrange; ApplyAndNotify(true, reverseDirection: true); }
    private void BtnThemeCyan_Click(object sender, RoutedEventArgs e) { _settings.Theme = HudTheme.RivaCyan; ApplyAndNotify(true, reverseDirection: true); }
    private void BtnThemeGreen_Click(object sender, RoutedEventArgs e) { _settings.Theme = HudTheme.MatrixGreen; ApplyAndNotify(true, reverseDirection: true); }
    private void BtnThemeYellow_Click(object sender, RoutedEventArgs e) { _settings.Theme = HudTheme.FrapsYellow; ApplyAndNotify(true, reverseDirection: true); }
    private void BtnThemeWhite_Click(object sender, RoutedEventArgs e) { _settings.Theme = HudTheme.PureWhite; ApplyAndNotify(true, reverseDirection: true); }

    private void SliderOpacity_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || !IsInitialized || TxtOpacityVal == null) return;
        _settings.BackgroundOpacity = Math.Clamp(e.NewValue / 100.0, 0.0, 0.90);
        TxtOpacityVal.Text = $"{Math.Round(e.NewValue)}%";
        ApplyAndNotify();
    }

    private void SliderTextOpacity_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || !IsInitialized || TxtTextOpacityVal == null) return;
        _settings.TextOpacity = Math.Clamp(e.NewValue / 100.0, 0.40, 1.00);
        TxtTextOpacityVal.Text = $"{Math.Round(e.NewValue)}%";
        ApplyAndNotify();
    }

    private void SliderScale_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || !IsInitialized || TxtScaleVal == null) return;
        _settings.Scale = Math.Clamp(e.NewValue / 100.0, 0.70, 1.40);
        TxtScaleVal.Text = $"{Math.Round(e.NewValue)}%";
        ApplyAndNotify();
    }

    private void BtnFontSharp_Click(object sender, RoutedEventArgs e) { _settings.CrispTextMode = true; ApplyAndNotify(); }
    private void BtnFontSmooth_Click(object sender, RoutedEventArgs e) { _settings.CrispTextMode = false; ApplyAndNotify(); }

    private void BtnCorner0_Click(object sender, RoutedEventArgs e) { _settings.CornerRadius = 0; ApplyAndNotify(); }
    private void BtnCorner6_Click(object sender, RoutedEventArgs e) { _settings.CornerRadius = 6; ApplyAndNotify(); }
    private void BtnCorner12_Click(object sender, RoutedEventArgs e) { _settings.CornerRadius = 12; ApplyAndNotify(); }

    private void BtnPosTopLeft_Click(object sender, RoutedEventArgs e) => _onSnapCorner(OverlayCorner.TopLeft);
    private void BtnPosTopCenter_Click(object sender, RoutedEventArgs e) => _onSnapCorner(OverlayCorner.TopCenter);
    private void BtnPosTopRight_Click(object sender, RoutedEventArgs e) => _onSnapCorner(OverlayCorner.TopRight);
    private void BtnPosBottomLeft_Click(object sender, RoutedEventArgs e) => _onSnapCorner(OverlayCorner.BottomLeft);
    private void BtnPosBottomRight_Click(object sender, RoutedEventArgs e) => _onSnapCorner(OverlayCorner.BottomRight);
    private void BtnToggleMoveMode_Click(object sender, RoutedEventArgs e) => _onToggleMoveMode();

    private void BtnPoll250_Click(object sender, RoutedEventArgs e) { _settings.PollingIntervalMs = 250; ApplyAndNotify(); }
    private void BtnPoll500_Click(object sender, RoutedEventArgs e) { _settings.PollingIntervalMs = 500; ApplyAndNotify(); }
    private void BtnPoll1000_Click(object sender, RoutedEventArgs e) { _settings.PollingIntervalMs = 1000; ApplyAndNotify(); }

    private void BtnCharPsyduck_Click(object sender, RoutedEventArgs e) { _settings.SelectedCharacter = OverlayCharacter.PsyduckXmas; ApplyAndNotify(true, reverseDirection: false); }
    private void BtnCharGreymon_Click(object sender, RoutedEventArgs e) { _settings.SelectedCharacter = OverlayCharacter.Greymon; ApplyAndNotify(true, reverseDirection: false); }
    private void BtnCharCubone_Click(object sender, RoutedEventArgs e) { _settings.SelectedCharacter = OverlayCharacter.Cubone; ApplyAndNotify(true, reverseDirection: false); }
    private void BtnCharSnorlax_Click(object sender, RoutedEventArgs e) { _settings.SelectedCharacter = OverlayCharacter.SnorlaxXmas; ApplyAndNotify(true, reverseDirection: false); }

    private void OptionChanged(object sender, RoutedEventArgs e)
    {
        if (_loading || !IsInitialized) return;
        bool turnedOnChar = !_settings.ShowBottomCharacter && ChkShowCharacter.IsChecked == true;
        bool turnedOnTopFit = !_settings.TopEdgeFit && ChkTopEdgeFit.IsChecked == true;

        _settings.TextOutlineShadow = ChkTextOutline.IsChecked == true;
        _settings.TopEdgeFit = ChkTopEdgeFit.IsChecked == true;
        _settings.EdgeSnapEnabled = ChkEdgeSnap.IsChecked == true;
        _settings.ShowFrametimeGraph = ChkShowGraph.IsChecked == true;
        _settings.ShowCoresGraph = ChkShowCoresGraph.IsChecked == true;
        _settings.ShowPower = ChkShowPower.IsChecked == true;
        _settings.ShowClock = ChkShowClock.IsChecked == true;
        _settings.ShowMemorySection = ChkShowMem.IsChecked == true;
        _settings.ShowBottomCharacter = ChkShowCharacter.IsChecked == true;
        _settings.ThermalAlertColors = ChkThermalColors.IsChecked == true;
        _settings.AutoCheckUpdates = ChkAutoCheckUpd.IsChecked == true;
        _settings.AutoInstallUpdates = ChkAutoInstallUpd.IsChecked == true;

        if (turnedOnTopFit)
        {
            _onSnapCorner(_settings.Corner is OverlayCorner.TopCenter or OverlayCorner.TopRight
                ? _settings.Corner
                : OverlayCorner.TopLeft);
            return;
        }

        ApplyAndNotify(turnedOnChar);
    }

    private void ChkAutoStart_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading || !IsInitialized) return;
        SettingsService.SetAutoStart(ChkAutoStart.IsChecked == true);
    }

    private async void BtnCheckUpdate_Click(object sender, RoutedEventArgs e)
    {
        await CheckUpdatesAsync();
    }

    private async Task CheckUpdatesAsync()
    {
        if (_isUpdating) return;
        _isUpdating = true;
        BtnCheckUpdate.IsEnabled = false;
        BtnInstallUpdate.Visibility = Visibility.Collapsed;
        TxtUpdateStatus.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(148, 163, 184));
        TxtUpdateStatus.Text = "กำลังตรวจสอบเวอร์ชันล่าสุดจาก GitHub...";

        try
        {
            var res = await UpdateService.CheckForUpdatesAsync();
            _pendingRelease = res;
            ApplyUpdateCheckUi(res);
            if (res.Success && res.UpdateAvailable)
            {
                _onTriggerCharacterAnim(true);
            }
        }
        finally
        {
            BtnCheckUpdate.IsEnabled = true;
            _isUpdating = false;
        }
    }

    private void ApplyUpdateCheckUi(UpdateCheckResult res)
    {
        if (!res.Success)
        {
            TxtUpdateStatus.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(248, 113, 113));
            TxtUpdateStatus.Text = $"ตรวจสอบไม่สำเร็จ: {res.ErrorMessage}";
            BtnInstallUpdate.Visibility = Visibility.Collapsed;
            return;
        }

        if (res.UpdateAvailable)
        {
            TxtUpdateStatus.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(52, 211, 153));
            TxtUpdateStatus.Text = $"พบเวอร์ชันใหม่ {res.LatestVersion} (ปัจจุบัน {res.CurrentVersion})";
            BtnInstallUpdate.Content = $"อัปเดตเป็น {res.LatestVersion}";
            BtnInstallUpdate.Visibility = Visibility.Visible;
        }
        else
        {
            TxtUpdateStatus.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(56, 189, 248));
            TxtUpdateStatus.Text = $"คุณใช้งานเวอร์ชันล่าสุดแล้ว ({res.CurrentVersion})";
            BtnInstallUpdate.Visibility = Visibility.Collapsed;
        }
    }

    private async void BtnInstallUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (_isUpdating || _pendingRelease == null || !_pendingRelease.UpdateAvailable) return;

        _isUpdating = true;
        BtnCheckUpdate.IsEnabled = false;
        BtnInstallUpdate.IsEnabled = false;
        _onTriggerCharacterAnim(true);

        var progress = new Progress<string>(msg =>
        {
            TxtUpdateStatus.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(56, 189, 248));
            TxtUpdateStatus.Text = msg;
        });

        try
        {
            var (ok, msg) = await _onInstallUpdate(_pendingRelease, progress);
            if (!ok)
            {
                TxtUpdateStatus.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(248, 113, 113));
                TxtUpdateStatus.Text = msg;
                BtnCheckUpdate.IsEnabled = true;
                BtnInstallUpdate.IsEnabled = true;
            }
        }
        finally
        {
            _isUpdating = false;
        }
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
