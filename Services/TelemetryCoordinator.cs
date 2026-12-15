using System.Security.Principal;
using SimpleOverlay.Models;

namespace SimpleOverlay.Services;

/// <summary>
/// Orchestrates all hardware & ETW telemetry providers on a background loop
/// so the WPF overlay UI thread stays 100% non-blocking and lightweight.
/// </summary>
public sealed class TelemetryCoordinator : IDisposable
{
    public CpuTopologyInfo Topology { get; }
    public bool IsElevated { get; }

    private readonly CpuUsageService _cpuUsage;
    private readonly HardwareSensorService _sensors;
    private readonly MemoryDiskService _memDisk;
    private readonly FpsEtwService _fpsEtw;

    private readonly CancellationTokenSource _cts = new();
    private readonly Thread _workerThread;
    private double _observedMaxCpuPowerW;
    private volatile int _pollingIntervalMs = 500;

    public int PollingIntervalMs
    {
        get => _pollingIntervalMs;
        set => _pollingIntervalMs = Math.Clamp(value, 200, 2000);
    }

    public event Action<TelemetrySnapshot>? SnapshotUpdated;

    public TelemetryCoordinator()
    {
        IsElevated = CheckIsElevated();
        Topology = CpuTopologyService.Detect();
        _observedMaxCpuPowerW = GuessCpuPowerLimitW(Topology.ProcessorName);

        _cpuUsage = new CpuUsageService();
        _sensors = new HardwareSensorService();
        _memDisk = new MemoryDiskService();
        _fpsEtw = new FpsEtwService();

        _workerThread = new Thread(PollLoop)
        {
            IsBackground = true,
            Name = "SimpleOverlay-TelemetryLoop"
        };
        _workerThread.Start();
    }

    private void PollLoop()
    {
        // Initial short delay so NtQuerySystemInformation has a clean first delta
        Thread.Sleep(250);

        while (!_cts.IsCancellationRequested)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                var snap = CollectSnapshot();
                SnapshotUpdated?.Invoke(snap);
            }
            catch
            {
                // Never crash background telemetry loop
            }

