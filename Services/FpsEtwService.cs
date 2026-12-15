using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Session;

namespace SimpleOverlay.Services;

public sealed class FpsMetrics
{
    public bool IsAvailable { get; init; }
    public bool RequiresAdmin { get; init; }
    public string ProcessName { get; init; } = "";
    public double Fps { get; init; }
    public bool HasFrameGen { get; init; }
    public double FrameGenFps { get; init; }
    public double FrameTimeMs { get; init; }
    public double AvgFrameTimeMs { get; init; }
    public double Low1PercentFps { get; init; }
    public double Low01PercentFps { get; init; }
    public double LatencyMs { get; init; }
    public double[] History { get; init; } = Array.Empty<double>();
}

/// <summary>
/// Captures real per-frame Present events from Microsoft-Windows-DXGI (native/app FPS)
/// and kernel display flips from Microsoft-Windows-DxgKrnl (DLSS FG / MFG / FSR FG / AFMF / LSFG output FPS)
/// via ETW — zero DLL injection, anti-cheat safe.
/// </summary>
public sealed class FpsEtwService : IDisposable
{
    private static readonly Guid DxgiProviderGuid = new("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9");
    private static readonly Guid DxgKrnlProviderGuid = new("802EC45A-1E99-4B83-9920-87C98277BA9D");
    private const string SessionName = "SimpleOverlay_DXGI_FrameSession";

    // DXGI Present events (Native / App-rendered FPS)
    private const int DxgiPresentStartId = 42;
    private const int DxgiPresentStopId = 43;
    private const int DxgiPresentMpoStartId = 55;
    private const int DxgiPresentMpoStopId = 56;

    // DxgKrnl events (Kernel Flip & Display Hardware MMIOFlip for DLSS FG / FSR FG / AFMF / LSFG)
    private const ulong DxgKrnlKeywords = 0x8000001UL; // Base (0x1) | Present (0x8000000)
    private const int DxgKrnlMmioFlipId = 116;
    private const int DxgKrnlFlipId = 168;
    private const int DxgKrnlPresentId = 184;
    private const int DxgKrnlFlipMpoId = 252;
    private const int DxgKrnlMmioFlipMpoId = 259;
    private const int DxgKrnlMmioFlipMpo3Id = 386;

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    private readonly int _ownPid = Environment.ProcessId;
    private readonly object _lock = new();

    // Stream 1: Native App FPS (DXGI PresentStart)
    private readonly double[] _frameTimes = new double[160];
    private int _frameCount;
    private int _frameWriteIdx;
    private double _lastPresentMs = -1;
    private double _lastPresentStartMs = -1;
    private double _smoothedLatencyMs;
    private DateTime _lastFrameUtc = DateTime.MinValue;
    private DateTime _lastDxgiFrameUtc = DateTime.MinValue;

    // Stream 2: Process-level Kernel Flips (DLSS FG / FSR 3 FG swapchain flips)
    private readonly double[] _procFlipTimes = new double[160];
    private int _procFlipCount;
    private int _procFlipWriteIdx;
    private double _lastProcFlipMs = -1;
    private DateTime _lastProcFlipUtc = DateTime.MinValue;

    // Stream 3: Hardware Display MMIO Flips (DLSS 3/4 MFG, AFMF, Lossless Scaling)
    private readonly double[] _hwFlipTimes = new double[160];
    private int _hwFlipCount;
    private int _hwFlipWriteIdx;
    private double _lastHwFlipMs = -1;
    private DateTime _lastHwFlipUtc = DateTime.MinValue;

    private int _trackedPid;
    private string _trackedName = "";
    private double _smoothedFgFps;
    private int _fgConfirmCount;
    private DateTime _lastFgCheckUtc = DateTime.MinValue;

    private TraceEventSession? _session;
    private Thread? _etwThread;
    private volatile bool _disposed;

    public bool RequiresAdmin { get; private set; }

    public FpsEtwService()
    {
        StartEtw();
    }

