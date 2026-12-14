using System.Runtime.InteropServices;

namespace SimpleOverlay.Services;

/// <summary>
/// Reads per-logical-processor CPU utilization via ntdll!NtQuerySystemInformation
/// and fallback per-logical-processor frequency via powrprof!CallNtPowerInformation.
/// Zero admin required, <0.1ms per call, locale-independent.
/// </summary>
public sealed class CpuUsageService
{
    private const int SystemProcessorPerformanceInformation = 8;
    private const int ProcessorInformationLevel = 11;

    [DllImport("ntdll.dll")]
    private static extern int NtQuerySystemInformation(
        int systemInformationClass,
        IntPtr systemInformation,
        int systemInformationLength,
        out int returnLength);

    [DllImport("powrprof.dll")]
    private static extern uint CallNtPowerInformation(
        int informationLevel,
        IntPtr inputBuffer,
        uint inputBufferLength,
        IntPtr outputBuffer,
        uint outputBufferLength);

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemProcessorPerfInfo
    {
        public long IdleTime;
        public long KernelTime; // includes IdleTime
        public long UserTime;
        public long DpcTime;
        public long InterruptTime;
        public uint InterruptCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessorPowerInformation
    {
        public uint Number;
        public uint MaxMhz;
        public uint CurrentMhz;
        public uint MhzLimit;
        public uint MaxIdleState;
        public uint CurrentIdleState;
    }

    private readonly int _logicalCount;
    private SystemProcessorPerfInfo[]? _prevPerf;

    public CpuUsageService()
    {
        _logicalCount = Environment.ProcessorCount;
        // Prime initial snapshot
        _prevPerf = QueryRawPerf();
    }

    public (double TotalUsage, double[] PerLogicalUsage) SampleUsage()
    {
        var curr = QueryRawPerf();
        var perLogical = new double[_logicalCount];

        if (curr == null || _prevPerf == null || curr.Length != _prevPerf.Length)
        {
            _prevPerf = curr;
            return (0, perLogical);
        }

        double totalActive = 0;
        double totalAll = 0;

        for (int i = 0; i < curr.Length && i < _logicalCount; i++)
        {
            long dIdle = curr[i].IdleTime - _prevPerf[i].IdleTime;
            long dKernel = curr[i].KernelTime - _prevPerf[i].KernelTime;
            long dUser = curr[i].UserTime - _prevPerf[i].UserTime;

            long total = dKernel + dUser;
            long active = total - dIdle;

            if (total > 0)
            {
                double pct = Math.Clamp((active * 100.0) / total, 0.0, 100.0);
                perLogical[i] = pct;
                totalActive += active;
                totalAll += total;
            }
        }

        _prevPerf = curr;
        double totalPct = totalAll > 0 ? Math.Clamp((totalActive * 100.0) / totalAll, 0.0, 100.0) : 0.0;
        return (totalPct, perLogical);
    }

    public double[] SampleFallbackClocksMHz()
    {
        var clocks = new double[_logicalCount];
        int structSize = Marshal.SizeOf<ProcessorPowerInformation>();
        int bufSize = structSize * _logicalCount;
        IntPtr buf = Marshal.AllocHGlobal(bufSize);
        try
        {
            uint status = CallNtPowerInformation(ProcessorInformationLevel, IntPtr.Zero, 0, buf, (uint)bufSize);
            if (status == 0)
            {
                for (int i = 0; i < _logicalCount; i++)
                {
                    var info = Marshal.PtrToStructure<ProcessorPowerInformation>(IntPtr.Add(buf, i * structSize));
                    clocks[i] = info.CurrentMhz > 0 ? info.CurrentMhz : info.MaxMhz;
                }
            }
        }
        catch
        {
            // ignore
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
        return clocks;
    }

    private SystemProcessorPerfInfo[]? QueryRawPerf()
    {
        int structSize = Marshal.SizeOf<SystemProcessorPerfInfo>();
        int bufSize = structSize * _logicalCount;
        IntPtr buf = Marshal.AllocHGlobal(bufSize);
        try
        {
            int status = NtQuerySystemInformation(SystemProcessorPerformanceInformation, buf, bufSize, out int retLen);
            if (status != 0)
                return null;

            int count = Math.Min(_logicalCount, retLen / structSize);
            var arr = new SystemProcessorPerfInfo[count];
            for (int i = 0; i < count; i++)
            {
                arr[i] = Marshal.PtrToStructure<SystemProcessorPerfInfo>(IntPtr.Add(buf, i * structSize));
            }
            return arr;
        }
        catch
        {
            return null;
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }
}
