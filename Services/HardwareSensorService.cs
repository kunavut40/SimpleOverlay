using System.Text.RegularExpressions;
using LibreHardwareMonitor.Hardware;

namespace SimpleOverlay.Services;

public sealed class SensorReadings
{
    // CPU
    public double? CpuPackageTempC { get; set; }
    public double? CpuPackagePowerW { get; set; }
    public Dictionary<int, double> CpuCoreClocksMHz { get; } = new();
    public Dictionary<int, double> CpuCoreTempsC { get; } = new();

    // GPU
    public string? GpuName { get; set; }
    public double? GpuLoad { get; set; }
    public double? GpuClockMHz { get; set; }
    public double? GpuTempC { get; set; }
    public double? GpuPowerW { get; set; }
    public double? GpuFanPercent { get; set; }
    public double? GpuVramUsedGB { get; set; }
    public double? GpuVramTotalGB { get; set; }
}

/// <summary>
/// Wraps LibreHardwareMonitorLib for CPU Temp/Power/Clock and GPU metrics across NVIDIA, AMD, and Intel.
/// Safe against missing privileges (degrades gracefully if sensor driver isn't available).
/// </summary>
public sealed class HardwareSensorService : IDisposable
{
    private Computer? _computer;
    private bool _initialized;

    private static readonly Regex CoreNumberRegex = new(@"#(\d+)", RegexOptions.Compiled);

    public HardwareSensorService()
    {
        try
        {
            _computer = new Computer
            {
                IsCpuEnabled = true,
                IsGpuEnabled = true,
                IsMemoryEnabled = false,
                IsMotherboardEnabled = false,
                IsControllerEnabled = false,
                IsNetworkEnabled = false,
                IsStorageEnabled = false
            };
            _computer.Open();
            _initialized = true;
        }
        catch
        {
            _initialized = false;
        }
    }

    public SensorReadings Sample()
    {
        var r = new SensorReadings();
        if (!_initialized || _computer == null)
            return r;

        try
        {
            IHardware? bestGpu = null;
            int bestGpuScore = -1;

            foreach (var hw in _computer.Hardware)
            {
                if (hw.HardwareType == HardwareType.Cpu)
                {
                    hw.Update();
                    ReadCpuSensors(hw, r);
                }
                else if (hw.HardwareType == HardwareType.GpuNvidia
                      || hw.HardwareType == HardwareType.GpuAmd
                      || hw.HardwareType == HardwareType.GpuIntel)
                {
                    int score = hw.HardwareType == HardwareType.GpuNvidia ? 30 : 20;
                    if (hw.Name.Contains("RTX", StringComparison.OrdinalIgnoreCase)
                     || hw.Name.Contains("GTX", StringComparison.OrdinalIgnoreCase)
                     || hw.Name.Contains("RX ", StringComparison.OrdinalIgnoreCase)
                     || hw.Name.Contains("Arc", StringComparison.OrdinalIgnoreCase))
                    {
                        score += 10;
                    }

                    if (score > bestGpuScore)
                    {
                        bestGpuScore = score;
                        bestGpu = hw;
                    }
                }
            }

            if (bestGpu != null)
            {
                bestGpu.Update();
                ReadGpuSensors(bestGpu, r);
            }
        }
        catch
        {
            // Keep UI alive even if a driver resets
        }

        return r;
    }

