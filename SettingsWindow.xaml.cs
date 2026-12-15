using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using SimpleOverlay.Services;

namespace SimpleOverlay;

public partial class SettingsWindow : Window
{
    private readonly record struct ThemeOption(HudTheme Theme, string Label, string C1, string C2, string C3, string C4);

    private static readonly ThemeOption[] ThemeOptions =
    {
        new(HudTheme.Classic,     "Classic",      "#38BDF8", "#FF9F43", "#93A3FF", "#2DD4BF"),
        new(HudTheme.MsiPro,      "MSI Pro",      "#FFD60A", "#FF6B1A", "#38BDF8", "#A3E635"),
        new(HudTheme.CyberNeon,   "Cyber Neon",   "#00F0FF", "#FF2E97", "#FCEE0A", "#C084FC"),
        new(HudTheme.Tactical,    "Tactical",     "#4ADE80", "#FACC15", "#38BDF8", "#FB7185"),
        new(HudTheme.CrimsonRog,  "Crimson ROG",  "#FF4D6D", "#FFB703", "#4CC9F0", "#E879F9"),
        new(HudTheme.ArcticFrost, "Arctic Frost", "#7DD3FC", "#FDBA74", "#C4B5FD", "#6EE7B7"),
        new(HudTheme.MiamiSunset, "Miami Sunset", "#FF6B9D", "#FF9E00", "#00E5FF", "#C084FC"),
        new(HudTheme.Emerald,     "Emerald",      "#34D399", "#FBBF24", "#60A5FA", "#F472B6"),
        new(HudTheme.SolarGold,   "Solar Gold",   "#FBBF24", "#FB7185", "#34D399", "#60A5FA"),
        new(HudTheme.TokyoSynth,  "Tokyo Synth",  "#C084FC", "#FB923C", "#22D3EE", "#F472B6"),
        new(HudTheme.NordAurora,  "Nord Aurora",  "#88C0D0", "#EBCB8B", "#C9A4C2", "#A3BE8C"),
        new(HudTheme.SakuraMint,  "Sakura Mint",  "#F9A8D4", "#FDE047", "#93C5FD", "#5EEAD4")
    };

    private readonly HudSettings _settings;
    private readonly Action _onSettingsChanged;
    private readonly Action<OverlayCorner> _onSnapCorner;
    private readonly Action _onToggleMoveMode;
    private readonly Action _onResetDefaults;
    private readonly Action<bool> _onTriggerCharacterAnim;
    private readonly Func<UpdateCheckResult, IProgress<string>, Task<(bool Ok, string Message)>> _onInstallUpdate;

    private readonly Dictionary<HudTheme, System.Windows.Controls.Button> _themeButtons = new();
    private UpdateCheckResult? _pendingRelease;
    private bool _isUpdating;
    private bool _loading = true;

    private static readonly SolidColorBrush ActiveBg = new(System.Windows.Media.Color.FromRgb(14, 165, 233));
    private static readonly SolidColorBrush ActiveSoftBg = new(System.Windows.Media.Color.FromArgb(46, 56, 189, 248));
    private static readonly SolidColorBrush ActiveBorder = new(System.Windows.Media.Color.FromRgb(56, 189, 248));
    private static readonly SolidColorBrush InactiveBg = new(System.Windows.Media.Color.FromRgb(28, 37, 54));
    private static readonly SolidColorBrush InactiveBorder = new(System.Windows.Media.Color.FromArgb(36, 255, 255, 255));
    private static readonly SolidColorBrush TabActiveBg = new(System.Windows.Media.Color.FromRgb(29, 43, 66));
    private static readonly SolidColorBrush TabActiveFg = new(System.Windows.Media.Color.FromRgb(248, 250, 252));
    private static readonly SolidColorBrush TabInactiveFg = new(System.Windows.Media.Color.FromRgb(148, 163, 184));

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
        BuildThemeGrid();
        TxtAppVersion.Text = UpdateService.GetCurrentVersionString();
        SwitchTab(0);
        SyncFromSettings();

