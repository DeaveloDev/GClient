using System.Diagnostics;
using GClient.Interop;

namespace GClient.Services;

/// <summary>
/// Holds one keyboard key or mouse button down until stopped, or for a fixed
/// duration. The release is tracked so a stop, a window close or a crash cannot
/// leave the input stuck down.
/// </summary>
public sealed class HolderEngine
{
    private readonly object _gate = new();
    private readonly ManualResetEventSlim _cancel = new(false);
    private readonly Stopwatch _clock = new();

    private Thread? _thread;
    private volatile bool _running;
    private bool _down;
    private bool _isMouse;
    private MouseButtonKind _mouse;
    private ushort _vk;

    public bool IsRunning => _running;
    public bool IsHeld { get { lock (_gate) return _down; } }
    public long HeldMs => _clock.ElapsedMilliseconds;

    public event Action? Started;
    public event Action? Finished;

    /// <param name="timedMs">0 = hold until stopped, otherwise auto-release after this many ms.</param>
    public void Start(bool isMouse, MouseButtonKind mouse, ushort vk, int timedMs)
    {
        if (_running) return;

        lock (_gate)
        {
            _isMouse = isMouse;
            _mouse = mouse;
            _vk = vk;
            _cancel.Reset();
            Press();
            _clock.Restart();
            _running = true;
        }

        Started?.Invoke();

        // A synthetic key-down is a single event: unlike a physical key it does
        // not auto-repeat. Keep sending it while held so text fields and games
        // that expect a key-down stream behave like a real hold. A timed hold
        // also needs this worker to release itself.
        if (!isMouse || timedMs > 0)
        {
            _thread = new Thread(() => Run(timedMs, repeatKey: !isMouse))
            {
                IsBackground = true,
                Name = "GClient.Holder"
            };
            _thread.Start();
        }
    }

    /// <summary>Repeat rate while a key is held, close to a fast typist's auto-repeat.</summary>
    private const int KeyRepeatMs = 40;

    private void Run(int timedMs, bool repeatKey)
    {
        var clock = Stopwatch.StartNew();
        try
        {
            while (true)
            {
                int wait = repeatKey ? KeyRepeatMs : 50;

                if (timedMs > 0)
                {
                    int left = timedMs - (int)clock.ElapsedMilliseconds;
                    if (left <= 0) break;
                    wait = Math.Min(wait, left);
                }

                if (_cancel.Wait(wait)) return;
                if (!_running) return;
                if (timedMs > 0 && clock.ElapsedMilliseconds >= timedMs) break;

                if (repeatKey)
                {
                    // Release takes the same gate, so no key-down can slip out
                    // after the matching key-up.
                    lock (_gate)
                    {
                        if (!_running || !_down) return;
                        Native.KeyDown(_vk);
                    }
                }
            }
        }
        catch { /* the holder must never take the UI down */ }

        Stop();
    }

    public void Stop()
    {
        bool wasRunning;

        lock (_gate)
        {
            wasRunning = _running;
            _running = false;
            Release();
            _clock.Stop();
        }

        _cancel.Set();

        if (_thread is not null && _thread != Thread.CurrentThread)
        {
            try { _thread.Join(400); } catch { }
            _thread = null;
        }

        if (wasRunning) Finished?.Invoke();
    }

    /// <summary>Emergency release used from window close / app shutdown.</summary>
    public void ReleaseAll()
    {
        lock (_gate)
        {
            _running = false;
            Release();
        }
        _cancel.Set();
    }

    private void Press()
    {
        if (_down) return;
        if (_isMouse) Native.MouseDown(_mouse);
        else Native.KeyDown(_vk);
        _down = true;
    }

    private void Release()
    {
        if (!_down) return;
        if (_isMouse) Native.MouseUp(_mouse);
        else Native.KeyUp(_vk);
        _down = false;
    }
}