    private static void ReadCpuSensors(IHardware cpu, SensorReadings r)
    {
        double? fallbackTemp = null;
        double? fallbackPower = null;

        foreach (var s in cpu.Sensors)
        {
            if (!s.Value.HasValue) continue;
            double v = s.Value.Value;
            string name = s.Name ?? "";

            switch (s.SensorType)
            {
                case SensorType.Temperature:
                    if (v <= 1.0 || v > 130.0) break;
                    if (name.Contains("Package", StringComparison.OrdinalIgnoreCase)
                     || name.Contains("Tctl", StringComparison.OrdinalIgnoreCase)
                     || name.Contains("Tdie", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!r.CpuPackageTempC.HasValue || name.Contains("Package", StringComparison.OrdinalIgnoreCase))
                            r.CpuPackageTempC = v;
                    }
                    else if (name.Contains("Core", StringComparison.OrdinalIgnoreCase))
                    {
                        var m = CoreNumberRegex.Match(name);
                        if (m.Success && int.TryParse(m.Groups[1].Value, out int coreNum))
                        {
                            r.CpuCoreTempsC[coreNum - 1] = v;
                        }
                        if (!fallbackTemp.HasValue || v > fallbackTemp.Value)
                            fallbackTemp = v;
                    }
                    break;

                case SensorType.Power:
                    if (v <= 0.1 || v > 1000.0) break;
                    if (name.Contains("Package", StringComparison.OrdinalIgnoreCase))
                    {
                        r.CpuPackagePowerW = v;
                    }
                    else if (name.Contains("Cores", StringComparison.OrdinalIgnoreCase) || name.Contains("CPU", StringComparison.OrdinalIgnoreCase))
                    {
                        fallbackPower ??= v;
                    }
                    break;

                case SensorType.Clock:
                    if (v <= 100.0) break;
                    if (name.Contains("Core", StringComparison.OrdinalIgnoreCase) && !name.Contains("Bus", StringComparison.OrdinalIgnoreCase))
                    {
                        var m = CoreNumberRegex.Match(name);
                        if (m.Success && int.TryParse(m.Groups[1].Value, out int coreNum))
                        {
                            r.CpuCoreClocksMHz[coreNum - 1] = v;
                        }
                    }
                    break;
            }
        }

        r.CpuPackageTempC ??= fallbackTemp;
        r.CpuPackagePowerW ??= fallbackPower;
    }

    private static void ReadGpuSensors(IHardware gpu, SensorReadings r)
    {
        r.GpuName = gpu.Name;

        foreach (var s in gpu.Sensors)
        {
            if (!s.Value.HasValue) continue;
            double v = s.Value.Value;
            string name = s.Name ?? "";

            switch (s.SensorType)
            {
                case SensorType.Load:
                    if (name.Equals("GPU Core", StringComparison.OrdinalIgnoreCase)
                     || name.Equals("D3D 3D", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!r.GpuLoad.HasValue || name.Equals("GPU Core", StringComparison.OrdinalIgnoreCase))
                            r.GpuLoad = Math.Clamp(v, 0, 100);
                    }
                    break;

                case SensorType.Clock:
                    if (name.Equals("GPU Core", StringComparison.OrdinalIgnoreCase))
                        r.GpuClockMHz = v;
                    break;

                case SensorType.Temperature:
                    if (name.Equals("GPU Core", StringComparison.OrdinalIgnoreCase)
                     || name.Contains("VR SoC", StringComparison.OrdinalIgnoreCase)
                     || (!r.GpuTempC.HasValue && !name.Contains("Hot Spot", StringComparison.OrdinalIgnoreCase)))
                    {
                        if (!r.GpuTempC.HasValue || name.Equals("GPU Core", StringComparison.OrdinalIgnoreCase))
                            r.GpuTempC = v;
                    }
                    break;

                case SensorType.Power:
                    if (name.Contains("Package", StringComparison.OrdinalIgnoreCase)
                     || name.Contains("Core", StringComparison.OrdinalIgnoreCase)
                     || !r.GpuPowerW.HasValue)
                    {
                        r.GpuPowerW = v;
                    }
                    break;

                case SensorType.Control:
                case SensorType.Fan:
                    if (s.SensorType == SensorType.Control && name.Contains("GPU Fan", StringComparison.OrdinalIgnoreCase))
                    {
                        r.GpuFanPercent ??= Math.Clamp(v, 0, 100);
                    }
                    break;

                case SensorType.SmallData:
                    if (name.Equals("GPU Memory Used", StringComparison.OrdinalIgnoreCase)
                     || name.Equals("D3D Dedicated Memory Used", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!r.GpuVramUsedGB.HasValue || name.Equals("GPU Memory Used", StringComparison.OrdinalIgnoreCase))
                            r.GpuVramUsedGB = v / 1024.0;
                    }
                    else if (name.Equals("GPU Memory Total", StringComparison.OrdinalIgnoreCase))
                    {
                        r.GpuVramTotalGB = v / 1024.0;
                    }
                    break;
            }
        }
    }

    public void Dispose()
    {
        try
        {
            _computer?.Close();
        }
        catch
        {
            // ignore
        }
    }
}
