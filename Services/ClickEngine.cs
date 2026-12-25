using System.Diagnostics;
using System.Text.Json.Serialization;
using GClient.Interop;

namespace GClient.Services;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ClickMode { Single, Double, Triple, Hold }

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ClickStopMode { Infinite, Clicks, Timer }

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ClickTargetMode { Cursor, Fixed, Sequence }

/// <summary>A numbered screen target used by the multi-point sequence mode.</summary>
public sealed class ClickPoint
{
    public int X { get; set; }
    public int Y { get; set; }

    public ClickPoint() { }
    public ClickPoint(int x, int y) { X = x; Y = y; }
}

/// <summary>Everything one clicker run needs. An immutable snapshot is taken at Start.</summary>
public sealed class ClickRunConfig
{
    public int IntervalMs { get; set; } = 50;
    public int JitterMs { get; set; }
    public int HoldMs { get; set; } = 10;
    public ClickMode Mode { get; set; } = ClickMode.Single;
    public MouseButtonKind Button { get; set; } = MouseButtonKind.Left;

    public ClickTargetMode TargetMode { get; set; } = ClickTargetMode.Cursor;
    public int FixedX { get; set; }
    public int FixedY { get; set; }
    public IReadOnlyList<ClickPoint> Points { get; set; } = Array.Empty<ClickPoint>();

    public ClickStopMode StopMode { get; set; } = ClickStopMode.Infinite;
    public long StopAfterClicks { get; set; }
    public int StopAfterMs { get; set; }
    public int StartDelayMs { get; set; }

    /// <summary>Anti-detection humanization: target offset in pixels and press-time spread in percent.</summary>
    public int PositionJitterPx { get; set; }
    public int HoldJitterPct { get; set; }

    public VisualCondition Visual { get; set; } = new();

    /// <summary>Optional condition override (used by tests).</summary>
    public Func<bool>? VisualCheck { get; set; }
}

/// <summary>
/// High-resolution auto-clicker loop. Uses SendInput so clicks land in games and
/// full-screen apps, and a 1 ms system timer so millisecond intervals are accurate.
/// Supports hold time, single/double/triple/hold modes, cursor / fixed / multi-point
/// targets, jitter, start delay, click/timer limits and pixel/image visual triggers.
/// </summary>
public sealed class ClickEngine
{
    public const int MaxIntervalMs = 86_400_000; // 24 hours

    private readonly Action<int, int> _moveTo;
    private readonly Action<MouseButtonKind> _buttonDown;
    private readonly Action<MouseButtonKind> _buttonUp;
    private readonly ManualResetEventSlim _cancel = new(false);
    private readonly Stopwatch _activeClock = new();

    private Thread? _thread;
    private volatile bool _running;
    private volatile bool _stopRequested;
    private long _count;

    private volatile int _intervalMs = 50;
    private volatile int _jitterMs;
    private volatile int _holdMs = 10;
    private volatile int _posJitterPx;
    private volatile int _holdJitterPct;

    private volatile bool _waitingForVisual;
    private volatile bool _holdActive;
    private volatile bool _startDelayActive;
    private SynchronizationContext? _ui;

    public ClickEngine(
        Action<int, int>? moveTo = null,
        Action<MouseButtonKind>? buttonDown = null,
        Action<MouseButtonKind>? buttonUp = null)
    {
        _moveTo = moveTo ?? ((x, y) => Native.MoveCursorTo(x, y));
        _buttonDown = buttonDown ?? (b => Native.MouseDown(b));
        _buttonUp = buttonUp ?? (b => Native.MouseUp(b));
    }

    public bool IsRunning => _running;
    public long Count => Interlocked.Read(ref _count);
    public bool WaitingForVisual => _waitingForVisual;
    public bool IsHolding => _holdActive;
    public bool InStartDelay => _startDelayActive;
    public long ActiveElapsedMs => _activeClock.ElapsedMilliseconds;

    public event Action? Started;