    private void StartEtw()
    {
        try
        {
            if (!(TraceEventSession.IsElevated() ?? false))
            {
                RequiresAdmin = true;
                return;
            }

            try
            {
                using var existing = TraceEventSession.GetActiveSession(SessionName);
                existing?.Stop(true);
            }
            catch { }

            _session = new TraceEventSession(SessionName)
            {
                StopOnDispose = true
            };

            _session.EnableProvider(DxgiProviderGuid, TraceEventLevel.Informational, 0x1);
            _session.EnableProvider(DxgKrnlProviderGuid, TraceEventLevel.Informational, DxgKrnlKeywords);

            _etwThread = new Thread(RunEtwLoop)
            {
                IsBackground = true,
                Name = "SimpleOverlay-ETW-FPS"
            };
            _etwThread.Start();
        }
        catch (UnauthorizedAccessException)
        {
            RequiresAdmin = true;
        }
        catch
        {
            RequiresAdmin = true;
        }
    }

    private void RunEtwLoop()
    {
        if (_session == null) return;

        try
        {
            _session.Source.Dynamic.All += OnTraceEvent;
            _session.Source.Process();
        }
        catch
        {
            // Session stopped or disposed
        }
    }

    private void OnTraceEvent(TraceEvent data)
    {
        if (_disposed) return;

        bool isDxgi = data.ProviderGuid == DxgiProviderGuid;
        bool isDxgKrnl = !isDxgi && data.ProviderGuid == DxgKrnlProviderGuid;
        if (!isDxgi && !isDxgKrnl) return;

        int id = (int)data.ID;
        double nowMs = data.TimeStampRelativeMSec;

        // Hardware display MMIO flips (fire in kernel/DWM/driver context across all FG methods)
        if (isDxgKrnl && (id == DxgKrnlMmioFlipId || id == DxgKrnlMmioFlipMpoId || id == DxgKrnlMmioFlipMpo3Id))
        {
            lock (_lock)
            {
                if (_lastHwFlipMs >= 0)
                {
                    double dt = nowMs - _lastHwFlipMs;
                    // Deduplicate simultaneous multi-plane flips (< 1.2ms) while supporting 500+ Hz
                    if (dt >= 1.2 && dt < 1000.0)
                    {
                        _hwFlipTimes[_hwFlipWriteIdx] = dt;
                        _hwFlipWriteIdx = (_hwFlipWriteIdx + 1) % _hwFlipTimes.Length;
                        if (_hwFlipCount < _hwFlipTimes.Length) _hwFlipCount++;
                        _lastHwFlipMs = nowMs;
                        _lastHwFlipUtc = DateTime.UtcNow;
                    }
                    else if (dt >= 1000.0)
                    {
                        _lastHwFlipMs = nowMs;
                    }
                }
                else
                {
                    _lastHwFlipMs = nowMs;
                    _lastHwFlipUtc = DateTime.UtcNow;
                }
            }
            return;
        }

        int pid = data.ProcessID;
        if (pid <= 4 || pid == _ownPid) return;

        bool isDxgiStart = isDxgi && (id == DxgiPresentStartId || id == DxgiPresentMpoStartId);
        bool isDxgiStop = isDxgi && (id == DxgiPresentStopId || id == DxgiPresentMpoStopId);
        bool isKernelPresent = isDxgKrnl && id == DxgKrnlPresentId;
        bool isProcFlip = isDxgKrnl && (id == DxgKrnlFlipId || id == DxgKrnlFlipMpoId);

        if (!isDxgiStart && !isDxgiStop && !isKernelPresent && !isProcFlip) return;

        int fgPid = GetCachedForegroundPid();
        if (fgPid <= 4 || fgPid == _ownPid || pid != fgPid) return;

        lock (_lock)
        {
            if (_trackedPid != pid)
            {
                _trackedPid = pid;
                _trackedName = ResolveProcessName(pid);
                _lastPresentMs = -1;
                _lastPresentStartMs = -1;
                _frameCount = 0;
                _frameWriteIdx = 0;
                _lastProcFlipMs = -1;
                _procFlipCount = 0;
                _procFlipWriteIdx = 0;
                _smoothedFgFps = 0;
                _fgConfirmCount = 0;
            }

            if (isProcFlip)
            {
                if (_lastProcFlipMs >= 0)
                {
                    double dt = nowMs - _lastProcFlipMs;
                    if (dt >= 1.0 && dt < 1000.0)
                    {
                        _procFlipTimes[_procFlipWriteIdx] = dt;
                        _procFlipWriteIdx = (_procFlipWriteIdx + 1) % _procFlipTimes.Length;
                        if (_procFlipCount < _procFlipTimes.Length) _procFlipCount++;
                        _lastProcFlipMs = nowMs;
                        _lastProcFlipUtc = DateTime.UtcNow;
                    }
                    else if (dt >= 1000.0)
                    {
                        _lastProcFlipMs = nowMs;
                    }
                }
                else
                {
                    _lastProcFlipMs = nowMs;
                    _lastProcFlipUtc = DateTime.UtcNow;
                }
                return;
            }

            // Use DxgKrnl Present (184) ONLY as fallback for non-DXGI apps (OpenGL/Vulkan)
            if (isKernelPresent && (DateTime.UtcNow - _lastDxgiFrameUtc).TotalSeconds < 1.5)
            {
                return;
            }

            if (isDxgiStart || isKernelPresent)
            {
                if (_lastPresentMs >= 0)
                {
                    double dt = nowMs - _lastPresentMs;
                    if (dt > 0.5 && dt < 1000.0)
                    {
                        _frameTimes[_frameWriteIdx] = dt;
                        _frameWriteIdx = (_frameWriteIdx + 1) % _frameTimes.Length;
                        if (_frameCount < _frameTimes.Length) _frameCount++;
                    }
                }
                _lastPresentMs = nowMs;
                _lastPresentStartMs = nowMs;
                _lastFrameUtc = DateTime.UtcNow;
                if (isDxgiStart) _lastDxgiFrameUtc = _lastFrameUtc;
            }
            else if (isDxgiStop && _lastPresentStartMs >= 0)
            {
                double presentDur = nowMs - _lastPresentStartMs;
                if (presentDur >= 0 && presentDur < 250.0)
                {
                    double est = presentDur + (_frameCount > 0 ? GetLatestFrameTimeUnlocked() * 1.15 : 0);
                    _smoothedLatencyMs = _smoothedLatencyMs <= 0 ? est : (_smoothedLatencyMs * 0.8 + est * 0.2);
                }
            }
        }
    }

