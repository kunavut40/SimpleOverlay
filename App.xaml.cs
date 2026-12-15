using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using SimpleOverlay.Models;
using SimpleOverlay.Services;

namespace SimpleOverlay;

public partial class App : System.Windows.Application
{
    private MainWindow? _mainWindow;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;

        // Clean up leftover DLLs from older non-single-file versions automatically
        UpdateService.CleanupLegacyRuntimeFiles();

        if (e.Args.Any(a => a.Equals("--diag", StringComparison.OrdinalIgnoreCase)))
        {
            RunDiagnosticsAndExit();
            return;
        }

        _mainWindow = new MainWindow();
        _mainWindow.Show();

        if (e.Args.Any(a => a.Equals("--test-settings", StringComparison.OrdinalIgnoreCase)))
        {
            Dispatcher.BeginInvoke(async () =>
            {
                await Task.Delay(300);
                _mainWindow.OpenSettingsForTest();
                await Task.Delay(300);
                _mainWindow.ShutdownCleanly();
                Shutdown(0);
            });
        }
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        LogCrash(e.Exception);
        System.Windows.MessageBox.Show(
            $"เกิดข้อผิดพลาดใน SimpleOverlay:\n{e.Exception.Message}\n\nรายละเอียดถูกบันทึกไว้ที่ simpleoverlay_error.log",
            "SimpleOverlay Error",
            MessageBoxButton.OK,
            MessageBoxImage.Error);
        e.Handled = true;
    }

    private static void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
        {
            LogCrash(ex);
        }
    }

    private static void LogCrash(Exception ex)
    {
        try
        {
            string logPath = Path.Combine(AppContext.BaseDirectory, "simpleoverlay_error.log");
            File.AppendAllText(logPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}]\n{ex}\n\n");
        }
        catch { }
    }

    private void RunDiagnosticsAndExit()
    {
        using var coord = new TelemetryCoordinator();
        TelemetrySnapshot? snap = null;
        using var gate = new ManualResetEventSlim(false);

        coord.SnapshotUpdated += s =>
        {
            snap = s;
            gate.Set();
        };

        gate.Wait(3500);

        var sb = new StringBuilder();
        var t = coord.Topology;
        sb.AppendLine($"CPU: {t.ProcessorName}");
        sb.AppendLine($"Topology: {t.PhysicalCoreCount}C / {t.LogicalProcessorCount}T | L3: {t.L3CacheMB} MB | Hybrid: {t.IsHybrid} ({t.PCoreCount}P+{t.ECoreCount}E)");
        foreach (var c in t.Cores)
        {
            sb.AppendLine($"  {c.Label} (Eff={c.EfficiencyClass}, IsP={c.IsPCore}) -> LPs: [{string.Join(",", c.LogicalProcessors)}]");
        }

        if (snap != null)
        {
            sb.AppendLine("--- LIVE SNAPSHOT ---");
            sb.AppendLine($"Elevated: {snap.IsElevated} | FpsAvail: {snap.FpsAvailable} | FpsReqAdmin: {snap.FpsRequiresAdmin}");
            sb.AppendLine($"CPU Load: {snap.CpuTotalLoad:F1}% | PClk: {snap.CpuPClockMHz:F0} MHz | EClk: {snap.CpuEClockMHz:F0} MHz | Temp: {snap.CpuPackageTempC} C | Power: {snap.CpuPackagePowerW} W");
            sb.AppendLine($"GPU: {snap.GpuName} | Load: {snap.GpuLoad:F1}% | Clk: {snap.GpuClockMHz} MHz | Temp: {snap.GpuTempC} C | Power: {snap.GpuPowerW} W | Fan: {snap.GpuFanPercent}%");
            sb.AppendLine($"RAM: {snap.RamUsedGB:F1} / {snap.RamTotalGB:F1} GB | VRAM: {snap.VramUsedGB:F2} / {snap.VramTotalGB:F2} GB | Disk: {snap.DiskReadMBs:F2} MB/s");
            foreach (var ct in snap.Cores)
            {
                sb.AppendLine($"  {ct.Info.Label}: T0={ct.Thread0Usage:F0}% T1={ct.Thread1Usage:F0}% Avg={ct.CoreUsage:F0}% Clk={ct.ClockMHz:F0} MHz Temp={ct.TempC}");
            }
        }

        string outPath = Path.Combine(AppContext.BaseDirectory, "simpleoverlay_diag.txt");
        File.WriteAllText(outPath, sb.ToString());
        Shutdown(0);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _mainWindow?.ShutdownCleanly();
        base.OnExit(e);
    }
}
