using System.Diagnostics;
using GClient.Interop;

namespace GClient.Services;

/// <summary>The six power options offered by the Shutdown Timer tab.</summary>
public enum PowerAction { Shutdown, Restart, Hibernate, Sleep, Logout, Lock }

/// <summary>
/// Counts down to a Windows power action. The countdown runs inside GClient so
/// it can be cancelled until the very last second; at zero the chosen action is
/// executed on a timer thread and the result is reported back to the UI thread.
///
/// Sleep prevention (ES_SYSTEM_REQUIRED) is per-thread, so it is applied on the
/// thread that starts the countdown (the UI thread) and released on that same
/// thread when the countdown is cancelled, fires or is stopped. The user's
/// power plan is never modified.
/// </summary>
public sealed class PowerEngine
{
    private readonly object _gate = new();
    private readonly Stopwatch _clock = new();
    private readonly Func<PowerAction, bool, bool> _execute;
    private readonly Action<bool> _setAwake;

    private Timer? _timer;
    private volatile bool _running;
    private TimeSpan _duration;
    private PowerAction _action;
    private bool _graceful;
    private bool _preventSleep;
    private SynchronizationContext? _ui;

    /// <param name="execute">Runs the action; the second argument is true for force mode. Returns false when Windows refuses.</param>
    /// <param name="setAwake">Applies / releases sleep prevention on the calling thread.</param>
    public PowerEngine(Func<PowerAction, bool, bool>? execute = null, Action<bool>? setAwake = null)
    {
        _execute = execute ?? ExecutePower;
        _setAwake = setAwake ?? Native.SetSystemAwake;
    }

    public bool IsRunning => _running;

    public PowerAction Action
    {
        get { lock (_gate) return _action; }
    }

    public bool PreventSleep
    {
        get { lock (_gate) return _preventSleep; }
    }

    /// <summary>Wall-clock time the countdown ends, or null while idle / after it fired.</summary>
    public DateTime? EndsAt { get; private set; }

    /// <summary>Time left on the active countdown; zero while idle.</summary>
    public TimeSpan Remaining
    {
        get
        {
            lock (_gate)
            {
                if (!_running) return TimeSpan.Zero;
                var left = _duration - _clock.Elapsed;
                return left < TimeSpan.Zero ? TimeSpan.Zero : left;
            }
        }
    }

    /// <summary>Raised on the UI thread after the countdown reached zero and the action ran.</summary>
    public event Action<PowerAction, bool>? Completed;

    /// <summary>Raised when the countdown is cancelled before it fires.</summary>
    public event Action? Canceled;

    public void Start(PowerAction action, TimeSpan duration, bool graceful, bool preventSleep)
    {
        if (_running || duration <= TimeSpan.Zero) return;

        var ui = SynchronizationContext.Current;

        lock (_gate)
        {
            if (_running) return;

            _running = true;
            _action = action;
            _duration = duration;
            _graceful = graceful;
            _preventSleep = preventSleep;
            _ui = ui;
            EndsAt = DateTime.Now + duration;
            _clock.Restart();

            if (preventSleep) _setAwake(true);
            _timer = new Timer(OnElapsed, null, duration, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>Cancels a running countdown and releases sleep prevention.</summary>
    public void Stop()
    {
        bool wasRunning;

        lock (_gate)
        {
            wasRunning = _running;
            _running = false;
            _timer?.Dispose();
            _timer = null;
            _clock.Stop();
            EndsAt = null;

            if (wasRunning && _preventSleep)
            {
                _preventSleep = false;
                _setAwake(false);
            }
        }

        if (wasRunning) Canceled?.Invoke();
    }

    /// <summary>Switches graceful / force mode for a countdown that is already running.</summary>
    public void SetGraceful(bool graceful)
    {
        lock (_gate) _graceful = graceful;
    }

    /// <summary>Keeps the PC awake (or lets it sleep) while the countdown is running.</summary>
    public void SetSleepPrevention(bool on)
    {
        lock (_gate)
        {
            if (!_running || _preventSleep == on) return;
            _preventSleep = on;
            _setAwake(on);
        }
    }

    private void OnElapsed(object? state)
    {
        PowerAction action;
        bool force;
        SynchronizationContext? ui;

        lock (_gate)
        {
            if (!_running) return;

            _running = false;
            _timer?.Dispose();
            _timer = null;
            _clock.Stop();

            action = _action;
            force = !_graceful;
            ui = _ui;
        }

        bool ok;
        try { ok = _execute(action, force); }
        catch { ok = false; }

        void Finish()
        {
            lock (_gate)
            {
                EndsAt = null;
                if (_preventSleep)
                {
                    _preventSleep = false;
                    _setAwake(false);
                }
            }

            Completed?.Invoke(action, ok);
        }

        // Sleep prevention belongs to the UI thread, so clear it (and update
        // the window) there. No dispatcher (e.g. a console harness) = direct.
        if (ui is not null) ui.Post(_ => Finish(), null);
        else Finish();
    }

    private static bool ExecutePower(PowerAction action, bool force) => action switch
    {
        PowerAction.Shutdown => Native.ShutdownWindows(force),
        PowerAction.Restart => Native.RestartWindows(force),
        PowerAction.Hibernate => Native.SuspendWindows(hibernate: true, force),
        PowerAction.Sleep => Native.SuspendWindows(hibernate: false, force),
        PowerAction.Logout => Native.LogoffWindows(force),
        PowerAction.Lock => Native.LockWindows(),
        _ => false
    };
}