    private int _cachedFgPid;
    private int GetCachedForegroundPid()
    {
        var now = DateTime.UtcNow;
        if ((now - _lastFgCheckUtc).TotalMilliseconds >= 250)
        {
            _lastFgCheckUtc = now;
            IntPtr hwnd = GetForegroundWindow();
            if (hwnd != IntPtr.Zero)
            {
                GetWindowThreadProcessId(hwnd, out uint pid);
                _cachedFgPid = (int)pid;
            }
        }
        return _cachedFgPid;
    }

    private double GetLatestFrameTimeUnlocked()
    {
        if (_frameCount == 0) return 0;
        int idx = (_frameWriteIdx - 1 + _frameTimes.Length) % _frameTimes.Length;
        return _frameTimes[idx];
    }

    private static double ComputeRecentFps(double[] ring, int count, int writeIdx, int window)
    {
        if (count < 4) return 0;
        int n = Math.Min(count, window);
        double sum = 0;
        for (int i = 0; i < n; i++)
        {
            int idx = (writeIdx - 1 - i + ring.Length) % ring.Length;
            sum += ring[idx];
        }
        double avg = sum / n;
        return avg > 0.1 ? 1000.0 / avg : 0;
    }

    private static string ResolveProcessName(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return p.ProcessName;
        }
        catch
        {
            return $"PID {pid}";
        }
    }

    public FpsMetrics Snapshot()
    {
        if (RequiresAdmin)
        {
            return new FpsMetrics { IsAvailable = false, RequiresAdmin = true };
        }

        lock (_lock)
        {
            var nowUtc = DateTime.UtcNow;
            if (_frameCount < 3 || (nowUtc - _lastFrameUtc).TotalSeconds > 2.0)
            {
                _smoothedFgFps = 0;
                _fgConfirmCount = 0;
                return new FpsMetrics
                {
                    IsAvailable = false,
                    RequiresAdmin = false,
                    ProcessName = _trackedName
                };
            }

            int count = _frameCount;
            var ordered = new double[count];
            int start = (_frameWriteIdx - count + _frameTimes.Length) % _frameTimes.Length;
            for (int i = 0; i < count; i++)
            {
                ordered[i] = _frameTimes[(start + i) % _frameTimes.Length];
            }

            int recentN = Math.Min(count, 20);
            double recentSum = 0;
            for (int i = count - recentN; i < count; i++) recentSum += ordered[i];
            double currentFt = recentSum / recentN;
            double nativeFps = currentFt > 0.1 ? 1000.0 / currentFt : 0;
            double avgFt = ordered.Average();

            // Detect DLSS FG / MFG / FSR FG / AFMF / Lossless Scaling displayed output FPS
            double procFlipFps = (nowUtc - _lastProcFlipUtc).TotalSeconds < 1.5
                ? ComputeRecentFps(_procFlipTimes, _procFlipCount, _procFlipWriteIdx, 24)
                : 0;
            double hwFlipFps = (nowUtc - _lastHwFlipUtc).TotalSeconds < 1.5
                ? ComputeRecentFps(_hwFlipTimes, _hwFlipCount, _hwFlipWriteIdx, 24)
                : 0;

            double fgCandidate = 0;
            if (nativeFps >= 10.0)
            {
                if (procFlipFps >= nativeFps * 1.18 && procFlipFps <= nativeFps * 4.6)
                    fgCandidate = procFlipFps;
                else if (hwFlipFps >= nativeFps * 1.18 && hwFlipFps <= nativeFps * 4.6)
                    fgCandidate = hwFlipFps;
            }

            bool hasFg = false;
            if (fgCandidate > 0)
            {
                _fgConfirmCount = Math.Min(_fgConfirmCount + 1, 5);
                _smoothedFgFps = _smoothedFgFps <= 0 ? fgCandidate : (_smoothedFgFps * 0.65 + fgCandidate * 0.35);
                hasFg = _fgConfirmCount >= 2;
            }
            else
            {
                _fgConfirmCount = Math.Max(_fgConfirmCount - 1, 0);
                if (_fgConfirmCount == 0) _smoothedFgFps = 0;
                hasFg = _fgConfirmCount >= 2 && _smoothedFgFps >= nativeFps * 1.15;
            }

            var sorted = (double[])ordered.Clone();
            Array.Sort(sorted);
            double p99Ft = sorted[Math.Clamp((int)Math.Ceiling(count * 0.99) - 1, 0, count - 1)];
            double p999Ft = sorted[Math.Clamp((int)Math.Ceiling(count * 0.999) - 1, 0, count - 1)];

            double low1Fps = p99Ft > 0.1 ? 1000.0 / p99Ft : 0;
            double low01Fps = p999Ft > 0.1 ? 1000.0 / p999Ft : 0;

            int histN = Math.Min(count, 72);
            var hist = new double[histN];
            Array.Copy(ordered, count - histN, hist, 0, histN);

            return new FpsMetrics
            {
                IsAvailable = true,
                RequiresAdmin = false,
                ProcessName = _trackedName,
                Fps = nativeFps,
                HasFrameGen = hasFg,
                FrameGenFps = hasFg ? _smoothedFgFps : 0,
                FrameTimeMs = currentFt,
                AvgFrameTimeMs = avgFt,
                Low1PercentFps = low1Fps,
                Low01PercentFps = low01Fps,
                LatencyMs = _smoothedLatencyMs > 0 ? _smoothedLatencyMs : currentFt * 1.4,
                History = hist
            };
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try { _session?.Stop(true); } catch { }
        try { _session?.Dispose(); } catch { }
        _etwThread?.Join(500);
    }
}