    /// <summary>Raised on the UI thread when a count / timer limit finishes the run by itself.</summary>
    public event Action? Completed;

    public bool Start(ClickRunConfig config)
    {
        if (_running) return false;

        _stopRequested = false;
        _running = true;
        _waitingForVisual = false;
        _holdActive = false;
        _startDelayActive = false;
        Interlocked.Exchange(ref _count, 0);

        _intervalMs = Math.Clamp(config.IntervalMs, 1, MaxIntervalMs);
        _jitterMs = Math.Clamp(config.JitterMs, 0, MaxIntervalMs);
        _holdMs = Math.Clamp(config.HoldMs, 0, 60_000);
        _posJitterPx = Math.Clamp(config.PositionJitterPx, 0, 500);
        _holdJitterPct = Math.Clamp(config.HoldJitterPct, 0, 80);
        _ui = SynchronizationContext.Current;
        _cancel.Reset();
        _activeClock.Reset();

        VisualCondition visual = CloneVisual(config.Visual);
        VisualProbe? probe = null;
        if (!IsVisualOff(visual))
        {
            if (config.VisualCheck is null) probe = new VisualProbe(visual);
        }

        _thread = new Thread(() => Loop(config, visual, probe))
        {
            IsBackground = true,
            Priority = ThreadPriority.Highest,
            Name = "GClient.ClickEngine"
        };
        _thread.Start();
        Started?.Invoke();
        return true;
    }

    /// <summary>
    /// Retunes timing / humanization of a running loop so speed, jitter and hold
    /// changes take effect on the next click instead of only after a restart.
    /// </summary>
    public void UpdateTiming(int intervalMs, int jitterMs, int holdMs, int posJitterPx, int holdJitterPct)
    {
        _intervalMs = Math.Clamp(intervalMs, 1, MaxIntervalMs);
        _jitterMs = Math.Clamp(jitterMs, 0, MaxIntervalMs);
        _holdMs = Math.Clamp(holdMs, 0, 60_000);
        _posJitterPx = Math.Clamp(posJitterPx, 0, 500);
        _holdJitterPct = Math.Clamp(holdJitterPct, 0, 80);
    }

    public void Stop()
    {
        if (!_running && _thread is null) return;

        _stopRequested = true;
        _running = false;
        _cancel.Set();
        try { _thread?.Join(750); } catch { }
        _thread = null;
        _waitingForVisual = false;
        _holdActive = false;
        _startDelayActive = false;
        _activeClock.Stop();
    }

    private void Loop(ClickRunConfig cfg, VisualCondition visual, VisualProbe? probe)
    {
        Native.TimeBeginPeriod(1);
        var rnd = new Random(unchecked((int)DateTime.Now.Ticks));

        try
        {
            if (!WaitStartDelay(cfg.StartDelayMs)) return;

            _activeClock.Restart();
            var sw = Stopwatch.StartNew();

            if (cfg.Mode == ClickMode.Hold)
            {
                RunHold(cfg, visual, probe, sw, rnd);
                return;
            }

            int seqIndex = 0;
            bool first = true;
            long nextClickAt = 0;
            var points = cfg.Points;

            while (_running)
            {
                if (TimerExpired(cfg, sw) || CountLimitReached(cfg)) break;

                if (!first)
                {
                    if (!WaitForNextClick(sw, nextClickAt, cfg)) break;
                    if (TimerExpired(cfg, sw) || CountLimitReached(cfg)) break;
                }

                if (!WaitForVisual(cfg, visual, probe, sw)) break;
                if (TimerExpired(cfg, sw) || CountLimitReached(cfg)) break;

                ResolveTarget(cfg, ref seqIndex, points, rnd);

                long cycleStart = sw.ElapsedMilliseconds;
                int clicks = cfg.Mode == ClickMode.Double ? 2 : cfg.Mode == ClickMode.Triple ? 3 : 1;

                for (int i = 0; i < clicks && _running; i++)
                {
                    if (TimerExpired(cfg, sw) || CountLimitReached(cfg)) break;

                    if (i > 0)
                    {
                        int gap = Math.Clamp(60 + rnd.Next(-15, 16), 20, 150);
                        WaitExact(gap);
                        if (!_running || TimerExpired(cfg, sw) || CountLimitReached(cfg)) break;
                    }

                    PerformClick(cfg.Button, rnd);
                    Interlocked.Increment(ref _count);
                }

                if (!_running) break;

                int jitter = _jitterMs;
                int use = _intervalMs;
                if (jitter > 0)
                {
                    long candidate = (long)_intervalMs + rnd.Next(-jitter, jitter + 1);
                    use = (int)Math.Clamp(candidate, 1, MaxIntervalMs);
                }

                nextClickAt = cycleStart + use;
                first = false;
            }
        }
        finally
        {
            Native.TimeEndPeriod(1);
            _running = false;
            _waitingForVisual = false;
            _holdActive = false;
            _startDelayActive = false;
            _activeClock.Stop();

            if (!_stopRequested) PostCompleted();
        }
    }