            int sleepMs = Math.Max(80, _pollingIntervalMs - (int)sw.ElapsedMilliseconds);
            if (_cts.Token.WaitHandle.WaitOne(sleepMs))
                break;
        }
    }

    private TelemetrySnapshot CollectSnapshot()
    {
        var (cpuTotal, perLogical) = _cpuUsage.SampleUsage();
        var fallbackClocks = _cpuUsage.SampleFallbackClocksMHz();
        var sensors = _sensors.Sample();
        var (ramUsed, ramTotal) = _memDisk.SampleRam();
        double diskRead = _memDisk.SampleDiskReadMBs();
        var fps = _fpsEtw.Snapshot();

        // Build per-core telemetry matching exact physical topology (P-cores & E-cores)
        var coreList = new List<CoreTelemetry>(Topology.Cores.Count);
        double pClkSum = 0;
        int pClkCount = 0;
        double eClkSum = 0;
        int eClkCount = 0;

        for (int i = 0; i < Topology.Cores.Count; i++)
        {
            var info = Topology.Cores[i];
            int lp0 = info.LogicalProcessors.Length > 0 ? info.LogicalProcessors[0] : -1;
            int lp1 = info.LogicalProcessors.Length > 1 ? info.LogicalProcessors[1] : -1;

            double t0 = (lp0 >= 0 && lp0 < perLogical.Length) ? perLogical[lp0] : 0;
            double t1 = (lp1 >= 0 && lp1 < perLogical.Length) ? perLogical[lp1] : 0;
            double avg = lp1 >= 0 ? (t0 + t1) / 2.0 : t0;

            double clk = 0;
            if (sensors.CpuCoreClocksMHz.TryGetValue(i, out double sensorClk) && sensorClk > 100)
                clk = sensorClk;
            else if (lp0 >= 0 && lp0 < fallbackClocks.Length)
                clk = fallbackClocks[lp0];

            double? coreTemp = sensors.CpuCoreTempsC.TryGetValue(i, out double ct) ? ct : null;

            if (clk > 100)
            {
                if (info.IsPCore)
                {
                    pClkSum += clk;
                    pClkCount++;
                }
                else
                {
                    eClkSum += clk;
                    eClkCount++;
                }
            }

            coreList.Add(new CoreTelemetry
            {
                Info = info,
                Thread0Usage = t0,
                Thread1Usage = t1,
                CoreUsage = avg,
                ClockMHz = clk,
                TempC = coreTemp
            });
        }

        double pClkAvg = pClkCount > 0 ? pClkSum / pClkCount : 0;
        double eClkAvg = eClkCount > 0 ? eClkSum / eClkCount : 0;

        if (sensors.CpuPackagePowerW.HasValue && sensors.CpuPackagePowerW.Value > _observedMaxCpuPowerW)
        {
            _observedMaxCpuPowerW = Math.Ceiling(sensors.CpuPackagePowerW.Value / 10.0) * 10.0;
        }

        // GPU metrics with OS fallback
        string gpuName = !string.IsNullOrWhiteSpace(sensors.GpuName) ? sensors.GpuName : _memDisk.FallbackGpuName;
        double gpuLoad = sensors.GpuLoad ?? _memDisk.SampleFallbackGpuLoad();
        double vramUsed = sensors.GpuVramUsedGB ?? _memDisk.SampleFallbackVramUsedGB();
        double vramTotal = sensors.GpuVramTotalGB ?? _memDisk.FallbackVramTotalGB;
        if (vramTotal > 0 && vramUsed > vramTotal) vramTotal = Math.Ceiling(vramUsed);

        // Simple CPU-bound vs GPU-bound indicator
        string bound = "--";
        if (fps.IsAvailable)
        {
            if (gpuLoad >= 92) bound = "GPU-bound";
            else if (cpuTotal >= 65 || coreList.Any(c => c.CoreUsage >= 88)) bound = "CPU-bound";
            else bound = "Balanced";
        }

        return new TelemetrySnapshot
        {
            FpsAvailable = fps.IsAvailable,
            FpsRequiresAdmin = fps.RequiresAdmin,
            ActiveProcessName = fps.ProcessName,
            Fps = fps.Fps,
            HasFrameGen = fps.HasFrameGen,
            FrameGenFps = fps.FrameGenFps,
            FrameTimeMs = fps.FrameTimeMs,
            AvgFrameTimeMs = fps.AvgFrameTimeMs,
            Low1PercentFps = fps.Low1PercentFps,
            Low01PercentFps = fps.Low01PercentFps,
            LatencyMs = fps.LatencyMs,
            FrameTimeHistory = fps.History,
            BoundStatus = bound,

            CpuTotalLoad = cpuTotal,
            CpuPClockMHz = pClkAvg,
            CpuEClockMHz = eClkAvg,
            CpuPackageTempC = sensors.CpuPackageTempC,
            CpuPackagePowerW = sensors.CpuPackagePowerW,
            CpuMaxPowerHintW = _observedMaxCpuPowerW,
            Cores = coreList,

            GpuName = gpuName,
            GpuLoad = gpuLoad,
            GpuClockMHz = sensors.GpuClockMHz,
            GpuTempC = sensors.GpuTempC,
            GpuPowerW = sensors.GpuPowerW,
            GpuFanPercent = sensors.GpuFanPercent,

            RamUsedGB = ramUsed,
            RamTotalGB = ramTotal,
            VramUsedGB = vramUsed,
            VramTotalGB = vramTotal,
            DiskReadMBs = diskRead,
            IsElevated = IsElevated
        };
    }

    private static bool CheckIsElevated()
    {
        try
        {
            using var id = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(id);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    private static double GuessCpuPowerLimitW(string cpuName)
    {
        if (cpuName.Contains("14900", StringComparison.OrdinalIgnoreCase)
         || cpuName.Contains("14700", StringComparison.OrdinalIgnoreCase)
         || cpuName.Contains("13900", StringComparison.OrdinalIgnoreCase)
         || cpuName.Contains("13700", StringComparison.OrdinalIgnoreCase))
            return 253;

        if (cpuName.Contains("14600", StringComparison.OrdinalIgnoreCase)
         || cpuName.Contains("13600", StringComparison.OrdinalIgnoreCase))
            return 181;

        if (cpuName.Contains("7950", StringComparison.OrdinalIgnoreCase)
         || cpuName.Contains("9950", StringComparison.OrdinalIgnoreCase))
            return 162;

        if (cpuName.Contains("7800X3D", StringComparison.OrdinalIgnoreCase)
         || cpuName.Contains("9800X3D", StringComparison.OrdinalIgnoreCase))
            return 120;

        if (cpuName.Contains("G", StringComparison.OrdinalIgnoreCase) && cpuName.Contains("Ryzen", StringComparison.OrdinalIgnoreCase))
            return 65;

        return 125;
    }

    public void Dispose()
    {
        _cts.Cancel();
        _workerThread.Join(1200);
        _fpsEtw.Dispose();
        _sensors.Dispose();
        _memDisk.Dispose();
        _cts.Dispose();
    }
}
