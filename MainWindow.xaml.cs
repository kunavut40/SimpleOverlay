using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using SimpleOverlay.Models;
using SimpleOverlay.Services;
using WinForms = System.Windows.Forms;

namespace SimpleOverlay;

public partial class MainWindow : Window
{
    private const int GwlExStyle = -20;
    private const int WsExTransparent = 0x00000020;
    private const int WsExLayered = 0x00080000;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;

    private static readonly IntPtr HwndTopMost = new(-1);
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpFrameChanged = 0x0020;
    private const uint SwpShowWindow = 0x0040;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    private sealed class CoreTileVisual
    {
        public required Border BarT0 { get; init; }
        public Border? BarT1 { get; init; }
        public required TextBlock TxtPct { get; init; }
        public TextBlock? TxtClock { get; init; }
        public double MaxBarHeight { get; init; }
    }

    private TelemetryCoordinator? _coordinator;
    private HotkeyService? _hotkey;
    private TrayService? _tray;
    private SettingsWindow? _settingsWindow;
    private DispatcherTimer? _topmostTimer;
    private DispatcherTimer? _charAnimTimer;
    private readonly Dictionary<OverlayCharacter, ImageSource[]> _characterFrames = new();

    private enum CharacterAnimPhase
    {
        RunningIn,
        PlayingSequence,
        RunningOut,
        Finished
    }

    private CharacterAnimPhase _charPhase = CharacterAnimPhase.Finished;
    private bool _charReverse;
    private bool _hasTriggeredStartupChar;
    private double _charX;
    private double _cuboneTripStartX;
    private int _charSeqPos;
    private int _charRunStep;
    private double _charFrameElapsedMs;
    private UpdateCheckResult? _latestUpdateResult;
    private HudSettings _settings = new();

    private static readonly int[] CharacterFrameDurationsMs =
    {
        120, 110, 120, 150,
        140, 160, 140, 140,
        140, 160, 150, 150,
        160, 140, 130, 160
    };

    private static readonly int[] PsyduckRunFrames = { 2, 3, 1, 9 };
    private static readonly int[] GreymonRunFrames = { 7, 8, 3, 10 };
    private static readonly int[] CuboneRunFrames = { 1, 2 };
    private static readonly int[] SnorlaxRollFrames = { 0, 1, 2 };

    private static readonly int[] Full16Sequence = { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15 };
    private static readonly int[] CuboneTripSequence = { 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15 };
    private static readonly int[] SnorlaxWakeSleepSequence = { 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15 };

    private readonly Dictionary<int, CoreTileVisual> _coreVisuals = new();
    private bool _isVisible = true;
    private bool _isMoveMode;
    private bool _isShutdown;

    public MainWindow()
    {
        InitializeComponent();
        Loaded += OnWindowLoaded;
        PreviewKeyDown += OnWindowPreviewKeyDown;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        ApplyClickThroughStyle(clickThrough: true);

        var hwnd = new WindowInteropHelper(this).Handle;
        _hotkey = new HotkeyService(hwnd);
        _hotkey.SettingsRequested += () => Dispatcher.BeginInvoke(OpenSettingsWindow);
        _hotkey.ToggleRequested += () => Dispatcher.BeginInvoke(ToggleVisibility);
        _hotkey.MoveModeToggleRequested += () => Dispatcher.BeginInvoke(ToggleMoveMode);

        _topmostTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _topmostTimer.Tick += (_, _) =>
        {
            if (_isVisible && IsLoaded)
            {
                SetWindowPos(hwnd, HwndTopMost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);
            }
        };
        _topmostTimer.Start();
    }

    private void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        _settings = SettingsService.Load();
        _coordinator = new TelemetryCoordinator
        {
            PollingIntervalMs = _settings.PollingIntervalMs
        };

        BuildCpuTopologyUi(_coordinator.Topology);
        InitBottomCharacterRunner();

        _tray = new TrayService(_coordinator.IsElevated);
        _tray.OpenSettingsRequested += () => Dispatcher.BeginInvoke(OpenSettingsWindow);
        _tray.ToggleOverlayRequested += () => Dispatcher.BeginInvoke(ToggleVisibility);
        _tray.ToggleMoveModeRequested += () => Dispatcher.BeginInvoke(ToggleMoveMode);
        _tray.ThemeChanged += t => Dispatcher.BeginInvoke(() =>
        {
            _settings.Theme = t;
            ApplyAllSettings(reposition: false);
            _settingsWindow?.SyncFromSettings();
            TriggerCharacterRun(reverse: true);
        });
        _tray.CornerChanged += c => Dispatcher.BeginInvoke(() => SnapToCorner(c));
        _tray.ScaleChanged += s => Dispatcher.BeginInvoke(() =>
        {
            _settings.Scale = s;
            ApplyAllSettings(reposition: true);
            _settingsWindow?.SyncFromSettings();
        });
        _tray.CheckUpdatesRequested += () => Dispatcher.BeginInvoke(() =>
        {
            OpenSettingsWindow();
            _settingsWindow?.TriggerUpdateCheckFromExternal();
        });
        _tray.RestartAsAdminRequested += () => Dispatcher.BeginInvoke(RestartAsAdministrator);
        _tray.ExitRequested += () => Dispatcher.BeginInvoke(() =>
        {
            ShutdownCleanly();
            System.Windows.Application.Current.Shutdown();
        });

        _coordinator.SnapshotUpdated += snap =>
        {
            if (!_isShutdown && _isVisible)
            {
                Dispatcher.BeginInvoke(() => RenderSnapshot(snap), DispatcherPriority.Background);
            }
        };

        TxtStatusHint.Text = _coordinator.IsElevated
            ? "Admin · ETW Ready"
            : "รัน Admin เพื่อเปิด FPS/Temp";

        ApplyAllSettings(reposition: false);
        UpdateLayout();

        if (_settings.ShowBottomCharacter && !_hasTriggeredStartupChar)
        {
            _hasTriggeredStartupChar = true;
            TriggerCharacterRun(reverse: false);
        }

        if (_settings.UseCustomPosition)
        {
            Left = _settings.Left;
            Top = _settings.Top;
            SnapAndClampToScreen(enableMagnet: false);
        }
        else
        {
            ApplyCornerPosition();
        }