        if (_pendingRelease != null)
        {
            ApplyUpdateCheckUi(_pendingRelease);
        }
    }

    private void BuildThemeGrid()
    {
        ThemeGrid.Children.Clear();
        _themeButtons.Clear();

        var pillStyle = (Style)FindResource("PillBtn");

        static SolidColorBrush HexBrush(string hex)
        {
            var br = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex));
            br.Freeze();
            return br;
        }

        foreach (var opt in ThemeOptions)
        {
            var dots = new StackPanel
            {
                Orientation = System.Windows.Controls.Orientation.Horizontal,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 4)
            };

            foreach (string c in new[] { opt.C1, opt.C2, opt.C3, opt.C4 })
            {
                dots.Children.Add(new Border
                {
                    Width = 14,
                    Height = 5,
                    CornerRadius = new CornerRadius(2.5),
                    Background = HexBrush(c),
                    Margin = new Thickness(1.5, 0, 1.5, 0)
                });
            }

            var content = new StackPanel { HorizontalAlignment = System.Windows.HorizontalAlignment.Center };
            content.Children.Add(dots);
            content.Children.Add(new TextBlock
            {
                Text = opt.Label,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(241, 245, 249)),
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center
            });

            var btn = new System.Windows.Controls.Button
            {
                Style = pillStyle,
                Content = content,
                Padding = new Thickness(6, 6, 6, 6),
                Margin = new Thickness(2.5)
            };

            var capturedTheme = opt.Theme;
            btn.Click += (_, _) =>
            {
                _settings.Theme = capturedTheme;
                ApplyAndNotify(animateCharacter: true, reverseDirection: true);
            };

            ThemeGrid.Children.Add(btn);
            _themeButtons[opt.Theme] = btn;
        }
    }

    private void SwitchTab(int tabIdx)
    {
        PanelTabAppearance.Visibility = tabIdx == 0 ? Visibility.Visible : Visibility.Collapsed;
        PanelTabDisplay.Visibility = tabIdx == 1 ? Visibility.Visible : Visibility.Collapsed;
        PanelTabSystem.Visibility = tabIdx == 2 ? Visibility.Visible : Visibility.Collapsed;

        SetTabStyle(BtnTabAppearance, tabIdx == 0);
        SetTabStyle(BtnTabDisplay, tabIdx == 1);
        SetTabStyle(BtnTabSystem, tabIdx == 2);
    }

    private static void SetTabStyle(System.Windows.Controls.Button btn, bool active)
    {
        btn.Background = active ? TabActiveBg : System.Windows.Media.Brushes.Transparent;
        btn.Foreground = active ? TabActiveFg : TabInactiveFg;
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            try { DragMove(); } catch { }
        }
    }

    private void BtnTabAppearance_Click(object sender, RoutedEventArgs e) => SwitchTab(0);
    private void BtnTabDisplay_Click(object sender, RoutedEventArgs e) => SwitchTab(1);
    private void BtnTabSystem_Click(object sender, RoutedEventArgs e) => SwitchTab(2);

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
        SwitchTab(2);
        _ = CheckUpdatesAsync();
    }

    private void RefreshHighlights()
    {
        SetActive(BtnLayoutPill, _settings.LayoutMode == HudLayoutMode.MicroPill, soft: true);
        SetActive(BtnLayoutHud, _settings.LayoutMode != HudLayoutMode.MicroPill, soft: true);

        foreach (var (theme, btn) in _themeButtons)
        {
            SetActive(btn, _settings.Theme == theme, soft: true);
        }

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

    private static void SetActive(System.Windows.Controls.Button btn, bool active, bool soft = false)
    {
        btn.Background = active ? (soft ? ActiveSoftBg : ActiveBg) : InactiveBg;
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