    private void RunHold(ClickRunConfig cfg, VisualCondition visual, VisualProbe? probe, Stopwatch sw, Random rnd)
    {
        if (!WaitForVisual(cfg, visual, probe, sw)) return;
        if (TimerExpired(cfg, sw)) return;

        int seqIndex = 0;
        ResolveTarget(cfg, ref seqIndex, cfg.Points, rnd);
        _buttonDown(cfg.Button);
        _holdActive = true;
        Interlocked.Exchange(ref _count, 1);

        try
        {
            while (_running)
            {
                if (TimerExpired(cfg, sw)) break;

                int wait = 50;
                if (cfg.StopMode == ClickStopMode.Timer && cfg.StopAfterMs > 0)
                    wait = (int)Math.Clamp(cfg.StopAfterMs - sw.ElapsedMilliseconds, 1, 50);

                if (_cancel.Wait(wait)) break;
            }
        }
        finally
        {
            _buttonUp(cfg.Button);
            _holdActive = false;
        }
    }

    private void PerformClick(MouseButtonKind button, Random rnd)
    {
        int hold = _holdMs;
        if (hold > 0 && _holdJitterPct > 0)
        {
            int spread = hold * _holdJitterPct / 100;
            if (spread > 0) hold = Math.Clamp(hold + rnd.Next(-spread, spread + 1), 0, 60_000);
        }

        _buttonDown(button);
        try
        {
            if (hold > 0) WaitExact(hold);
        }
        finally
        {
            _buttonUp(button);
        }
    }

    private void ResolveTarget(ClickRunConfig cfg, ref int seqIndex, IReadOnlyList<ClickPoint> points, Random rnd)
    {
        int x, y;
        switch (cfg.TargetMode)
        {
            case ClickTargetMode.Fixed:
                x = cfg.FixedX;
                y = cfg.FixedY;
                break;

            case ClickTargetMode.Sequence:
                if (points.Count == 0) return;
                var point = points[seqIndex % points.Count];
                seqIndex++;
                x = point.X;
                y = point.Y;
                break;

            default:
                return; // cursor mode: leave the pointer where the user moves it
        }

        int jitter = _posJitterPx;
        if (jitter > 0)
        {
            x += rnd.Next(-jitter, jitter + 1);
            y += rnd.Next(-jitter, jitter + 1);
        }

        _moveTo(x, y);
    }

    private bool WaitStartDelay(int delayMs)
    {
        if (delayMs <= 0) return _running;

        _startDelayActive = true;
        try
        {
            var sw = Stopwatch.StartNew();
            while (_running)
            {
                long rem = delayMs - sw.ElapsedMilliseconds;
                if (rem <= 0) return true;

                if (rem > 8)
                {
                    int slice = rem > 250 ? 50 : (int)Math.Min(rem - 4, 20);
                    if (_cancel.Wait(Math.Max(1, slice))) return false;
                }
                else Thread.SpinWait(160);
            }
            return false;
        }
        finally { _startDelayActive = false; }
    }

