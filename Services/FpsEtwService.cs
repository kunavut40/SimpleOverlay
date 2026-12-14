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
    public double FrameTimeMs { get; init; }
    public double AvgFrameTimeMs { get; init; }
    public double Low1PercentFps { get; init; }
    public double Low01PercentFps { get; init; }
    public double LatencyMs { get; init; }
    public double[] History { get; init; } = Array.Empty<double>();
}

/// <summary>
/// Captures real per-frame Present events from Microsoft-Windows-DXGI via ETW
/// (same kernel-safe, zero-injection principle as Intel PresentMon).
/// Tracks the active foreground process automatically.
/// </summary>
public sealed class FpsEtwService : IDisposable
{
    private static readonly Guid DxgiProviderGuid = new("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9");
    private static readonly Guid DxgKrnlProviderGuid = new("802EC45A-1E99-4B83-9920-87C98277BA9D");
    private const string SessionName = "SimpleOverlay_DXGI_FrameSession";

    // DXGI PresentStart event IDs: 42 (Present_Start), 55 (PresentMultiplaneOverlay_Start)
    // DXGI PresentStop event IDs:  43 (Present_Stop), 56 (PresentMultiplaneOverlay_Stop)
    private const int DxgiPresentStartId = 42;
    private const int DxgiPresentStopId = 43;
    private const int DxgiPresentMpoStartId = 55;
    private const int DxgiPresentMpoStopId = 56;

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    private readonly int _ownPid = Environment.ProcessId;
    private readonly object _lock = new();
    private readonly double[] _frameTimes = new double[160];
    private int _frameCount;
    private int _frameWriteIdx;

    private int _trackedPid;
    private string _trackedName = "";
    private double _lastPresentMs = -1;
    private double _lastPresentStartMs = -1;
    private double _smoothedLatencyMs;
    private DateTime _lastFrameUtc = DateTime.MinValue;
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

            // Clean up any stale session from a previous crash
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
            // Also enable DxgKrnl Present events for OpenGL/Vulkan/D3D9 fallback
            _session.EnableProvider(DxgKrnlProviderGuid, TraceEventLevel.Informational, 0x1);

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

        int pid = data.ProcessID;
        if (pid <= 4 || pid == _ownPid) return;

        bool isDxgi = data.ProviderGuid == DxgiProviderGuid;
        int id = (int)data.ID;

        bool isStart = isDxgi && (id == DxgiPresentStartId || id == DxgiPresentMpoStartId);
        bool isStop = isDxgi && (id == DxgiPresentStopId || id == DxgiPresentMpoStopId);

        // DxgKrnl Present_Info fallback for non-DXGI apps (OpenGL/Vulkan)
        if (!isDxgi && data.ProviderGuid == DxgKrnlProviderGuid && id == 184)
        {
            isStart = true;
        }

        if (!isStart && !isStop) return;

        int fgPid = GetCachedForegroundPid();
        if (fgPid <= 4 || fgPid == _ownPid) return;
        if (pid != fgPid) return;

        double nowMs = data.TimeStampRelativeMSec;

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
            }

            if (isStart)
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
            }
            else if (isStop && _lastPresentStartMs >= 0)
            {
                double presentDur = nowMs - _lastPresentStartMs;
                if (presentDur >= 0 && presentDur < 250.0)
                {
                    // Estimate render+present latency cleanly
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
            // If no frame arrived for > 2 seconds, app is idle/static
            if (_frameCount < 3 || (DateTime.UtcNow - _lastFrameUtc).TotalSeconds > 2.0)
            {
                return new FpsMetrics
                {
                    IsAvailable = false,
                    RequiresAdmin = false,
                    ProcessName = _trackedName
                };
            }

            // Copy history in chronological order
            int count = _frameCount;
            var ordered = new double[count];
            int start = (_frameWriteIdx - count + _frameTimes.Length) % _frameTimes.Length;
            for (int i = 0; i < count; i++)
            {
                ordered[i] = _frameTimes[(start + i) % _frameTimes.Length];
            }

            // Use recent ~20 frames for instant FPS/ms to stay responsive without jitter
            int recentN = Math.Min(count, 20);
            double recentSum = 0;
            for (int i = count - recentN; i < count; i++) recentSum += ordered[i];
            double currentFt = recentSum / recentN;
            double fps = currentFt > 0.1 ? 1000.0 / currentFt : 0;

            double avgFt = ordered.Average();

            // Percentiles (99th = 1% low, 99.9th = 0.1% low)
            var sorted = (double[])ordered.Clone();
            Array.Sort(sorted);
            double p99Ft = sorted[Math.Clamp((int)Math.Ceiling(count * 0.99) - 1, 0, count - 1)];
            double p999Ft = sorted[Math.Clamp((int)Math.Ceiling(count * 0.999) - 1, 0, count - 1)];

            double low1Fps = p99Ft > 0.1 ? 1000.0 / p99Ft : 0;
            double low01Fps = p999Ft > 0.1 ? 1000.0 / p999Ft : 0;

            // Keep last 72 points for frametime graph
            int histN = Math.Min(count, 72);
            var hist = new double[histN];
            Array.Copy(ordered, count - histN, hist, 0, histN);

            return new FpsMetrics
            {
                IsAvailable = true,
                RequiresAdmin = false,
                ProcessName = _trackedName,
                Fps = fps,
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
        _disposed = true;
        try
        {
            _session?.Stop(true);
            _session?.Dispose();
        }
        catch { }
    }
}
