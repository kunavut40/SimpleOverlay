using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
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

    // Mini-bar visual references (Card + Pill)
    private readonly Dictionary<int, Border> _pCoreCardBars = new();
    private readonly Dictionary<int, Border> _eCoreCardBars = new();
    private readonly Dictionary<int, Border> _pCorePillBars = new();
    private readonly Dictionary<int, Border> _eCorePillBars = new();
    private readonly List<Border> _gpuCardBars = new();
    private readonly List<Border> _gpuPillBars = new();
    private readonly double[] _gpuHistory = new double[20];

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

        BuildLoadBarVisuals(_coordinator.Topology);
        InitBottomCharacterRunner();

        _tray = new TrayService(_coordinator.IsElevated);
        _tray.OpenSettingsRequested += () => Dispatcher.BeginInvoke(OpenSettingsWindow);
        _tray.ToggleOverlayRequested += () => Dispatcher.BeginInvoke(ToggleVisibility);
        _tray.ToggleMoveModeRequested += () => Dispatcher.BeginInvoke(ToggleMoveMode);
        _tray.LayoutChanged += m => Dispatcher.BeginInvoke(() =>
        {
            _settings.LayoutMode = m;
            ApplyAllSettings(reposition: true);
            _settingsWindow?.SyncFromSettings();
        });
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

        TxtStatusHint.Text = _coordinator.IsElevated ? "Admin" : "ต้องรัน Admin (FPS)";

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
            SnapAndClampToScreen(enableMagnet: _settings.EdgeSnapEnabled);
        }
        else
        {
            ApplyCornerPosition();
        }
        UpdateBorderStyle();

        // Re-apply after initial measure pass so ActualWidth/ActualHeight are exact for TopCenter/TopRight
        Dispatcher.BeginInvoke(() =>
        {
            UpdateLayout();
            if (_settings.UseCustomPosition)
                SnapAndClampToScreen(enableMagnet: _settings.EdgeSnapEnabled);
            else
                ApplyCornerPosition();
            UpdateBorderStyle();
        }, DispatcherPriority.Loaded);

        if (_settings.AutoCheckUpdates)
        {
            _ = RunStartupUpdateCheckAsync();
        }
    }

    #region Animated Bottom Character (from GitHub SimpleOverlay)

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
            if (frameIdx == 3) return 265;
            if (frameIdx == 4) return 240;
            if (frameIdx == 5) return 220;
        }
        return CharacterFrameDurationsMs[frameIdx];
    }

    private static double GetCuboneLungeDistance(double stageW, double spriteW)
        => Math.Min(74.0, Math.Max(44.0, (stageW - spriteW) * 0.34));

    private double ResolveStageWidth()
    {
        if (CharacterStageCanvas.ActualWidth > 40) return CharacterStageCanvas.ActualWidth;
        if (RootBorder.ActualWidth > 60) return RootBorder.ActualWidth - 24;
        return _settings.LayoutMode == HudLayoutMode.MicroPill ? 480 : 262;
    }

    public void TriggerCharacterRun(bool reverse)
    {
        if (!_settings.ShowBottomCharacter || _charAnimTimer == null)
            return;

        if (!_characterFrames.TryGetValue(_settings.SelectedCharacter, out var frames) || frames.Length == 0)
            return;

        CharacterStageCanvas.Visibility = Visibility.Visible;
        double stageW = ResolveStageWidth();
        double spriteW = ImgRunnerCharacter.Width > 0 ? ImgRunnerCharacter.Width : 62.0;
        var runFrames = GetRunFrames(_settings.SelectedCharacter);

        ImgRunnerCharacter.Visibility = Visibility.Visible;
        Canvas.SetTop(ImgRunnerCharacter, 1);

        if (reverse)
        {
            _charReverse = true;
            CharacterFlipTransform.ScaleX = -1;

            if (_charPhase == CharacterAnimPhase.Finished)
            {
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
                _charPhase = CharacterAnimPhase.RunningOut;
                _charRunStep = 0;
                _charFrameElapsedMs = 0;
                ImgRunnerCharacter.Source = frames[runFrames[0]];
            }
        }
        else
        {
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
            CharacterStageCanvas.Visibility = Visibility.Collapsed;
            return;
        }

        if (!_characterFrames.TryGetValue(_settings.SelectedCharacter, out var frames) || frames.Length == 0)
            return;

        const double dtMs = 33.0;
        double spriteW = ImgRunnerCharacter.Width > 0 ? ImgRunnerCharacter.Width : 62.0;
        double stageW = ResolveStageWidth();
        double centerTargetX = Math.Max(6, (stageW - spriteW) * 0.5);
        double dir = _charReverse ? 1.0 : -1.0;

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

                if (_settings.SelectedCharacter == OverlayCharacter.Cubone)
                {
                    double t = Math.Clamp(_charFrameElapsedMs / curDurMs, 0.0, 1.0);
                    double totalDelta = centerTargetX - _cuboneTripStartX;
                    if (curFrameIdx == 3)
                    {
                        _charX = _cuboneTripStartX + totalDelta * (0.68 * t);
                        double arcY = 1.0 - 6.0 * Math.Sin(t * Math.PI);
                        Canvas.SetLeft(ImgRunnerCharacter, _charX);
                        Canvas.SetTop(ImgRunnerCharacter, arcY);
                    }
                    else if (curFrameIdx == 4)
                    {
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
                    CharacterStageCanvas.Visibility = Visibility.Collapsed;
                    _charAnimTimer.Stop();
                }
                Canvas.SetLeft(ImgRunnerCharacter, _charX);
                break;

            case CharacterAnimPhase.Finished:
                ImgRunnerCharacter.Visibility = Visibility.Collapsed;
                CharacterStageCanvas.Visibility = Visibility.Collapsed;
                _charAnimTimer.Stop();
                break;
        }
    }

    #endregion

    #region Auto-Update & Settings Window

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
        foreach (HudTheme theme in Enum.GetValues<HudTheme>())
        {
            _settings.Theme = theme;
            ApplyAllSettings(reposition: false);
            _settingsWindow?.SyncFromSettings();
        }
        _settings.Theme = HudTheme.Classic;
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
        _settings.LayoutMode = d.LayoutMode;
        _settings.UseCustomPosition = false;
        _settings.Corner = d.Corner;
        _settings.Scale = d.Scale;
        _settings.EdgeSnapEnabled = d.EdgeSnapEnabled;
        _settings.TopEdgeFit = d.TopEdgeFit;
        _settings.Theme = d.Theme;
        _settings.BackgroundOpacity = d.BackgroundOpacity;
        _settings.TextOpacity = d.TextOpacity;
        _settings.CrispTextMode = d.CrispTextMode;
        _settings.TextOutlineShadow = d.TextOutlineShadow;
        _settings.CornerRadius = d.CornerRadius;
        _settings.ShowFrametimeGraph = d.ShowFrametimeGraph;
        _settings.ShowCoresGraph = d.ShowCoresGraph;
        _settings.ShowPower = d.ShowPower;
        _settings.ShowClock = d.ShowClock;
        _settings.ShowMemorySection = d.ShowMemorySection;
        _settings.ShowBottomCharacter = d.ShowBottomCharacter;
        _settings.SelectedCharacter = d.SelectedCharacter;
        _settings.PollingIntervalMs = d.PollingIntervalMs;
        _settings.ThermalAlertColors = d.ThermalAlertColors;
        _settings.AutoCheckUpdates = d.AutoCheckUpdates;
        _settings.AutoInstallUpdates = d.AutoInstallUpdates;

        ApplyAllSettings(reposition: true);
        ApplyCornerPosition();
        UpdateBorderStyle();
        SaveCurrentSettings();
    }

    private void SnapToCorner(OverlayCorner corner)
    {
        _settings.Corner = corner;
        _settings.UseCustomPosition = false;
        UpdateLayout();
        ApplyCornerPosition();
        UpdateBorderStyle();
        SaveCurrentSettings();
    }

    #endregion

    #region Layout, Theme & Minimal Bar Builders

    private void ApplyAllSettings(bool reposition)
    {
        ApplyTheme(_settings.Theme, _settings.BackgroundOpacity, _settings.LayoutMode);

        HudScaleTransform.ScaleX = _settings.Scale;
        HudScaleTransform.ScaleY = _settings.Scale;

        bool isPill = _settings.LayoutMode == HudLayoutMode.MicroPill;

        PanelMicroPill.Visibility = isPill ? Visibility.Visible : Visibility.Collapsed;
        PanelCard.Visibility = isPill ? Visibility.Collapsed : Visibility.Visible;

        // Pill toggles
        var powerVis = _settings.ShowPower ? Visibility.Visible : Visibility.Collapsed;
        var clockVis = _settings.ShowClock ? Visibility.Visible : Visibility.Collapsed;

        TxtPillGpuPower.Visibility = powerVis;
        TxtPillCpuPower.Visibility = powerVis;
        TxtGpuPower.Visibility = powerVis;
        TxtCpuPower.Visibility = powerVis;

        PillCoresBlock.Visibility = (_settings.ShowCoresGraph || _settings.ShowClock) ? Visibility.Visible : Visibility.Collapsed;
        PillPCoresBars.Visibility = _settings.ShowCoresGraph ? Visibility.Visible : Visibility.Collapsed;
        PillECoresBars.Visibility = _settings.ShowCoresGraph ? Visibility.Visible : Visibility.Collapsed;
        PillGpuBars.Visibility = _settings.ShowCoresGraph ? Visibility.Visible : Visibility.Collapsed;
        TxtPillPClock.Visibility = clockVis;
        TxtPillEClock.Visibility = clockVis;
        TxtPillGpuClock.Visibility = clockVis;

        // Card toggles + dynamic width collapse when bar graphs are turned off
        GraphCanvas.Visibility = _settings.ShowFrametimeGraph ? Visibility.Visible : Visibility.Collapsed;
        SectionLoadGraphs.Visibility = (_settings.ShowCoresGraph || _settings.ShowClock) ? Visibility.Visible : Visibility.Collapsed;
        PCoresBarsPanel.Visibility = _settings.ShowCoresGraph ? Visibility.Visible : Visibility.Collapsed;
        ECoresBarsPanel.Visibility = _settings.ShowCoresGraph ? Visibility.Visible : Visibility.Collapsed;
        GpuBarsPanel.Visibility = _settings.ShowCoresGraph ? Visibility.Visible : Visibility.Collapsed;
        TxtPClock.Visibility = clockVis;
        TxtEClock.Visibility = clockVis;
        TxtGpuClock.Visibility = clockVis;

        if (_settings.ShowCoresGraph)
        {
            PanelCard.Width = 304;
            PanelCard.MinWidth = 304;
            ColPMid.Width = new GridLength(1, GridUnitType.Star);
            ColEMid.Width = new GridLength(1, GridUnitType.Star);
            ColGMid.Width = new GridLength(1, GridUnitType.Star);
            PanelPRight.HorizontalAlignment = System.Windows.HorizontalAlignment.Right;
            PanelERight.HorizontalAlignment = System.Windows.HorizontalAlignment.Right;
            PanelGRight.HorizontalAlignment = System.Windows.HorizontalAlignment.Right;
        }
        else
        {
            // Shrink horizontally and pull P/E/GPU numbers neatly to the left to eliminate wasted gap
            PanelCard.Width = double.NaN;
            PanelCard.MinWidth = _settings.ShowPower ? 246 : 204;
            ColPMid.Width = new GridLength(6);
            ColEMid.Width = new GridLength(6);
            ColGMid.Width = new GridLength(6);
            PanelPRight.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
            PanelERight.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
            PanelGRight.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
        }

        SectionMemory.Visibility = _settings.ShowMemorySection ? Visibility.Visible : Visibility.Collapsed;
        MoveHintBar.Visibility = _isMoveMode ? Visibility.Visible : Visibility.Collapsed;

        // Text clarity / opacity / sharpness / optional outline shadow
        ContentStack.Opacity = Math.Clamp(_settings.TextOpacity, 0.40, 1.00);
        TextOptions.SetTextFormattingMode(RootBorder, _settings.CrispTextMode ? TextFormattingMode.Display : TextFormattingMode.Ideal);
        TextOptions.SetTextRenderingMode(RootBorder, TextRenderingMode.Grayscale);

        if (_settings.TextOutlineShadow)
        {
            ContentStack.Effect = new DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = 2.0,
                ShadowDepth = 1,
                Direction = 315,
                Opacity = 0.85
            };
        }
        else
        {
            ContentStack.Effect = null;
        }

        if (!_settings.ShowBottomCharacter)
        {
            _charAnimTimer?.Stop();
            _charPhase = CharacterAnimPhase.Finished;
            ImgRunnerCharacter.Visibility = Visibility.Collapsed;
            CharacterStageCanvas.Visibility = Visibility.Collapsed;
        }

        if (_coordinator != null)
        {
            _coordinator.PollingIntervalMs = _settings.PollingIntervalMs;
        }

        if (reposition)
        {
            UpdateLayout();
            if (_settings.TopEdgeFit && _settings.UseCustomPosition)
            {
                var bounds = GetCurrentMonitorDipBounds();
                if (Top <= bounds.Top + 32.0) Top = bounds.Top;
            }

            if (_settings.UseCustomPosition)
                SnapAndClampToScreen(enableMagnet: _settings.EdgeSnapEnabled);
            else
                ApplyCornerPosition();
        }

        UpdateBorderStyle();
        SaveCurrentSettings();
    }

    private void UpdateBorderStyle()
    {
        bool isOsd = _settings.LayoutMode == HudLayoutMode.TextOnlyOsd;
        bool isPill = _settings.LayoutMode == HudLayoutMode.MicroPill;
        bool isZeroOpacity = _settings.BackgroundOpacity <= 0.02;
        bool cleanOsdSurface = isOsd || isZeroOpacity;
        var bounds = GetCurrentMonitorDipBounds();
        bool atTop = _settings.TopEdgeFit && Math.Abs(Top - bounds.Top) <= 2.5;

        if (cleanOsdSurface)
        {
            RootBorder.Padding = atTop
                ? new Thickness(6, 2, 6, 4)
                : (isPill ? new Thickness(8, 4, 8, 4) : new Thickness(6, 4, 6, 4));
            RootBorder.CornerRadius = new CornerRadius(6);
            RootBorder.BorderThickness = _isMoveMode ? new Thickness(1.5) : new Thickness(0);
            RootBorder.Background = System.Windows.Media.Brushes.Transparent;
            if (!_isMoveMode)
                RootBorder.BorderBrush = System.Windows.Media.Brushes.Transparent;
            return;
        }

        RootBorder.SetResourceReference(Border.BackgroundProperty, "HudBg");
        RootBorder.SetResourceReference(Border.BorderBrushProperty, _isMoveMode ? "AccentBlue" : "HudBorder");

        double r = isPill ? Math.Max(_settings.CornerRadius, 18) : _settings.CornerRadius;
        if (atTop)
        {
            RootBorder.Padding = isPill ? new Thickness(12, 4, 12, 5) : new Thickness(11, 5, 11, 8);
            double bottomR = isPill ? 12 : Math.Max(r, 8);
            RootBorder.CornerRadius = new CornerRadius(0, 0, bottomR, bottomR);
            RootBorder.BorderThickness = _isMoveMode ? new Thickness(1.5) : new Thickness(1, 0, 1, 1);
        }
        else
        {
            RootBorder.Padding = isPill ? new Thickness(14, 6, 14, 6) : new Thickness(12, 10, 12, 10);
            RootBorder.CornerRadius = new CornerRadius(r);
            RootBorder.BorderThickness = _isMoveMode ? new Thickness(1.5) : new Thickness(1);
        }
    }

    private void ApplyTheme(HudTheme theme, double opacity, HudLayoutMode mode)
    {
        double clampedOpacity = mode == HudLayoutMode.TextOnlyOsd ? 0.0 : Math.Clamp(opacity, 0.0, 0.90);
        byte bgAlpha = (byte)Math.Round(clampedOpacity * 255.0);
        double borderScale = Math.Clamp(clampedOpacity / 0.35, 0.0, 1.0);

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

        static SolidColorBrush ScaledBorderHex(string hex, double factor)
        {
            var c = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex);
            byte a = (byte)Math.Round(c.A * factor);
            var br = new SolidColorBrush(System.Windows.Media.Color.FromArgb(a, c.R, c.G, c.B));
            br.Freeze();
            return br;
        }

        // Background stays optional dark glass (0% = clean borderless OSD like MSI Afterburner)
        Resources["HudBg"] = BrushOf(bgAlpha, 13, 17, 23);
        Resources["HudBorder"] = ScaledBorderHex("#28FFFFFF", borderScale);
        Resources["DividerBrush"] = Hex("#28FFFFFF");
        Resources["TrackBg"] = Hex("#30FFFFFF");

        // MSI Afterburner-inspired high-visibility text color themes (never black text)
        switch (theme)
        {
            case HudTheme.AfterburnerOrange:
                Resources["TextMain"] = Hex("#FFD180");
                Resources["TextMuted"] = Hex("#FFB74D");
                Resources["AccentBlue"] = Hex("#FF7A1A");
                Resources["GraphFillBrush"] = Hex("#34FF7A1A");
                Resources["AccentOrange"] = Hex("#FF8F00");
                Resources["AccentPurple"] = Hex("#FFA726");
                Resources["AccentPLabel"] = Hex("#FFB74D");
                Resources["AccentTeal"] = Hex("#FFCA28");
                Resources["AccentELabel"] = Hex("#FFE082");
                break;

            case HudTheme.RivaCyan:
                Resources["TextMain"] = Hex("#E0F7FF");
                Resources["TextMuted"] = Hex("#7CE8FF");
                Resources["AccentBlue"] = Hex("#00E5FF");
                Resources["GraphFillBrush"] = Hex("#3400E5FF");
                Resources["AccentOrange"] = Hex("#26C6DA");
                Resources["AccentPurple"] = Hex("#40C4FF");
                Resources["AccentPLabel"] = Hex("#80D8FF");
                Resources["AccentTeal"] = Hex("#18FFFF");
                Resources["AccentELabel"] = Hex("#84FFFF");
                break;

            case HudTheme.MatrixGreen:
                Resources["TextMain"] = Hex("#DCFFE6");
                Resources["TextMuted"] = Hex("#86EFAC");
                Resources["AccentBlue"] = Hex("#39FF14");
                Resources["GraphFillBrush"] = Hex("#3039FF14");
                Resources["AccentOrange"] = Hex("#4ADE80");
                Resources["AccentPurple"] = Hex("#22C55E");
                Resources["AccentPLabel"] = Hex("#86EFAC");
                Resources["AccentTeal"] = Hex("#34D399");
                Resources["AccentELabel"] = Hex("#6EE7B7");
                break;

            case HudTheme.FrapsYellow:
                Resources["TextMain"] = Hex("#FFFBEB");
                Resources["TextMuted"] = Hex("#FDE047");
                Resources["AccentBlue"] = Hex("#FFD60A");
                Resources["GraphFillBrush"] = Hex("#32FFD60A");
                Resources["AccentOrange"] = Hex("#FBBF24");
                Resources["AccentPurple"] = Hex("#FACC15");
                Resources["AccentPLabel"] = Hex("#FEF08A");
                Resources["AccentTeal"] = Hex("#EAB308");
                Resources["AccentELabel"] = Hex("#FDE047");
                break;

            case HudTheme.PureWhite:
                Resources["TextMain"] = Hex("#FFFFFF");
                Resources["TextMuted"] = Hex("#E2E8F0");
                Resources["AccentBlue"] = Hex("#FFFFFF");
                Resources["GraphFillBrush"] = Hex("#28FFFFFF");
                Resources["AccentOrange"] = Hex("#F8FAFC");
                Resources["AccentPurple"] = Hex("#F1F5F9");
                Resources["AccentPLabel"] = Hex("#FFFFFF");
                Resources["AccentTeal"] = Hex("#E2E8F0");
                Resources["AccentELabel"] = Hex("#F8FAFC");
                break;

            case HudTheme.Classic:
            default:
                Resources["TextMain"] = Hex("#FFFFFF");
                Resources["TextMuted"] = Hex("#CBD5E1");
                Resources["AccentBlue"] = Hex("#38BDF8");
                Resources["GraphFillBrush"] = Hex("#3038BDF8");
                Resources["AccentOrange"] = Hex("#FF9F43");
                Resources["AccentPurple"] = Hex("#93A3FF");
                Resources["AccentPLabel"] = Hex("#B8C4FF");
                Resources["AccentTeal"] = Hex("#2DD4BF");
                Resources["AccentELabel"] = Hex("#5EEAD4");
                break;
        }

        // Semantic thermal alert colors (CPU/GPU °C only)
        Resources["TempCool"] = Hex("#4ADE80");
        Resources["TempWarm"] = Hex("#FACC15");
        Resources["TempHot"] = Hex("#FB923C");
        Resources["TempCrit"] = Hex("#F87171");

        if (_isMoveMode)
            RootBorder.SetResourceReference(Border.BorderBrushProperty, "AccentBlue");
        else if (clampedOpacity <= 0.02)
            RootBorder.BorderBrush = System.Windows.Media.Brushes.Transparent;
        else
            RootBorder.SetResourceReference(Border.BorderBrushProperty, "HudBorder");
    }

    private void BuildLoadBarVisuals(CpuTopologyInfo topo)
    {
        PCoresBarsPanel.Children.Clear();
        ECoresBarsPanel.Children.Clear();
        GpuBarsPanel.Children.Clear();
        PillPCoresBars.Children.Clear();
        PillECoresBars.Children.Clear();
        PillGpuBars.Children.Clear();

        _pCoreCardBars.Clear();
        _eCoreCardBars.Clear();
        _pCorePillBars.Clear();
        _eCorePillBars.Clear();
        _gpuCardBars.Clear();
        _gpuPillBars.Clear();

        var pCores = topo.IsHybrid ? topo.Cores.Where(c => c.IsPCore).ToList() : topo.Cores;
        var eCores = topo.IsHybrid ? topo.Cores.Where(c => !c.IsPCore).ToList() : new List<PhysicalCoreInfo>();

        TxtPCoresCount.Text = $"{pCores.Count}C";
        foreach (var c in pCores)
        {
            var cardBar = CreateStretchMiniBar(PCoresBarsPanel, "AccentPurple", height: 15, marginX: 1.5);
            _pCoreCardBars[c.CoreIndex] = cardBar;

            var pillBar = CreateMiniBar(PillPCoresBars, "AccentPurple", width: 3.5, height: 12, marginRight: 1.5);
            _pCorePillBars[c.CoreIndex] = pillBar;
        }

        if (eCores.Count > 0)
        {
            RowECores.Visibility = Visibility.Visible;
            PillECoresGroup.Visibility = Visibility.Visible;
            TxtECoresCount.Text = $"{eCores.Count}C";
            foreach (var c in eCores)
            {
                var cardBar = CreateStretchMiniBar(ECoresBarsPanel, "AccentTeal", height: 15, marginX: 1.0);
                _eCoreCardBars[c.CoreIndex] = cardBar;

                var pillBar = CreateMiniBar(PillECoresBars, "AccentTeal", width: 3, height: 12, marginRight: 1.5);
                _eCorePillBars[c.CoreIndex] = pillBar;
            }
        }
        else
        {
            RowECores.Visibility = Visibility.Collapsed;
            PillECoresGroup.Visibility = Visibility.Collapsed;
        }

        for (int i = 0; i < _gpuHistory.Length; i++)
        {
            _gpuCardBars.Add(CreateStretchMiniBar(GpuBarsPanel, "AccentOrange", height: 15, marginX: 0.7));
        }
        for (int i = 0; i < 8; i++)
        {
            _gpuPillBars.Add(CreateMiniBar(PillGpuBars, "AccentOrange", width: 3.5, height: 12, marginRight: 1.5));
        }
    }

    private static Border CreateStretchMiniBar(System.Windows.Controls.Panel host, string accentKey, double height, double marginX)
    {
        var track = new Border
        {
            Height = height,
            CornerRadius = new CornerRadius(1.5),
            Margin = new Thickness(marginX, 0, marginX, 0),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch,
            ClipToBounds = true
        };
        track.SetResourceReference(Border.BackgroundProperty, "TrackBg");

        var fill = new Border
        {
            Height = 2,
            CornerRadius = new CornerRadius(1.5),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Bottom
        };
        fill.SetResourceReference(Border.BackgroundProperty, accentKey);

        track.Child = fill;
        host.Children.Add(track);
        return fill;
    }

    private static Border CreateMiniBar(System.Windows.Controls.Panel host, string accentKey, double width, double height, double marginRight)
    {
        var track = new Border
        {
            Width = width,
            Height = height,
            CornerRadius = new CornerRadius(1.5),
            Margin = new Thickness(0, 0, marginRight, 0),
            ClipToBounds = true
        };
        track.SetResourceReference(Border.BackgroundProperty, "TrackBg");

        var fill = new Border
        {
            Width = width,
            Height = 2,
            CornerRadius = new CornerRadius(1.5),
            VerticalAlignment = VerticalAlignment.Bottom
        };
        fill.SetResourceReference(Border.BackgroundProperty, accentKey);

        track.Child = fill;
        host.Children.Add(track);
        return fill;
    }

    #endregion

    #region Telemetry Rendering

    private void RenderSnapshot(TelemetrySnapshot s)
    {
        string fpsText = s.FpsAvailable ? $"{Math.Round(s.Fps)}" : "--";
        string msValText = s.FpsAvailable ? $"{s.FrameTimeMs:F1}" : "--";
        string low1Text = s.FpsAvailable ? $"{Math.Round(s.Low1PercentFps)}" : "--";

        // Hero + Pill FPS (with real-time DLSS / Frame Generation FPS in parentheses when active)
        TxtFps.Text = fpsText;
        TxtFrameTimeVal.Text = msValText;
        TxtLow1.Text = low1Text;
        TxtPillFps.Text = fpsText;
        TxtPillMsVal.Text = msValText;

        if (s.FpsAvailable && s.HasFrameGen && s.FrameGenFps > 0)
        {
            string fgText = $"({Math.Round(s.FrameGenFps)})";
            TxtFgFps.Text = fgText;
            TxtFgFps.Visibility = Visibility.Visible;
            TxtPillFgFps.Text = $" {fgText}";
            TxtPillFgFps.Visibility = Visibility.Visible;
        }
        else
        {
            TxtFgFps.Visibility = Visibility.Collapsed;
            TxtPillFgFps.Visibility = Visibility.Collapsed;
        }

        if (s.FpsAvailable && _settings.ShowFrametimeGraph)
        {
            RenderFrametimeGraph(s.FrameTimeHistory);
        }
        else
        {
            GraphLine.Points.Clear();
            GraphFill.Points.Clear();
        }

        // GPU Summary (Load + Temp-colored °C + Power W)
        string gpuLoadStr = $"{Math.Round(s.GpuLoad)}%";
        string gpuTempStr = s.GpuTempC.HasValue ? $" {Math.Round(s.GpuTempC.Value)}°" : " --°";
        string gpuPwrStr = s.GpuPowerW.HasValue ? $" {Math.Round(s.GpuPowerW.Value)}W" : " --W";

        TxtGpuLoad.Text = gpuLoadStr;
        TxtGpuLoadRow.Text = gpuLoadStr;
        TxtGpuTemp.Text = gpuTempStr;
        TxtGpuPower.Text = gpuPwrStr;
        ApplyTempColor(TxtGpuTemp, s.GpuTempC);

        TxtPillGpuLoad.Text = gpuLoadStr;
        TxtPillGpuTemp.Text = gpuTempStr;
        TxtPillGpuPower.Text = gpuPwrStr;
        ApplyTempColor(TxtPillGpuTemp, s.GpuTempC);

        // GPU History Bars (20 fine bars on Card, latest 8 on Pill) + Realtime Clock
        Array.Copy(_gpuHistory, 1, _gpuHistory, 0, _gpuHistory.Length - 1);
        _gpuHistory[^1] = Math.Clamp(s.GpuLoad, 0, 100);
        for (int i = 0; i < _gpuHistory.Length; i++)
        {
            double ratio = _gpuHistory[i] / 100.0;
            _gpuCardBars[i].Height = Math.Max(2.0, ratio * 15.0);
        }
        int pillOffset = _gpuHistory.Length - _gpuPillBars.Count;
        for (int i = 0; i < _gpuPillBars.Count; i++)
        {
            double ratio = _gpuHistory[pillOffset + i] / 100.0;
            _gpuPillBars[i].Height = Math.Max(2.0, ratio * 12.0);
        }

        string gpuClkStr = s.GpuClockMHz.HasValue ? $"{Math.Round(s.GpuClockMHz.Value):F0}M" : "--M";
        TxtGpuClock.Text = gpuClkStr;
        TxtPillGpuClock.Text = gpuClkStr;

        // CPU Summary (Load + Temp-colored °C + Power W)
        string cpuLoadStr = $"{Math.Round(s.CpuTotalLoad)}%";
        string cpuTempStr = s.CpuPackageTempC.HasValue ? $" {Math.Round(s.CpuPackageTempC.Value)}°" : " --°";
        string cpuPwrStr = s.CpuPackagePowerW.HasValue ? $" {Math.Round(s.CpuPackagePowerW.Value)}W" : " --W";

        TxtCpuLoad.Text = cpuLoadStr;
        TxtCpuTemp.Text = cpuTempStr;
        TxtCpuPower.Text = cpuPwrStr;
        ApplyTempColor(TxtCpuTemp, s.CpuPackageTempC);

        TxtPillCpuLoad.Text = cpuLoadStr;
        TxtPillCpuTemp.Text = cpuTempStr;
        TxtPillCpuPower.Text = cpuPwrStr;
        ApplyTempColor(TxtPillCpuTemp, s.CpuPackageTempC);

        // P-Cores & E-Cores Mini Bars + Realtime Clocks
        double pSum = 0, pClkSum = 0; int pCnt = 0, pClkCnt = 0;
        double eSum = 0, eClkSum = 0; int eCnt = 0, eClkCnt = 0;

        foreach (var c in s.Cores)
        {
            double ratio = Math.Clamp(c.CoreUsage, 0, 100) / 100.0;
            if (_pCoreCardBars.TryGetValue(c.Info.CoreIndex, out var pCard))
                pCard.Height = Math.Max(2.0, ratio * 15.0);
            if (_pCorePillBars.TryGetValue(c.Info.CoreIndex, out var pPill))
                pPill.Height = Math.Max(2.0, ratio * 12.0);

            if (_eCoreCardBars.TryGetValue(c.Info.CoreIndex, out var eCard))
                eCard.Height = Math.Max(2.0, ratio * 15.0);
            if (_eCorePillBars.TryGetValue(c.Info.CoreIndex, out var ePill))
                ePill.Height = Math.Max(2.0, ratio * 12.0);

            if (c.Info.IsPCore || !(_coordinator?.Topology.IsHybrid ?? false))
            {
                pSum += c.CoreUsage; pCnt++;
                if (c.ClockMHz > 100) { pClkSum += c.ClockMHz; pClkCnt++; }
            }
            else
            {
                eSum += c.CoreUsage; eCnt++;
                if (c.ClockMHz > 100) { eClkSum += c.ClockMHz; eClkCnt++; }
            }
        }

        double pClockMHz = s.CpuPClockMHz > 100 ? s.CpuPClockMHz : (pClkCnt > 0 ? pClkSum / pClkCnt : 0);
        double eClockMHz = s.CpuEClockMHz > 100 ? s.CpuEClockMHz : (eClkCnt > 0 ? eClkSum / eClkCnt : 0);

        TxtPCoresAvg.Text = pCnt > 0 ? $"{Math.Round(pSum / pCnt)}%" : "--%";
        string pClkStr = pClockMHz > 100 ? $"{pClockMHz / 1000.0:F1}G" : "--G";
        TxtPClock.Text = pClkStr;
        TxtPillPClock.Text = pClkStr;

        if (eCnt > 0)
        {
            TxtECoresAvg.Text = $"{Math.Round(eSum / eCnt)}%";
            string eClkStr = eClockMHz > 100 ? $"{eClockMHz / 1000.0:F1}G" : "--G";
            TxtEClock.Text = eClkStr;
            TxtPillEClock.Text = eClkStr;
        }

        // Memory (VRAM / RAM)
        if (_settings.ShowMemorySection)
        {
            TxtVram.Text = $"{s.VramUsedGB:F1}G";
            TxtRam.Text = $"{s.RamUsedGB:F1}G";
        }
    }

    private void ApplyTempColor(TextBlock target, double? tempC)
    {
        if (!_settings.ThermalAlertColors || !tempC.HasValue)
        {
            target.SetResourceReference(TextBlock.ForegroundProperty, "TempCool");
            return;
        }

        string key = tempC.Value switch
        {
            >= 85.0 => "TempCrit",
            >= 75.0 => "TempHot",
            >= 60.0 => "TempWarm",
            _ => "TempCool"
        };
        target.SetResourceReference(TextBlock.ForegroundProperty, key);
    }

    private void RenderFrametimeGraph(double[] history)
    {
        if (history.Length < 2) return;

        const double w = 82.0;
        const double h = 18.0;

        double maxVal = Math.Max(20.0, history.Max() * 1.15);
        var linePts = new PointCollection(history.Length);
        var fillPts = new PointCollection(history.Length + 2);

        double step = w / (history.Length - 1);
        for (int i = 0; i < history.Length; i++)
        {
            double x = i * step;
            double y = Math.Clamp(h - (history[i] / maxVal) * (h - 3.0) - 1.5, 1.5, h - 1.5);
            var pt = new System.Windows.Point(x, y);
            linePts.Add(pt);
            fillPts.Add(pt);
        }

        fillPts.Add(new System.Windows.Point(w, h));
        fillPts.Add(new System.Windows.Point(0, h));

        GraphLine.Points = linePts;
        GraphFill.Points = fillPts;
    }

    #endregion

    #region Window Positioning, Hotkeys & Move Mode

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
            MoveHintBar.Visibility = Visibility.Visible;
            RootBorder.SetResourceReference(Border.BorderBrushProperty, "AccentBlue");
            RootBorder.Cursor = System.Windows.Input.Cursors.SizeAll;
            UpdateBorderStyle();
            Activate();
            Focus();
        }
        else
        {
            MoveHintBar.Visibility = Visibility.Collapsed;
            RootBorder.SetResourceReference(Border.BorderBrushProperty, "HudBorder");
            RootBorder.Cursor = System.Windows.Input.Cursors.Arrow;
            UpdateBorderStyle();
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
            UpdateBorderStyle();
            SaveCurrentSettings();
        }
        catch { }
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
            UpdateBorderStyle();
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
        double w = ActualWidth > 0 ? ActualWidth : 286 * _settings.Scale;
        double h = ActualHeight > 0 ? ActualHeight : 190 * _settings.Scale;

        switch (_settings.Corner)
        {
            case OverlayCorner.TopLeft:
                Left = bounds.Left;
                Top = bounds.Top;
                break;
            case OverlayCorner.TopCenter:
                Left = bounds.Left + Math.Round((bounds.Width - w) * 0.5);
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
        const double magnetThreshold = 28.0;
        var bounds = GetCurrentMonitorDipBounds();
        double w = ActualWidth > 0 ? ActualWidth : 286 * _settings.Scale;
        double h = ActualHeight > 0 ? ActualHeight : 190 * _settings.Scale;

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
        catch { }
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

    #endregion
}