    /// <summary>Sleeps until a wall-clock target while staying responsive to Stop and to the timer limit.</summary>
    private bool WaitForNextClick(Stopwatch sw, long targetMs, ClickRunConfig cfg)
    {
        while (_running)
        {
            long now = sw.ElapsedMilliseconds;
            bool timerBounded = cfg.StopMode == ClickStopMode.Timer && cfg.StopAfterMs > 0;
            if (timerBounded && now >= cfg.StopAfterMs) return false;

            long target = timerBounded ? Math.Min(targetMs, cfg.StopAfterMs) : targetMs;
            long rem = target - now;
            if (rem <= 0) return true;

            if (rem > 4)
            {
                if (_cancel.Wait((int)Math.Min(rem - 2, 8))) return false;
            }
            else Thread.SpinWait(120);
        }
        return false;
    }

    private bool WaitForVisual(ClickRunConfig cfg, VisualCondition visual, VisualProbe? probe, Stopwatch sw)
    {
        bool hasOverride = cfg.VisualCheck is not null;
        if (!hasOverride && (IsVisualOff(visual) || probe is null)) return _running;

        bool Check()
        {
            try { return hasOverride ? cfg.VisualCheck!() : probe!.Check(); }
            catch { return false; }
        }

        if (Check()) return _running;

        _waitingForVisual = true;
        try
        {
            int scan = Math.Clamp(visual.ScanMs, 50, 5000);
            while (_running)
            {
                if (TimerExpired(cfg, sw)) return false;

                int wait = scan;
                if (cfg.StopMode == ClickStopMode.Timer && cfg.StopAfterMs > 0)
                    wait = (int)Math.Clamp(cfg.StopAfterMs - sw.ElapsedMilliseconds, 1, scan);

                if (_cancel.Wait(Math.Max(1, wait))) return false;
                if (Check()) return _running;
            }
            return false;
        }
        finally { _waitingForVisual = false; }
    }

    private void WaitExact(int ms)
    {
        if (ms <= 0) return;

        var sw = Stopwatch.StartNew();
        while (_running)
        {
            long rem = ms - sw.ElapsedMilliseconds;
            if (rem <= 0) return;

            if (rem > 4)
            {
                if (_cancel.Wait((int)Math.Min(rem - 2, 4))) return;
            }
            else Thread.SpinWait(100);
        }
    }

    private bool CountLimitReached(ClickRunConfig cfg) =>
        cfg.StopMode == ClickStopMode.Clicks && cfg.StopAfterClicks > 0 && Count >= cfg.StopAfterClicks;

    private static bool TimerExpired(ClickRunConfig cfg, Stopwatch sw) =>
        cfg.StopMode == ClickStopMode.Timer && cfg.StopAfterMs > 0 && sw.ElapsedMilliseconds >= cfg.StopAfterMs;

    private static bool IsVisualOff(VisualCondition visual) =>
        string.IsNullOrWhiteSpace(visual.Mode) || string.Equals(visual.Mode, "Off", StringComparison.OrdinalIgnoreCase);

    private static VisualCondition CloneVisual(VisualCondition v) => new()
    {
        Mode = v.Mode,
        X = v.X,
        Y = v.Y,
        ColorHex = v.ColorHex,
        TolerancePct = Math.Clamp(v.TolerancePct, 0, 100),
        ImagePath = v.ImagePath,
        RegionX = v.RegionX,
        RegionY = v.RegionY,
        RegionW = v.RegionW,
        RegionH = v.RegionH,
        ScanMs = Math.Clamp(v.ScanMs, 50, 5000)
    };

    private void PostCompleted()
    {
        var ui = _ui;
        void Notify() => Completed?.Invoke();

        if (ui is not null) ui.Post(_ => Notify(), null);
        else Notify();
    }
}
