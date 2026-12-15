namespace SimpleOverlay.Models;

public sealed class PhysicalCoreInfo
{
    public int CoreIndex { get; init; }
    public string Label { get; init; } = "";
    public bool IsPCore { get; init; }
    public bool IsHybrid { get; init; }
    public byte EfficiencyClass { get; init; }
    public int[] LogicalProcessors { get; init; } = Array.Empty<int>();
}

public sealed class CpuTopologyInfo
{
    public string ProcessorName { get; init; } = "Unknown CPU";
    public int PhysicalCoreCount { get; init; }
    public int LogicalProcessorCount { get; init; }
    public int L3CacheMB { get; init; }
    public bool IsHybrid { get; init; }
    public int PCoreCount { get; init; }
    public int ECoreCount { get; init; }
    public List<PhysicalCoreInfo> Cores { get; init; } = new();
}

public sealed class CoreTelemetry
{
    public PhysicalCoreInfo Info { get; init; } = null!;
    public double Thread0Usage { get; set; }
    public double Thread1Usage { get; set; }
    public double CoreUsage { get; set; }
    public double ClockMHz { get; set; }
    public double? TempC { get; set; }
}

public sealed class TelemetrySnapshot
{
    // FPS & Frametime
    public bool FpsAvailable { get; set; }
    public bool FpsRequiresAdmin { get; set; }
    public string ActiveProcessName { get; set; } = "";
    public double Fps { get; set; }
    public bool HasFrameGen { get; set; }
    public double FrameGenFps { get; set; }
    public double FrameTimeMs { get; set; }
    public double AvgFrameTimeMs { get; set; }
    public double Low1PercentFps { get; set; }
    public double Low01PercentFps { get; set; }
    public double LatencyMs { get; set; }
    public double[] FrameTimeHistory { get; set; } = Array.Empty<double>();
    public string BoundStatus { get; set; } = "--";

    // CPU
    public double CpuTotalLoad { get; set; }
    public double CpuPClockMHz { get; set; }
    public double CpuEClockMHz { get; set; }
    public double? CpuPackageTempC { get; set; }
    public double? CpuPackagePowerW { get; set; }
    public double CpuMaxPowerHintW { get; set; } = 125;
    public List<CoreTelemetry> Cores { get; set; } = new();

    // GPU
    public string GpuName { get; set; } = "Unknown GPU";
    public double GpuLoad { get; set; }
    public double? GpuClockMHz { get; set; }
    public double? GpuTempC { get; set; }
    public double? GpuPowerW { get; set; }
    public double? GpuPowerLimitW { get; set; }
    public double? GpuFanPercent { get; set; }

    // Memory & Storage
    public double RamUsedGB { get; set; }
    public double RamTotalGB { get; set; }
    public double VramUsedGB { get; set; }
    public double VramTotalGB { get; set; }
    public double DiskReadMBs { get; set; }

    // Privileges
    public bool IsElevated { get; set; }
}