        // Background GitHub auto-update check (non-blocking)
        if (_settings.AutoCheckUpdates)
        {
            _ = RunStartupUpdateCheckAsync();
        }
    }

    private void InitBottomCharacterRunner()
    {
        try
        {
            LoadCharacterSpritesheet(OverlayCharacter.PsyduckXmas, "pack://application:,,,/Assets/psyduck_xmas_4x4.png");
            LoadCharacterSpritesheet(OverlayCharacter.Greymon, "pack://application:,,,/Assets/greymon_4x4.png");
            LoadCharacterSpritesheet(OverlayCharacter.Cubone, "pack://application:,,,/Assets/cubone_4x4.png");
            LoadCharacterSpritesheet(OverlayCharacter.SnorlaxXmas, "pack://application:,,,/Assets/snorlax_xmas_4x4.png");

            _charAnimTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
            _charAnimTimer.Tick += (_, _) => StepBottomCharacterAnimation();
        }
        catch
        {
            _characterFrames.Clear();
        }
    }

    private void LoadCharacterSpritesheet(OverlayCharacter character, string packUri)
    {
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.UriSource = new Uri(packUri, UriKind.Absolute);
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.EndInit();
        bmp.Freeze();

        int cellW = bmp.PixelWidth / 4;
        int cellH = bmp.PixelHeight / 4;
        var frames = new ImageSource[16];
        for (int i = 0; i < 16; i++)
        {
            int sx = (i % 4) * cellW;
            int sy = (i / 4) * cellH;
            var crop = new CroppedBitmap(bmp, new Int32Rect(sx, sy, cellW, cellH));
            crop.Freeze();
            frames[i] = crop;
        }
        _characterFrames[character] = frames;
    }

    private static int[] GetRunFrames(OverlayCharacter ch) => ch switch
    {
        OverlayCharacter.Greymon => GreymonRunFrames,
        OverlayCharacter.Cubone => CuboneRunFrames,
        OverlayCharacter.SnorlaxXmas => SnorlaxRollFrames,
        _ => PsyduckRunFrames
    };

    private static int[] GetSequenceFrames(OverlayCharacter ch) => ch switch
    {
        OverlayCharacter.Cubone => CuboneTripSequence,
        OverlayCharacter.SnorlaxXmas => SnorlaxWakeSleepSequence,
        _ => Full16Sequence
    };

    private static double GetMoveSpeed(OverlayCharacter ch) => ch switch
    {
        OverlayCharacter.SnorlaxXmas => 5.4,
        OverlayCharacter.Cubone => 3.7,
        _ => 3.3
    };

    private static int GetRunFrameIntervalMs(OverlayCharacter ch) => ch switch
    {
        OverlayCharacter.SnorlaxXmas => 70,
        OverlayCharacter.Cubone => 100,
        _ => 110
    };

    private static int GetFrameDurationMs(OverlayCharacter ch, int frameIdx)
    {
        if (ch == OverlayCharacter.Cubone)
        {
            if (frameIdx == 3) return 265; // Airborne trip lunge forward
            if (frameIdx == 4) return 240; // Ground faceplant skid to center
            if (frameIdx == 5) return 220; // Dizzy stars beat
        }
        return CharacterFrameDurationsMs[frameIdx];
    }

    private static double GetCuboneLungeDistance(double stageW, double spriteW)
        => Math.Min(74.0, Math.Max(44.0, (stageW - spriteW) * 0.34));

    public void TriggerCharacterRun(bool reverse)
    {
        if (!_settings.ShowBottomCharacter || _charAnimTimer == null)
            return;

        if (!_characterFrames.TryGetValue(_settings.SelectedCharacter, out var frames) || frames.Length == 0)
            return;

        double stageW = CharacterStageCanvas.ActualWidth > 40 ? CharacterStageCanvas.ActualWidth : 240;
        double spriteW = ImgRunnerCharacter.Width > 0 ? ImgRunnerCharacter.Width : 62.0;
        var runFrames = GetRunFrames(_settings.SelectedCharacter);

        ImgRunnerCharacter.Visibility = Visibility.Visible;
        Canvas.SetTop(ImgRunnerCharacter, 1);

        if (reverse)
        {
            // Reverse run (theme change / app update): run back toward the right side it originally came from
            _charReverse = true;
            CharacterFlipTransform.ScaleX = -1;

            if (_charPhase == CharacterAnimPhase.Finished)
            {
                // Already left the scene on the left: run back in from the left, play animation, then exit right
                _charX = -spriteW - 8;
                _charPhase = CharacterAnimPhase.RunningIn;
                _charSeqPos = 0;
                _charRunStep = 0;
                _charFrameElapsedMs = 0;
                Canvas.SetLeft(ImgRunnerCharacter, _charX);
                ImgRunnerCharacter.Source = frames[runFrames[0]];
            }
            else
            {
                // Currently visible on screen: turn around immediately and run back out toward the right side
                _charPhase = CharacterAnimPhase.RunningOut;
                _charRunStep = 0;
                _charFrameElapsedMs = 0;
                ImgRunnerCharacter.Source = frames[runFrames[0]];
            }
        }
        else
        {
            // Normal entrance: run in from the right -> play animation -> immediately exit left and stay hidden
            _charReverse = false;
            CharacterFlipTransform.ScaleX = 1;
            _charX = stageW + 6;
            _charPhase = CharacterAnimPhase.RunningIn;
            _charSeqPos = 0;
            _charRunStep = 0;
            _charFrameElapsedMs = 0;
            Canvas.SetLeft(ImgRunnerCharacter, _charX);
            ImgRunnerCharacter.Source = frames[runFrames[0]];
        }

        if (!_charAnimTimer.IsEnabled)
            _charAnimTimer.Start();
    }

    private void StepBottomCharacterAnimation()
    {
        if (!_settings.ShowBottomCharacter || _charAnimTimer == null)
        {
            _charAnimTimer?.Stop();
            return;
        }

        if (!_characterFrames.TryGetValue(_settings.SelectedCharacter, out var frames) || frames.Length == 0)
            return;

        const double dtMs = 33.0;
        double spriteW = ImgRunnerCharacter.Width > 0 ? ImgRunnerCharacter.Width : 62.0;
        double stageW = CharacterStageCanvas.ActualWidth > 40 ? CharacterStageCanvas.ActualWidth : 240;
        double centerTargetX = Math.Max(6, (stageW - spriteW) * 0.5);
        double dir = _charReverse ? 1.0 : -1.0;

        // Cubone walks in a short distance, then trips & lunges forward into centerTargetX
        double stopX = _settings.SelectedCharacter == OverlayCharacter.Cubone
            ? Math.Clamp(centerTargetX - dir * GetCuboneLungeDistance(stageW, spriteW), 6, Math.Max(6, stageW - spriteW - 6))
            : centerTargetX;

        var runFrames = GetRunFrames(_settings.SelectedCharacter);
        var seqFrames = GetSequenceFrames(_settings.SelectedCharacter);
        double speed = GetMoveSpeed(_settings.SelectedCharacter);
        int runInterval = GetRunFrameIntervalMs(_settings.SelectedCharacter);

        switch (_charPhase)
        {
            case CharacterAnimPhase.RunningIn:
                _charX += dir * speed;
                _charFrameElapsedMs += dtMs;
                if (_charFrameElapsedMs >= runInterval)
                {
                    _charFrameElapsedMs = 0;
                    _charRunStep = (_charRunStep + 1) % runFrames.Length;
                    ImgRunnerCharacter.Source = frames[runFrames[_charRunStep]];
                }

                bool reachedTarget = _charReverse ? (_charX >= stopX) : (_charX <= stopX);
                if (reachedTarget)
                {
                    _charX = stopX;
                    _cuboneTripStartX = stopX;
                    _charPhase = CharacterAnimPhase.PlayingSequence;
                    _charSeqPos = 0;
                    _charFrameElapsedMs = 0;
                    Canvas.SetTop(ImgRunnerCharacter, 1);
                    ImgRunnerCharacter.Source = frames[seqFrames[0]];
                }
                Canvas.SetLeft(ImgRunnerCharacter, _charX);
                break;

            case CharacterAnimPhase.PlayingSequence:
                _charFrameElapsedMs += dtMs;
                int curFrameIdx = seqFrames[_charSeqPos];
                int curDurMs = GetFrameDurationMs(_settings.SelectedCharacter, curFrameIdx);

                // Kinematic trip-leap & skid into center for Cubone (frames 3 and 4)
                if (_settings.SelectedCharacter == OverlayCharacter.Cubone)
                {
                    double t = Math.Clamp(_charFrameElapsedMs / curDurMs, 0.0, 1.0);
                    double totalDelta = centerTargetX - _cuboneTripStartX;
                    if (curFrameIdx == 3)
                    {
                        // Airborne forward lunge (covers 68% of distance with hop arc)
                        _charX = _cuboneTripStartX + totalDelta * (0.68 * t);
                        double arcY = 1.0 - 6.0 * Math.Sin(t * Math.PI);
                        Canvas.SetLeft(ImgRunnerCharacter, _charX);
                        Canvas.SetTop(ImgRunnerCharacter, arcY);
                    }
                    else if (curFrameIdx == 4)
                    {
                        // Faceplant ground skid decelerating cleanly into centerTargetX
                        double easeOut = 1.0 - (1.0 - t) * (1.0 - t);
                        _charX = _cuboneTripStartX + totalDelta * (0.68 + 0.32 * easeOut);
                        Canvas.SetLeft(ImgRunnerCharacter, _charX);
                        Canvas.SetTop(ImgRunnerCharacter, 1.0);
                    }
                    else
                    {
                        Canvas.SetTop(ImgRunnerCharacter, 1.0);
                    }
                }

                if (_charFrameElapsedMs >= curDurMs)
                {
                    if (_settings.SelectedCharacter == OverlayCharacter.Cubone && curFrameIdx == 4)
                    {
                        _charX = centerTargetX;
                        Canvas.SetLeft(ImgRunnerCharacter, _charX);
                        Canvas.SetTop(ImgRunnerCharacter, 1.0);
                    }

                    _charFrameElapsedMs = 0;
                    _charSeqPos++;
                    if (_charSeqPos >= seqFrames.Length)
                    {
                        // Immediately run out of the scene without pausing
                        Canvas.SetTop(ImgRunnerCharacter, 1.0);
                        _charPhase = CharacterAnimPhase.RunningOut;
                        _charRunStep = 0;
                        ImgRunnerCharacter.Source = frames[runFrames[0]];
                    }
                    else
                    {
                        ImgRunnerCharacter.Source = frames[seqFrames[_charSeqPos]];
                    }
                }
                break;

            case CharacterAnimPhase.RunningOut:
                Canvas.SetTop(ImgRunnerCharacter, 1.0);
                double exitSpeed = speed + 0.4;
                _charX += dir * exitSpeed;
                _charFrameElapsedMs += dtMs;
                if (_charFrameElapsedMs >= runInterval)
                {
                    _charFrameElapsedMs = 0;
                    _charRunStep = (_charRunStep + 1) % runFrames.Length;
                    ImgRunnerCharacter.Source = frames[runFrames[_charRunStep]];
                }

                bool exitedStage = _charReverse ? (_charX >= stageW + 10) : (_charX <= -spriteW - 10);
                if (exitedStage)
                {
                    _charPhase = CharacterAnimPhase.Finished;
                    ImgRunnerCharacter.Visibility = Visibility.Collapsed;
                    _charAnimTimer.Stop();
                }
                Canvas.SetLeft(ImgRunnerCharacter, _charX);
                break;

            case CharacterAnimPhase.Finished:
                ImgRunnerCharacter.Visibility = Visibility.Collapsed;
                _charAnimTimer.Stop();
                break;
        }
    }

    private async Task RunStartupUpdateCheckAsync()
    {
        try
        {
            await Task.Delay(3000);
            if (_isShutdown) return;

            var res = await UpdateService.CheckForUpdatesAsync();
            _latestUpdateResult = res;

            if (!res.Success || !res.UpdateAvailable || _isShutdown) return;

            if (_settings.AutoInstallUpdates && !string.IsNullOrEmpty(res.DownloadZipUrl))
            {
                await Dispatcher.InvokeAsync(() =>
                {
                    TxtStatusHint.Text = $"กำลังอัปเดต {res.LatestVersion}...";
                    _tray?.ShowBalloon("SimpleOverlay Auto-Update", $"พบเวอร์ชันใหม่ {res.LatestVersion} กำลังดาวน์โหลดและอัปเดตอัตโนมัติ...");
                    TriggerCharacterRun(reverse: true);
                });

                var (ok, _) = await UpdateService.DownloadAndApplyUpdateAsync(res, _coordinator?.IsElevated == true);
                if (ok && !_isShutdown)
                {
                    await Dispatcher.InvokeAsync(() =>
                    {
                        ShutdownCleanly();
                        System.Windows.Application.Current.Shutdown();
                    });
                }
            }
            else
            {
                await Dispatcher.InvokeAsync(() =>
                {
                    TxtStatusHint.Text = $"มีอัปเดต {res.LatestVersion} (F8)";
                    _tray?.ShowBalloon("พบเวอร์ชันใหม่ของ SimpleOverlay!", $"เวอร์ชัน {res.LatestVersion} พร้อมให้ดาวน์โหลดแล้ว กด F8 เพื่ออัปเดตได้เลย");
                    TriggerCharacterRun(reverse: true);
                });
            }
        }
        catch { }
    }

    public void OpenSettingsForTest()
    {
        OpenSettingsWindow();
        // Cycle through every theme to ensure zero runtime resource/rendering exceptions
        foreach (HudTheme theme in Enum.GetValues<HudTheme>())
        {
            _settings.Theme = theme;
            ApplyAllSettings(reposition: false);
            _settingsWindow?.SyncFromSettings();
        }
        _settings.Theme = HudTheme.Black;
        ApplyAllSettings(reposition: false);
    }

    private void OpenSettingsWindow()
    {
        if (_settingsWindow != null && _settingsWindow.IsLoaded)
        {
            if (_settingsWindow.IsVisible)
            {
                _settingsWindow.Close();
                return;
            }
            _settingsWindow.SyncFromSettings();
            _settingsWindow.Show();
            _settingsWindow.Activate();
            return;
        }

        _settingsWindow = new SettingsWindow(
            _settings,
            onSettingsChanged: () => ApplyAllSettings(reposition: true),
            onSnapCorner: SnapToCorner,
            onToggleMoveMode: ToggleMoveMode,
            onResetDefaults: ResetToDefaults,
            onTriggerCharacterAnim: TriggerCharacterRun,
            onInstallUpdate: ApplyUpdateFromSettingsAsync,
            initialUpdateResult: _latestUpdateResult);

        _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    private async Task<(bool Ok, string Message)> ApplyUpdateFromSettingsAsync(UpdateCheckResult release, IProgress<string> progress)
    {
        var result = await UpdateService.DownloadAndApplyUpdateAsync(release, _coordinator?.IsElevated == true, progress);
        if (result.Ok)
        {
            await Dispatcher.InvokeAsync(() =>
            {
                ShutdownCleanly();
                System.Windows.Application.Current.Shutdown();
            });
        }
        return result;
    }

    private void ResetToDefaults()
    {
        var d = new HudSettings();
        _settings.UseCustomPosition = false;
        _settings.Corner = d.Corner;
        _settings.Scale = d.Scale;
        _settings.EdgeSnapEnabled = d.EdgeSnapEnabled;
        _settings.Theme = d.Theme;
        _settings.BackgroundOpacity = d.BackgroundOpacity;
        _settings.CornerRadius = d.CornerRadius;
        _settings.ShowFpsSection = d.ShowFpsSection;
        _settings.ShowFrametimeGraph = d.ShowFrametimeGraph;
        _settings.ShowGpuSection = d.ShowGpuSection;
        _settings.ShowMemorySection = d.ShowMemorySection;
        _settings.ShowPerCoreSection = d.ShowPerCoreSection;
        _settings.ShowFooterHint = d.ShowFooterHint;
        _settings.ShowBottomCharacter = d.ShowBottomCharacter;
        _settings.SelectedCharacter = d.SelectedCharacter;
        _settings.PollingIntervalMs = d.PollingIntervalMs;
        _settings.ThermalAlertColors = d.ThermalAlertColors;
        _settings.AutoCheckUpdates = d.AutoCheckUpdates;
        _settings.AutoInstallUpdates = d.AutoInstallUpdates;

        ApplyAllSettings(reposition: true);
        ApplyCornerPosition();
        SaveCurrentSettings();
    }

    private void SnapToCorner(OverlayCorner corner)
    {
        _settings.Corner = corner;
        _settings.UseCustomPosition = false;
        UpdateLayout();
        ApplyCornerPosition();
        SaveCurrentSettings();
    }

    private void ApplyAllSettings(bool reposition)
    {
        // 1. Theme & Opacity & Corner Radius
        ApplyTheme(_settings.Theme, _settings.BackgroundOpacity);
        RootBorder.CornerRadius = new CornerRadius(_settings.CornerRadius);

        // 2. Scale
        HudScaleTransform.ScaleX = _settings.Scale;
        HudScaleTransform.ScaleY = _settings.Scale;

        // 3. Module Visibility + smart dividers
        SectionFps.Visibility = _settings.ShowFpsSection ? Visibility.Visible : Visibility.Collapsed;
        SectionGraph.Visibility = _settings.ShowFrametimeGraph ? Visibility.Visible : Visibility.Collapsed;
        SectionGpu.Visibility = _settings.ShowGpuSection ? Visibility.Visible : Visibility.Collapsed;
        SectionMemory.Visibility = _settings.ShowMemorySection ? Visibility.Visible : Visibility.Collapsed;
        SectionPerCore.Visibility = _settings.ShowPerCoreSection ? Visibility.Visible : Visibility.Collapsed;
        SectionFooter.Visibility = (_settings.ShowFooterHint || _isMoveMode) ? Visibility.Visible : Visibility.Collapsed;
        CharacterStageCanvas.Visibility = _settings.ShowBottomCharacter ? Visibility.Visible : Visibility.Collapsed;

        if (!_settings.ShowBottomCharacter)
        {
            _charAnimTimer?.Stop();
            _charPhase = CharacterAnimPhase.Finished;
            ImgRunnerCharacter.Visibility = Visibility.Collapsed;
        }

        DivAfterFps.Visibility = (_settings.ShowGpuSection || _settings.ShowMemorySection) ? Visibility.Visible : Visibility.Collapsed;
        DivAfterGpu.Visibility = _settings.ShowMemorySection ? Visibility.Visible : Visibility.Collapsed;

        bool anyLeft = _settings.ShowFpsSection || _settings.ShowGpuSection || _settings.ShowMemorySection;
        LeftColumnPanel.Visibility = anyLeft ? Visibility.Visible : Visibility.Collapsed;
        VerticalDivider.Visibility = anyLeft ? Visibility.Visible : Visibility.Collapsed;
        ColLeft.Width = anyLeft ? new GridLength(228) : new GridLength(0);
        ColMid.Width = anyLeft ? new GridLength(11) : new GridLength(0);

        // 4. Polling Rate
        if (_coordinator != null)
        {
            _coordinator.PollingIntervalMs = _settings.PollingIntervalMs;
        }

        // 5. Re-keep inside bounds / snapped corner after size change
        if (reposition)
        {
            UpdateLayout();
            if (_settings.UseCustomPosition)
                SnapAndClampToScreen(enableMagnet: false);
            else
                ApplyCornerPosition();
        }

        SaveCurrentSettings();
    }

    private void ApplyTheme(HudTheme theme, double opacity)
    {
        byte bgAlpha = (byte)Math.Round(Math.Clamp(opacity, 0.25, 1.0) * 255.0);
        byte subAlpha = (byte)Math.Round(Math.Clamp(opacity * 0.78, 0.20, 0.92) * 255.0);

        static SolidColorBrush BrushOf(byte a, byte r, byte g, byte b)
        {
            var br = new SolidColorBrush(System.Windows.Media.Color.FromArgb(a, r, g, b));
            br.Freeze();
            return br;
        }

        static SolidColorBrush Hex(string hex)
        {
            var c = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex);
            var br = new SolidColorBrush(c);
            br.Freeze();
            return br;
        }

        switch (theme)
        {
            case HudTheme.White:
                Resources["HudBg"] = BrushOf(bgAlpha, 246, 248, 252);
                Resources["SubBg"] = BrushOf(subAlpha, 229, 235, 244);
                Resources["HudBorder"] = Hex("#300F172A");
                Resources["DividerBrush"] = Hex("#1C0F172A");
                Resources["TrackBg"] = Hex("#220F172A");
                Resources["BadgeBoundBg"] = Hex("#224F46E5");
                Resources["GraphFillBrush"] = Hex("#2A0284C7");

                Resources["TextMain"] = Hex("#0F172A");
                Resources["TextMuted"] = Hex("#475569");
                Resources["TextDim"] = Hex("#64748B");

                Resources["AccentBlue"] = Hex("#0284C7");
                Resources["AccentPurple"] = Hex("#4F46E5");
                Resources["AccentTeal"] = Hex("#0D9488");
                Resources["AccentOrange"] = Hex("#EA580C");
                Resources["AccentPink"] = Hex("#DB2777");
                Resources["AccentAmber"] = Hex("#D97706");
                Resources["AccentRed"] = Hex("#DC2626");
                break;

            case HudTheme.Gray:
                Resources["HudBg"] = BrushOf(bgAlpha, 43, 47, 57);
                Resources["SubBg"] = BrushOf(subAlpha, 30, 33, 41);
                Resources["HudBorder"] = Hex("#3AFFFFFF");
                Resources["DividerBrush"] = Hex("#24FFFFFF");
                Resources["TrackBg"] = Hex("#2CFFFFFF");
                Resources["BadgeBoundBg"] = Hex("#30A5B4FC");
                Resources["GraphFillBrush"] = Hex("#3060C8FA");

                Resources["TextMain"] = Hex("#F8FAFC");
                Resources["TextMuted"] = Hex("#CBD5E1");
                Resources["TextDim"] = Hex("#94A3B8");

                Resources["AccentBlue"] = Hex("#60C8FA");
                Resources["AccentPurple"] = Hex("#A5B4FC");
                Resources["AccentTeal"] = Hex("#5EEAD4");
                Resources["AccentOrange"] = Hex("#FDBA74");
                Resources["AccentPink"] = Hex("#F9A8D4");
                Resources["AccentAmber"] = Hex("#FBBF24");
                Resources["AccentRed"] = Hex("#F87171");
                break;

            case HudTheme.Midnight:
                Resources["HudBg"] = BrushOf(bgAlpha, 10, 19, 36);
                Resources["SubBg"] = BrushOf(subAlpha, 7, 13, 25);
                Resources["HudBorder"] = Hex("#3638BDF8");
                Resources["DividerBrush"] = Hex("#2060A5FA");
                Resources["TrackBg"] = Hex("#2493C5FD");
                Resources["BadgeBoundBg"] = Hex("#2E38BDF8");
                Resources["GraphFillBrush"] = Hex("#3038BDF8");

                Resources["TextMain"] = Hex("#F0F7FF");
                Resources["TextMuted"] = Hex("#93C5FD");
                Resources["TextDim"] = Hex("#6085B5");

                Resources["AccentBlue"] = Hex("#38BDF8");
                Resources["AccentPurple"] = Hex("#818CF8");
                Resources["AccentTeal"] = Hex("#2DD4BF");
                Resources["AccentOrange"] = Hex("#FB923C");
                Resources["AccentPink"] = Hex("#F472B6");
                Resources["AccentAmber"] = Hex("#FBBF24");
                Resources["AccentRed"] = Hex("#F87171");
                break;

            case HudTheme.Cyber:
                Resources["HudBg"] = BrushOf(bgAlpha, 22, 13, 35);
                Resources["SubBg"] = BrushOf(subAlpha, 14, 8, 24);
                Resources["HudBorder"] = Hex("#3CC084FC");
                Resources["DividerBrush"] = Hex("#24C084FC");
                Resources["TrackBg"] = Hex("#28E879F9");
                Resources["BadgeBoundBg"] = Hex("#30E879F9");
                Resources["GraphFillBrush"] = Hex("#3022D3EE");

                Resources["TextMain"] = Hex("#FAF5FF");
                Resources["TextMuted"] = Hex("#D8B4FE");
                Resources["TextDim"] = Hex("#9B72C5");

                Resources["AccentBlue"] = Hex("#22D3EE");
                Resources["AccentPurple"] = Hex("#C084FC");
                Resources["AccentTeal"] = Hex("#34D399");
                Resources["AccentOrange"] = Hex("#FB923C");
                Resources["AccentPink"] = Hex("#F472B6");
                Resources["AccentAmber"] = Hex("#FBBF24");
                Resources["AccentRed"] = Hex("#FB7185");
                break;

            case HudTheme.Emerald:
                Resources["HudBg"] = BrushOf(bgAlpha, 8, 24, 19);
                Resources["SubBg"] = BrushOf(subAlpha, 5, 16, 13);
                Resources["HudBorder"] = Hex("#3834D399");
                Resources["DividerBrush"] = Hex("#2234D399");
                Resources["TrackBg"] = Hex("#2634D399");
                Resources["BadgeBoundBg"] = Hex("#2E10B981");
                Resources["GraphFillBrush"] = Hex("#2E34D399");

                Resources["TextMain"] = Hex("#ECFDF5");
                Resources["TextMuted"] = Hex("#A7F3D0");
                Resources["TextDim"] = Hex("#5CA889");

                Resources["AccentBlue"] = Hex("#34D399");
                Resources["AccentPurple"] = Hex("#6EE7B7");
                Resources["AccentTeal"] = Hex("#2DD4BF");
                Resources["AccentOrange"] = Hex("#FBBF24");
                Resources["AccentPink"] = Hex("#A3E635");
                Resources["AccentAmber"] = Hex("#F59E0B");
                Resources["AccentRed"] = Hex("#F87171");
                break;

            case HudTheme.Black:
            default:
                Resources["HudBg"] = BrushOf(bgAlpha, 11, 14, 20);
                Resources["SubBg"] = BrushOf(subAlpha, 6, 8, 12);
                Resources["HudBorder"] = Hex("#28FFFFFF");
                Resources["DividerBrush"] = Hex("#1AFFFFFF");
                Resources["TrackBg"] = Hex("#22FFFFFF");
                Resources["BadgeBoundBg"] = Hex("#28818CF8");
                Resources["GraphFillBrush"] = Hex("#2838BDF8");

                Resources["TextMain"] = Hex("#F1F5F9");
                Resources["TextMuted"] = Hex("#94A3B8");
                Resources["TextDim"] = Hex("#64748B");

                Resources["AccentBlue"] = Hex("#38BDF8");
                Resources["AccentPurple"] = Hex("#818CF8");
                Resources["AccentTeal"] = Hex("#2DD4BF");
                Resources["AccentOrange"] = Hex("#FB923C");
                Resources["AccentPink"] = Hex("#F472B6");
                Resources["AccentAmber"] = Hex("#F59E0B");
                Resources["AccentRed"] = Hex("#EF4444");
                break;
        }

        // Preserve move-mode highlight border if currently unlocked
        if (_isMoveMode)
        {
            RootBorder.SetResourceReference(Border.BorderBrushProperty, "AccentBlue");
        }
        else
        {
            RootBorder.SetResourceReference(Border.BorderBrushProperty, "HudBorder");
        }
    }

    private void BuildCpuTopologyUi(CpuTopologyInfo topo)
    {
        TxtCpuName.Text = topo.ProcessorName;

        string l3 = topo.L3CacheMB > 0 ? $" · L3 {topo.L3CacheMB} MB" : "";
        TxtCpuSpec.Text = topo.IsHybrid
            ? $"{topo.PhysicalCoreCount}C ({topo.PCoreCount}P+{topo.ECoreCount}E) · {topo.LogicalProcessorCount}T{l3}"
            : $"{topo.PhysicalCoreCount} cores · {topo.LogicalProcessorCount} threads{l3}";

        LblCpuClock.Text = topo.IsHybrid ? "P / E Clock" : "Clock";

        PCoresGrid.Children.Clear();
        ECoresGrid.Children.Clear();
        _coreVisuals.Clear();

        var pCores = topo.IsHybrid ? topo.Cores.Where(c => c.IsPCore).ToList() : topo.Cores;
        var eCores = topo.IsHybrid ? topo.Cores.Where(c => !c.IsPCore).ToList() : new List<PhysicalCoreInfo>();

        if (topo.IsHybrid)
        {
            TxtPCoresHeader.Text = $"P-Cores ({pCores.Count}C / {pCores.Sum(c => c.LogicalProcessors.Length)}T)";
            PCoresGrid.Columns = Math.Clamp(pCores.Count, 4, 8);

            foreach (var c in pCores)
            {
                var tile = CreateCoreTile(c, "AccentPurple", barHeight: 34, showClock: false);
                PCoresGrid.Children.Add(tile.Element);
                _coreVisuals[c.CoreIndex] = tile.Visual;
            }

            if (eCores.Count > 0)
            {
                ECoresSection.Visibility = Visibility.Visible;
                TxtECoresHeader.Text = $"E-Cores ({eCores.Count}C / {eCores.Sum(c => c.LogicalProcessors.Length)}T)";
                ECoresGrid.Columns = eCores.Count <= 8 ? Math.Max(4, eCores.Count) : 6;

                foreach (var c in eCores)
                {
                    var tile = CreateCoreTile(c, "AccentTeal", barHeight: 22, showClock: false);
                    ECoresGrid.Children.Add(tile.Element);
                    _coreVisuals[c.CoreIndex] = tile.Visual;
                }
            }
        }
        else
        {
            TxtPCoresHeader.Text = $"Per-Core Load ({pCores.Count}C / {topo.LogicalProcessorCount}T)";
            PCoresGrid.Columns = pCores.Count <= 4 ? pCores.Count : (pCores.Count <= 8 ? 4 : 8);
            bool showClockPerCore = pCores.Count <= 8;
            double barHeight = pCores.Count <= 4 ? 54 : (pCores.Count <= 8 ? 38 : 28);

            foreach (var c in pCores)
            {
                var tile = CreateCoreTile(c, "AccentPurple", barHeight, showClockPerCore);
                PCoresGrid.Children.Add(tile.Element);
                _coreVisuals[c.CoreIndex] = tile.Visual;
            }

            ECoresSection.Visibility = Visibility.Collapsed;
        }
    }

    private (FrameworkElement Element, CoreTileVisual Visual) CreateCoreTile(
        PhysicalCoreInfo core,
        string accentResourceKey,
        double barHeight,
        bool showClock)
    {
        bool hasSmt = core.LogicalProcessors.Length > 1;
        var monoFont = (System.Windows.Media.FontFamily)FindResource("MonoFont");

        var root = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(3, 3, 3, 2),
            Margin = new Thickness(1.5)
        };
        root.SetResourceReference(Border.BackgroundProperty, "SubBg");
        root.SetResourceReference(Border.BorderBrushProperty, "DividerBrush");

        var stack = new StackPanel();
        var barGrid = new Grid { Height = barHeight, Margin = new Thickness(0, 0, 0, 2) };
        Border barT0;
        Border? barT1 = null;

        if (hasSmt)
        {
            barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2) });
            barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            barT0 = new Border
            {
                CornerRadius = new CornerRadius(1.5, 1.5, 0, 0),
                VerticalAlignment = VerticalAlignment.Bottom,
                Height = 2
            };
            barT0.SetResourceReference(Border.BackgroundProperty, accentResourceKey);
            Grid.SetColumn(barT0, 0);

            barT1 = new Border
            {
                Opacity = 0.55,
                CornerRadius = new CornerRadius(1.5, 1.5, 0, 0),
                VerticalAlignment = VerticalAlignment.Bottom,
                Height = 2
            };
            barT1.SetResourceReference(Border.BackgroundProperty, accentResourceKey);
            Grid.SetColumn(barT1, 2);

            barGrid.Children.Add(barT0);
            barGrid.Children.Add(barT1);
        }
        else
        {
            barT0 = new Border
            {
                CornerRadius = new CornerRadius(1.5, 1.5, 0, 0),
                VerticalAlignment = VerticalAlignment.Bottom,
                Height = 2
            };
            barT0.SetResourceReference(Border.BackgroundProperty, accentResourceKey);
            barGrid.Children.Add(barT0);
        }

        stack.Children.Add(barGrid);

        var txtPct = new TextBlock
        {
            Text = "0%",
            FontFamily = monoFont,
            FontSize = 9.5,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center
        };
        txtPct.SetResourceReference(TextBlock.ForegroundProperty, "TextMain");
        stack.Children.Add(txtPct);

        TextBlock? txtClock = null;
        if (showClock)
        {
            txtClock = new TextBlock
            {
                Text = "--",
                FontFamily = monoFont,
                FontSize = 8.5,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center
            };
            txtClock.SetResourceReference(TextBlock.ForegroundProperty, "TextDim");
            stack.Children.Add(txtClock);
        }

        var txtLabel = new TextBlock
        {
            Text = core.Label,
            FontFamily = monoFont,
            FontSize = 8.5,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center
        };
        txtLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextDim");
        stack.Children.Add(txtLabel);

        root.Child = stack;

        return (root, new CoreTileVisual
        {
            BarT0 = barT0,
            BarT1 = barT1,
            TxtPct = txtPct,
            TxtClock = txtClock,
            MaxBarHeight = barHeight
        });
    }

    private void RenderSnapshot(TelemetrySnapshot s)
    {
        // 1. FPS & Frametime
        if (_settings.ShowFpsSection)
        {
            if (s.FpsAvailable)
            {
                TxtFps.Text = $"{Math.Round(s.Fps)}";
                TxtFrameTime.Text = $"{s.FrameTimeMs:F1} ms";
                TxtAvgMs.Text = $"{s.AvgFrameTimeMs:F1}";
                TxtLow1.Text = $"{Math.Round(s.Low1PercentFps)}";
                TxtLow01.Text = $"{Math.Round(s.Low01PercentFps)}";
                TxtLatency.Text = $"{Math.Round(s.LatencyMs)} ms";
                TxtBound.Text = s.BoundStatus;
                TxtActiveApp.Text = s.ActiveProcessName;
                if (_settings.ShowFrametimeGraph)
                    RenderFrametimeGraph(s.FrameTimeHistory);
            }
            else
            {
                TxtFps.Text = "--";
                TxtFrameTime.Text = "-- ms";
                TxtAvgMs.Text = "--";
                TxtLow1.Text = "--";
                TxtLow01.Text = "--";
                TxtLatency.Text = "--";
                TxtBound.Text = s.FpsRequiresAdmin ? "NEED ADMIN" : "IDLE";
                TxtActiveApp.Text = s.FpsRequiresAdmin ? "ETW Locked" : "";
                GraphLine.Points.Clear();
                GraphFill.Points.Clear();
            }
        }

        // 2. CPU Summary
        TxtCpuLoad.Text = $"{Math.Round(s.CpuTotalLoad)}%";
        CpuRingArc.Data = BuildArcGeometry(23, 23, 21, s.CpuTotalLoad / 100.0);

        if (_coordinator?.Topology.IsHybrid == true && s.CpuEClockMHz > 100)
            TxtCpuClock.Text = $"{s.CpuPClockMHz / 1000.0:F1}/{s.CpuEClockMHz / 1000.0:F1}G";
        else if (s.CpuPClockMHz > 100)
            TxtCpuClock.Text = $"{Math.Round(s.CpuPClockMHz):N0} MHz";
        else
            TxtCpuClock.Text = "-- MHz";

        TxtCpuTemp.Text = s.CpuPackageTempC.HasValue ? $"{Math.Round(s.CpuPackageTempC.Value)} °C" : "-- °C";
        ApplyTempColor(TxtCpuTemp, s.CpuPackageTempC);

        TxtCpuPower.Text = s.CpuPackagePowerW.HasValue
            ? $"{Math.Round(s.CpuPackagePowerW.Value)}/{Math.Round(s.CpuMaxPowerHintW)}W"
            : "-- W";

        // Per-core bars
        if (_settings.ShowPerCoreSection)
        {
            double pSum = 0; int pCnt = 0;
            double eSum = 0; int eCnt = 0;

            foreach (var c in s.Cores)
            {
                if (_coreVisuals.TryGetValue(c.Info.CoreIndex, out var vis))
                {
                    vis.BarT0.Height = Math.Max(2, (Math.Clamp(c.Thread0Usage, 0, 100) / 100.0) * vis.MaxBarHeight);
                    if (vis.BarT1 != null)
                        vis.BarT1.Height = Math.Max(2, (Math.Clamp(c.Thread1Usage, 0, 100) / 100.0) * vis.MaxBarHeight);

                    vis.TxtPct.Text = $"{Math.Round(c.CoreUsage)}%";
                    if (vis.TxtClock != null && c.ClockMHz > 100)
                        vis.TxtClock.Text = $"{c.ClockMHz / 1000.0:F1}G";
                }

                if (c.Info.IsPCore) { pSum += c.CoreUsage; pCnt++; }
                else { eSum += c.CoreUsage; eCnt++; }
            }

            if (pCnt > 0)
            {
                string clkText = s.CpuPClockMHz > 100 ? $" · {Math.Round(s.CpuPClockMHz):N0} MHz" : "";
                TxtPCoresAvg.Text = $"Avg {Math.Round(pSum / pCnt)}%{clkText}";
            }
            if (eCnt > 0)
            {
                string clkText = s.CpuEClockMHz > 100 ? $" · {Math.Round(s.CpuEClockMHz):N0} MHz" : "";
                TxtECoresAvg.Text = $"Avg {Math.Round(eSum / eCnt)}%{clkText}";
            }
        }

        // 3. GPU
        if (_settings.ShowGpuSection)
        {
            TxtGpuName.Text = s.GpuName;
            TxtGpuLoad.Text = $"{Math.Round(s.GpuLoad)}%";
            GpuRingArc.Data = BuildArcGeometry(24, 24, 22, s.GpuLoad / 100.0);

            TxtGpuClock.Text = s.GpuClockMHz.HasValue ? $"{Math.Round(s.GpuClockMHz.Value):N0} MHz" : "-- MHz";
            TxtGpuTemp.Text = s.GpuTempC.HasValue ? $"{Math.Round(s.GpuTempC.Value)} °C" : "-- °C";
            ApplyTempColor(TxtGpuTemp, s.GpuTempC);
            TxtGpuPower.Text = s.GpuPowerW.HasValue ? $"{Math.Round(s.GpuPowerW.Value)} W" : "-- W";
            TxtGpuFan.Text = s.GpuFanPercent.HasValue ? $"{Math.Round(s.GpuFanPercent.Value)}%" : "--";
        }

        // 4. Memory & Disk
        if (_settings.ShowMemorySection)
        {
            double trackW = TrackRam.ActualWidth > 0 ? TrackRam.ActualWidth : 228.0;
            TxtRam.Text = $"{s.RamUsedGB:F1} / {s.RamTotalGB:F1} GB";
            double ramRatio = s.RamTotalGB > 0 ? Math.Clamp(s.RamUsedGB / s.RamTotalGB, 0, 1) : 0;
            BarRam.Width = ramRatio * trackW;

            if (s.VramTotalGB > 0)
            {
                TxtVram.Text = $"{s.VramUsedGB:F1} / {s.VramTotalGB:F1} GB";
                double vramRatio = Math.Clamp(s.VramUsedGB / s.VramTotalGB, 0, 1);
                BarVram.Width = vramRatio * trackW;
            }
            else
            {
                TxtVram.Text = $"{s.VramUsedGB:F1} GB";
                BarVram.Width = 0;
            }

            TxtDiskRead.Text = $"{s.DiskReadMBs:F1} MB/s";
        }
    }

    private void ApplyTempColor(TextBlock target, double? tempC)
    {
        if (!_settings.ThermalAlertColors || !tempC.HasValue)
        {
            target.SetResourceReference(TextBlock.ForegroundProperty, "TextMain");
            return;
        }

        if (tempC.Value >= 85.0)
            target.SetResourceReference(TextBlock.ForegroundProperty, "AccentRed");
        else if (tempC.Value >= 75.0)
            target.SetResourceReference(TextBlock.ForegroundProperty, "AccentAmber");
        else
            target.SetResourceReference(TextBlock.ForegroundProperty, "TextMain");
    }

    private void RenderFrametimeGraph(double[] history)
    {
        if (history.Length < 2) return;

        const double w = 226.0;
        const double h = 44.0;

        double maxVal = Math.Max(20.0, history.Max() * 1.15);
        TxtGraphMax.Text = $"{Math.Round(maxVal)} ms";

        var linePts = new PointCollection(history.Length);
        var fillPts = new PointCollection(history.Length + 2);

        double step = w / (history.Length - 1);
        for (int i = 0; i < history.Length; i++)
        {
            double x = i * step;
            double y = Math.Clamp(h - (history[i] / maxVal) * (h - 6.0) - 2.0, 2.0, h - 2.0);
            var pt = new System.Windows.Point(x, y);
            linePts.Add(pt);
            fillPts.Add(pt);
        }

        fillPts.Add(new System.Windows.Point(w, h));
        fillPts.Add(new System.Windows.Point(0, h));

        GraphLine.Points = linePts;
        GraphFill.Points = fillPts;
    }

    private static Geometry BuildArcGeometry(double cx, double cy, double radius, double fraction)
    {
        fraction = Math.Clamp(fraction, 0.0, 0.999);
        if (fraction <= 0.005) return Geometry.Empty;

        double angleRad = fraction * 2.0 * Math.PI;
        double startX = cx;
        double startY = cy - radius;
        double endX = cx + radius * Math.Sin(angleRad);
        double endY = cy - radius * Math.Cos(angleRad);

        bool isLargeArc = fraction > 0.5;
        var fig = new PathFigure { StartPoint = new System.Windows.Point(startX, startY), IsClosed = false };
        fig.Segments.Add(new ArcSegment(
            new System.Windows.Point(endX, endY),
            new System.Windows.Size(radius, radius),
            0,
            isLargeArc,
            SweepDirection.Clockwise,
            true));

        var geo = new PathGeometry();
        geo.Figures.Add(fig);
        geo.Freeze();
        return geo;
    }

    private void ToggleVisibility()
    {
        _isVisible = !_isVisible;
        if (_isVisible)
        {
            Show();
            var hwnd = new WindowInteropHelper(this).Handle;
            SetWindowPos(hwnd, HwndTopMost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate | SwpShowWindow);
        }
        else
        {
            if (_isMoveMode) SetMoveMode(false);
            Hide();
        }
    }

    private void ToggleMoveMode()
    {
        if (!_isVisible)
            ToggleVisibility();

        SetMoveMode(!_isMoveMode);
    }

    private void SetMoveMode(bool enabled)
    {
        _isMoveMode = enabled;
        ApplyClickThroughStyle(clickThrough: !enabled);
        _tray?.SetMoveModeChecked(enabled);

        if (enabled)
        {
            SectionFooter.Visibility = Visibility.Visible;
            RootBorder.SetResourceReference(Border.BorderBrushProperty, "AccentBlue");
            RootBorder.BorderThickness = new Thickness(1.5);
            RootBorder.Cursor = System.Windows.Input.Cursors.SizeAll;
            TxtFooterHint.Text = "โหมดลากย้าย: ลากได้ · F10/ดับเบิลคลิก ล็อก";
            TxtFooterHint.SetResourceReference(TextBlock.ForegroundProperty, "AccentBlue");
            Activate();
            Focus();
        }
        else
        {
            SectionFooter.Visibility = _settings.ShowFooterHint ? Visibility.Visible : Visibility.Collapsed;
            RootBorder.SetResourceReference(Border.BorderBrushProperty, "HudBorder");
            RootBorder.BorderThickness = new Thickness(1);
            RootBorder.Cursor = System.Windows.Input.Cursors.Arrow;
            TxtFooterHint.Text = "F8 ตั้งค่า · F9 ซ่อน · F10 ลาก";
            TxtFooterHint.SetResourceReference(TextBlock.ForegroundProperty, "TextDim");
        }
    }

    private void ApplyClickThroughStyle(bool clickThrough)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        int exStyle = GetWindowLong(hwnd, GwlExStyle);
        if (clickThrough)
        {
            exStyle |= WsExTransparent | WsExLayered | WsExToolWindow | WsExNoActivate;
        }
        else
        {
            exStyle |= WsExLayered | WsExToolWindow;
            exStyle &= ~(WsExTransparent | WsExNoActivate);
        }

        SetWindowLong(hwnd, GwlExStyle, exStyle);
        SetWindowPos(hwnd, HwndTopMost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate | SwpFrameChanged);
    }

    private void RootBorder_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_isMoveMode) return;

        if (e.ClickCount >= 2)
        {
            SetMoveMode(false);
            return;
        }

        try
        {
            DragMove();
            _settings.UseCustomPosition = true;
            SnapAndClampToScreen(enableMagnet: _settings.EdgeSnapEnabled);
            SaveCurrentSettings();
        }
        catch
        {
            // ignore
        }
    }

    private void OnWindowPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (!_isMoveMode) return;

        double step = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? 10.0 : 1.0;
        bool moved = false;

        switch (e.Key)
        {
            case Key.Left: Left -= step; moved = true; break;
            case Key.Right: Left += step; moved = true; break;
            case Key.Up: Top -= step; moved = true; break;
            case Key.Down: Top += step; moved = true; break;
            case Key.Escape:
            case Key.Enter:
                SetMoveMode(false);
                e.Handled = true;
                return;
        }

        if (moved)
        {
            _settings.UseCustomPosition = true;
            SnapAndClampToScreen(enableMagnet: false);
            SaveCurrentSettings();
            e.Handled = true;
        }
    }

    private Rect GetCurrentMonitorDipBounds()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        var screen = hwnd != IntPtr.Zero
            ? WinForms.Screen.FromHandle(hwnd)
            : WinForms.Screen.PrimaryScreen;

        var b = screen?.Bounds ?? new System.Drawing.Rectangle(0, 0, 1920, 1080);
        var dpi = VisualTreeHelper.GetDpi(this);
        double sx = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
        double sy = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;

        return new Rect(b.Left / sx, b.Top / sy, b.Width / sx, b.Height / sy);
    }

    private void ApplyCornerPosition()
    {
        var bounds = GetCurrentMonitorDipBounds();
        double w = ActualWidth > 0 ? ActualWidth : 546 * _settings.Scale;
        double h = ActualHeight > 0 ? ActualHeight : 360 * _settings.Scale;

        switch (_settings.Corner)
        {
            case OverlayCorner.TopLeft:
                Left = bounds.Left;
                Top = bounds.Top;
                break;
            case OverlayCorner.TopRight:
                Left = bounds.Right - w;
                Top = bounds.Top;
                break;
            case OverlayCorner.BottomLeft:
                Left = bounds.Left;
                Top = bounds.Bottom - h;
                break;
            case OverlayCorner.BottomRight:
                Left = bounds.Right - w;
                Top = bounds.Bottom - h;
                break;
        }
    }

    private void SnapAndClampToScreen(bool enableMagnet)
    {
        const double magnetThreshold = 14.0;
        var bounds = GetCurrentMonitorDipBounds();
        double w = ActualWidth > 0 ? ActualWidth : 546 * _settings.Scale;
        double h = ActualHeight > 0 ? ActualHeight : 360 * _settings.Scale;

        double maxLeft = Math.Max(bounds.Left, bounds.Right - w);
        double maxTop = Math.Max(bounds.Top, bounds.Bottom - h);

        double x = Math.Clamp(Left, bounds.Left, maxLeft);
        double y = Math.Clamp(Top, bounds.Top, maxTop);

        if (enableMagnet)
        {
            if (Math.Abs(x - bounds.Left) <= magnetThreshold) x = bounds.Left;
            else if (Math.Abs(x - maxLeft) <= magnetThreshold) x = maxLeft;

            if (Math.Abs(y - bounds.Top) <= magnetThreshold) y = bounds.Top;
            else if (Math.Abs(y - maxTop) <= magnetThreshold) y = maxTop;
        }

        Left = Math.Round(x);
        Top = Math.Round(y);
    }

    private void SaveCurrentSettings()
    {
        _settings.Left = Left;
        _settings.Top = Top;
        SettingsService.Save(_settings);
    }

    private void RestartAsAdministrator()
    {
        try
        {
            string? exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return;

            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = true,
                Verb = "runas"
            };
            Process.Start(psi);

            ShutdownCleanly();
            System.Windows.Application.Current.Shutdown();
        }
        catch
        {
            // User cancelled UAC
        }
    }

    public void ShutdownCleanly()
    {
        if (_isShutdown) return;
        _isShutdown = true;

        _settingsWindow?.Close();
        _charAnimTimer?.Stop();
        _topmostTimer?.Stop();
        _hotkey?.Dispose();
        _tray?.Dispose();
        _coordinator?.Dispose();
    }
}
