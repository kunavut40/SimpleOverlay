using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;

namespace SimpleOverlay.Services;

/// <summary>
/// Reads System RAM (Win32 GlobalMemoryStatusEx), Disk Read MB/s (PDH),
/// and fallback GPU name/VRAM/utilization via Windows performance counters & WMI.
/// Works without Administrator privileges.
/// </summary>
public sealed class MemoryDiskService : IDisposable
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MemoryStatusEx
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx lpBuffer);

    private PerformanceCounter? _diskReadCounter;
    private readonly List<PerformanceCounter> _gpuEngineCounters = new();
    private PerformanceCounter? _gpuDedicatedMemCounter;
    private DateTime _lastGpuCounterRefresh = DateTime.MinValue;

    public string FallbackGpuName { get; private set; } = "GPU";
    public double FallbackVramTotalGB { get; private set; }

    public MemoryDiskService()
    {
        InitDiskCounter();
        InitWmiGpuInfo();
        RefreshGpuPdhCounters();
    }

    private void InitDiskCounter()
    {
        try
        {
            _diskReadCounter = new PerformanceCounter("PhysicalDisk", "Disk Read Bytes/sec", "_Total", readOnly: true);
            _diskReadCounter.NextValue();
        }
        catch
        {
            _diskReadCounter = null;
        }
    }

    private void InitWmiGpuInfo()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Name, AdapterRAM FROM Win32_VideoController");
            ulong bestRam = 0;
            string bestName = "";

            foreach (var obj in searcher.Get())
            {
                string name = obj["Name"]?.ToString() ?? "";
                if (string.IsNullOrWhiteSpace(name)) continue;
                if (name.Contains("Microsoft Basic", StringComparison.OrdinalIgnoreCase)) continue;

                ulong ram = 0;
                if (obj["AdapterRAM"] != null)
                    ulong.TryParse(obj["AdapterRAM"].ToString(), out ram);

                // Prefer discrete NVIDIA/AMD/Intel Arc over generic display adapters
                bool isDiscrete = name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)
                               || name.Contains("RX ", StringComparison.OrdinalIgnoreCase)
                               || name.Contains("Arc", StringComparison.OrdinalIgnoreCase);

                if (string.IsNullOrEmpty(bestName) || (isDiscrete && !bestName.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)) || ram > bestRam)
                {
                    bestName = name;
                    bestRam = ram;
                }
            }

            if (!string.IsNullOrEmpty(bestName))
            {
                FallbackGpuName = bestName;
            }
            if (bestRam > 0)
            {
                FallbackVramTotalGB = bestRam / (1024.0 * 1024.0 * 1024.0);
            }
        }
        catch
        {
            // ignore
        }
    }

    private void RefreshGpuPdhCounters()
    {
        if ((DateTime.UtcNow - _lastGpuCounterRefresh).TotalSeconds < 8)
            return;

        _lastGpuCounterRefresh = DateTime.UtcNow;

        try
        {
            // Dedicated VRAM counter
            if (_gpuDedicatedMemCounter == null && PerformanceCounterCategory.Exists("GPU Adapter Memory"))
            {
                var cat = new PerformanceCounterCategory("GPU Adapter Memory");
                var instances = cat.GetInstanceNames();
                if (instances.Length > 0)
                {
                    // Pick instance with highest dedicated usage
                    string chosen = instances[0];
                    float maxVal = -1;
                    foreach (var inst in instances)
                    {
                        try
                        {
                            using var c = new PerformanceCounter("GPU Adapter Memory", "Dedicated Usage", inst, true);
                            float v = c.NextValue();
                            if (v > maxVal)
                            {
                                maxVal = v;
                                chosen = inst;
                            }
                        }
                        catch { }
                    }
                    _gpuDedicatedMemCounter = new PerformanceCounter("GPU Adapter Memory", "Dedicated Usage", chosen, true);
                    _gpuDedicatedMemCounter.NextValue();
                }
            }
        }
        catch
        {
            // ignore
        }

        try
        {
            // GPU 3D engine utilization counters
            if (PerformanceCounterCategory.Exists("GPU Engine"))
            {
                foreach (var c in _gpuEngineCounters) c.Dispose();
                _gpuEngineCounters.Clear();

                var cat = new PerformanceCounterCategory("GPU Engine");
                var instances = cat.GetInstanceNames();
                foreach (var inst in instances)
                {
                    if (inst.EndsWith("engtype_3D", StringComparison.OrdinalIgnoreCase))
                    {
                        try
                        {
                            var counter = new PerformanceCounter("GPU Engine", "Utilization Percentage", inst, true);
                            counter.NextValue();
                            _gpuEngineCounters.Add(counter);
                        }
                        catch { }
                    }
                }
            }
        }
        catch
        {
            // ignore
        }
    }

    public (double RamUsedGB, double RamTotalGB) SampleRam()
    {
        var mem = new MemoryStatusEx { dwLength = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (GlobalMemoryStatusEx(ref mem))
        {
            double total = mem.ullTotalPhys / (1024.0 * 1024.0 * 1024.0);
            double used = (mem.ullTotalPhys - mem.ullAvailPhys) / (1024.0 * 1024.0 * 1024.0);
            return (used, total);
        }
        return (0, 0);
    }

    public double SampleDiskReadMBs()
    {
        if (_diskReadCounter == null) return 0;
        try
        {
            return Math.Max(0, _diskReadCounter.NextValue() / (1024.0 * 1024.0));
        }
        catch
        {
            return 0;
        }
    }

    public double SampleFallbackVramUsedGB()
    {
        if (_gpuDedicatedMemCounter == null) return 0;
        try
        {
            return Math.Max(0, _gpuDedicatedMemCounter.NextValue() / (1024.0 * 1024.0 * 1024.0));
        }
        catch
        {
            return 0;
        }
    }

    public double SampleFallbackGpuLoad()
    {
        if (_gpuEngineCounters.Count == 0)
        {
            RefreshGpuPdhCounters();
            return 0;
        }

        double sum = 0;
        int failed = 0;
        foreach (var c in _gpuEngineCounters)
        {
            try
            {
                sum += c.NextValue();
            }
            catch
            {
                failed++;
            }
        }

        if (failed > 3)
        {
            RefreshGpuPdhCounters();
        }

        return Math.Clamp(sum, 0, 100);
    }

    public void Dispose()
    {
        _diskReadCounter?.Dispose();
        _gpuDedicatedMemCounter?.Dispose();
        foreach (var c in _gpuEngineCounters) c.Dispose();
        _gpuEngineCounters.Clear();
    }
}
