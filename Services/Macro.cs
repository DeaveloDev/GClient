using System.Diagnostics;
using System.Text.Json.Serialization;
using System.Windows.Input;
using GClient.Interop;

namespace GClient.Services;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum MacroEventKind { Move, Down, Up, Wheel, KeyDown, KeyUp }

/// <summary>One recorded input event. TimeMs is relative to the start of the macro.</summary>
public sealed class MacroEvent
{
    public int TimeMs { get; set; }
    public MacroEventKind Kind { get; set; }

    /// <summary>Screen coordinates for Move / Down / Up.</summary>
    public int X { get; set; }
    public int Y { get; set; }

    /// <summary>0 left, 1 right, 2 middle, 3 X1, 4 X2.</summary>
    public int Button { get; set; }

    public int WheelDelta { get; set; }
    public bool Horizontal { get; set; }

    public int KeyCode { get; set; }
    public int ScanCode { get; set; }
    public bool Extended { get; set; }
}

public interface IMacroSink
{
    void Send(MacroEvent ev);
}

public sealed class NativeMacroSink : IMacroSink
{
    public void Send(MacroEvent ev)
    {
        switch (ev.Kind)
        {
            case MacroEventKind.Move:
                Native.SendMacroMouseMove(ev.X, ev.Y);
                break;
            case MacroEventKind.Down:
                Native.SendMacroMouseButton(ev.Button, true);
                break;
            case MacroEventKind.Up:
                Native.SendMacroMouseButton(ev.Button, false);
                break;
            case MacroEventKind.Wheel:
                Native.SendMacroMouseWheel(ev.WheelDelta, ev.Horizontal);
                break;
            case MacroEventKind.KeyDown:
                Native.SendMacroKey(ev.KeyCode, ev.ScanCode, false, ev.Extended);
                break;
            case MacroEventKind.KeyUp:
                Native.SendMacroKey(ev.KeyCode, ev.ScanCode, true, ev.Extended);
                break;
        }
    }
}

/// <summary>
/// Replays recorded mouse / wheel / keyboard events with their original timing.
/// Tracks every button and key that is down so Stop, a loop boundary or a finish
/// always releases the input and cannot leave a key stuck.
/// </summary>
public sealed class MacroPlayer
{
    private readonly IMacroSink _sink;
    private readonly ManualResetEventSlim _cancel = new(false);

    private Thread? _thread;
    private volatile bool _running;
    private volatile bool _stopRequested;
    private long _loops;
    private int _eventCount;
    private int _eventIndex;
    private SynchronizationContext? _ui;

    public MacroPlayer(IMacroSink? sink = null)
    {
        _sink = sink ?? new NativeMacroSink();
    }

    public bool IsRunning => _running;
    public long Loops => Interlocked.Read(ref _loops);
    public int EventCount => Volatile.Read(ref _eventCount);
    public int EventIndex => Volatile.Read(ref _eventIndex);

    /// <summary>Raised on the UI thread when a non-looping macro finishes by itself.</summary>
    public event Action? Completed;

    public static int DurationOf(IReadOnlyList<MacroEvent> events) =>
        events.Count == 0 ? 0 : Math.Max(0, events[^1].TimeMs);

    public bool Start(IReadOnlyList<MacroEvent> events, bool loop)
    {
        if (_running || events.Count == 0) return false;

        var copy = events.ToArray();
        _stopRequested = false;
        _running = true;
        _ui = SynchronizationContext.Current;
        Volatile.Write(ref _eventCount, copy.Length);
        Volatile.Write(ref _eventIndex, 0);
        Interlocked.Exchange(ref _loops, 0);
        _cancel.Reset();

        _thread = new Thread(() => PlaybackLoop(copy, loop))
        {
            IsBackground = true,
            Priority = ThreadPriority.AboveNormal,
            Name = "GClient.MacroPlayer"
        };
        _thread.Start();
        return true;
    }

    public void Stop()
    {
        if (!_running && _thread is null) return;

        _stopRequested = true;
        _running = false;
        _cancel.Set();
        try { _thread?.Join(1000); } catch { }
        _thread = null;
    }

    private void PlaybackLoop(MacroEvent[] events, bool loop)
    {
        Native.TimeBeginPeriod(1);
        var pressedKeys = new Dictionary<int, MacroEvent>();
        var pressedButtons = new Dictionary<int, MacroEvent>();

        try
        {
            bool firstPass = true;
            while (_running)
            {
                if (!firstPass && _cancel.Wait(40)) break;
                firstPass = false;

                var sw = Stopwatch.StartNew();
                for (int i = 0; i < events.Length; i++)
                {
                    if (!WaitUntil(sw, events[i].TimeMs)) return;

                    var ev = events[i];
                    _sink.Send(ev);
                    Track(ev, pressedKeys, pressedButtons);
                    Volatile.Write(ref _eventIndex, i + 1);
                }

                ReleaseHeld(pressedKeys, pressedButtons);
                Interlocked.Increment(ref _loops);
                Volatile.Write(ref _eventIndex, 0);

                if (!loop) break;
            }
        }
        finally
        {
            ReleaseHeld(pressedKeys, pressedButtons);
            Native.TimeEndPeriod(1);
            _running = false;
            if (!_stopRequested) PostCompleted();
        }
    }

    private bool WaitUntil(Stopwatch sw, int targetMs)
    {
        while (_running)
        {
            long rem = targetMs - sw.ElapsedMilliseconds;
            if (rem <= 0) return true;

            if (rem > 4)
            {
                if (_cancel.Wait((int)Math.Min(rem - 2, 8))) return false;
            }
            else Thread.SpinWait(120);
        }
        return false;
    }

    private void Track(MacroEvent ev, Dictionary<int, MacroEvent> keys, Dictionary<int, MacroEvent> buttons)
    {
        switch (ev.Kind)
        {
            case MacroEventKind.Down:
                buttons[ev.Button] = ev;
                break;
            case MacroEventKind.Up:
                buttons.Remove(ev.Button);
                break;
            case MacroEventKind.KeyDown:
                keys[ev.KeyCode] = ev;
                break;
            case MacroEventKind.KeyUp:
                keys.Remove(ev.KeyCode);
                break;
        }
    }

    private void ReleaseHeld(Dictionary<int, MacroEvent> keys, Dictionary<int, MacroEvent> buttons)
    {
        if (buttons.Count > 0)
        {
            foreach (var ev in buttons.Values.ToArray())
                _sink.Send(new MacroEvent { Kind = MacroEventKind.Up, Button = ev.Button, X = ev.X, Y = ev.Y });
            buttons.Clear();
        }

        if (keys.Count > 0)
        {
            foreach (var ev in keys.Values.ToArray())
                _sink.Send(new MacroEvent
                {
                    Kind = MacroEventKind.KeyUp,
                    KeyCode = ev.KeyCode,
                    ScanCode = ev.ScanCode,
                    Extended = ev.Extended
                });
            keys.Clear();
        }
    }

    private void PostCompleted()
    {
        var ui = _ui;
        void Notify() => Completed?.Invoke();

        if (ui is not null) ui.Post(_ => Notify(), null);
        else Notify();
    }
}

/// <summary>
/// Captures global mouse and keyboard input with lightweight low-level hooks.
/// Events generated by GClient itself (including clicks on GClient) are ignored.
/// F10 (or the supplied stop key) and the configured macro start / stop hotkey end
/// recording and are never recorded. Hooks are installed on the UI thread so
/// WPF's message pump dispatches them.
/// </summary>
public sealed class MacroRecorder : IDisposable
{
    private const int MaxEvents = 30_000;
    private const int MaxDurationMs = 300_000;
    public const uint DefaultStopVk = 0x79; // F10

    private const int WM_KEYDOWN = 0x0100, WM_KEYUP = 0x0101, WM_SYSKEYDOWN = 0x0104, WM_SYSKEYUP = 0x0105;
    private const int WM_MOUSEMOVE = 0x0200, WM_LBUTTONDOWN = 0x0201, WM_LBUTTONUP = 0x0202;
    private const int WM_RBUTTONDOWN = 0x0204, WM_RBUTTONUP = 0x0205;
    private const int WM_MBUTTONDOWN = 0x0207, WM_MBUTTONUP = 0x0208;
    private const int WM_MOUSEWHEEL = 0x020A, WM_XBUTTONDOWN = 0x020B, WM_XBUTTONUP = 0x020C;
    private const int WM_MOUSEHWHEEL = 0x020E;
    private const uint LLMHF_INJECTED = 0x01;
    private const uint LLKHF_EXTENDED = 0x01, LLKHF_INJECTED = 0x10, LLKHF_LOWER_IL_INJECTED = 0x02;

    private readonly List<MacroEvent> _events = new();
    private readonly Stopwatch _clock = new();

    private Native.LowLevelHookProc? _mouseProc;
    private Native.LowLevelHookProc? _keyProc;
    private IntPtr _mouseHook, _keyHook, _ownHwnd;
    private uint _stopVk = DefaultStopVk;
    private volatile bool _recording;
    private bool _stopSignal;
    private int _durationMs;
    private long _lastMoveMs = -1000;
    private HotkeyBinding? _stopHotkey;
    private bool _stopHotkeyDown;
    private bool _stopPointerPending;

    public bool IsRecording => _recording;
    public bool LimitReached { get; private set; }
    public int DurationMs => _durationMs;
    public IReadOnlyList<MacroEvent> Events => _events;

    /// <summary>Raised from a hook callback when F10 or a safety limit ends the take.</summary>
    public event Action? StopRequested;

    public bool Start(IntPtr ownHwnd, uint stopVk = DefaultStopVk, HotkeyBinding? macroHotkey = null)
    {
        if (_recording) return false;

        _events.Clear();
        _ownHwnd = ownHwnd;
        _stopVk = stopVk;
        _stopHotkey = macroHotkey is { IsNone: false } ? macroHotkey : null;
        _stopHotkeyDown = false;
        _stopPointerPending = false;
        _stopSignal = false;
        LimitReached = false;
        _durationMs = 0;
        _lastMoveMs = -1000;

        _mouseProc = OnMouseHook;
        _keyProc = OnKeyboardHook;

        _mouseHook = Native.InstallLowLevelMouseHook(_mouseProc);
        _keyHook = Native.InstallLowLevelKeyboardHook(_keyProc);

        if (_mouseHook == IntPtr.Zero || _keyHook == IntPtr.Zero)
        {
            Unhook();
            return false;
        }

        _recording = true;
        _clock.Restart();
        return true;
    }

    public MacroEvent[] Stop()
    {
        if (!_recording)
        {
            Unhook();
            return _events.ToArray();
        }

        _recording = false;
        _stopHotkeyDown = false;
        _stopPointerPending = false;
        Unhook();
        _clock.Stop();
        _durationMs = (int)Math.Clamp(_clock.ElapsedMilliseconds, 0, MaxDurationMs);

        CloseDanglingInputs();
        return _events.ToArray();
    }

    public void Dispose()
    {
        Stop();
    }

    private void Unhook()
    {
        if (_mouseHook != IntPtr.Zero)
        {
            Native.UninstallHook(_mouseHook);
            _mouseHook = IntPtr.Zero;
        }
        if (_keyHook != IntPtr.Zero)
        {
            Native.UninstallHook(_keyHook);
            _keyHook = IntPtr.Zero;
        }
        _mouseProc = null;
        _keyProc = null;
    }

    private IntPtr OnMouseHook(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            try
            {
                int message = wParam.ToInt32();
                if (_recording && TryConsumeStopPointer(message, lParam)) return (IntPtr)1;
                if (_recording && !_stopSignal && !_stopPointerPending) HandleMouse(message, lParam);
            }
            catch { /* never let a hook exception reach the OS */ }
        }
        return Native.CallNextLowLevelHook(_mouseHook, nCode, wParam, lParam);
    }

    /// <summary>
    /// Swallows the mouse button bound to macro start / stop while recording, so
    /// it neither appears in the take nor reaches the global hotkey mouse hook.
    /// The press is held until its release, then ends the take; that keeps the
    /// matching up event out of the foreground app too.
    /// </summary>
    private bool TryConsumeStopPointer(int message, IntPtr lParam)
    {
        if (_stopHotkey is not { IsMouse: true } hotkey) return false;

        HotkeyPointer hit = HotkeyPointer.None;
        bool down = false;
        switch (message)
        {
            case WM_MBUTTONDOWN:
                hit = HotkeyPointer.Middle;
                down = true;
                break;
            case WM_MBUTTONUP:
                hit = HotkeyPointer.Middle;
                break;
            case WM_XBUTTONDOWN:
            case WM_XBUTTONUP:
                if (!Native.GetMouseHookData(lParam, out _, out _, out uint mouseData, out _)) return false;
                int button = (int)((mouseData >> 16) & 0xFFFF);
                hit = button == 1 ? HotkeyPointer.XButton1
                     : button == 2 ? HotkeyPointer.XButton2
                     : HotkeyPointer.None;
                down = message == WM_XBUTTONDOWN;
                break;
            default:
                return false;
        }

        if (hit == HotkeyPointer.None || hit != hotkey.Pointer) return false;

        if (down)
        {
            if (!_stopPointerPending && !_stopSignal) _stopPointerPending = true;
        }
        else if (_stopPointerPending)
        {
            _stopPointerPending = false;
            RaiseStopRequested();
        }
        return true;
    }

    private IntPtr OnKeyboardHook(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            try
            {
                int message = wParam.ToInt32();
                bool down = message == WM_KEYDOWN || message == WM_SYSKEYDOWN;
                bool up = message == WM_KEYUP || message == WM_SYSKEYUP;

                if (Native.GetKeyboardHookData(lParam, out int vk, out int scan, out uint flags))
                {
                    // The stop key is handled before the injected filter so an
                    // automation tool can finish a recording too.
                    if (vk == _stopVk && (down || up))
                    {
                        if (down) RaiseStopRequested();
                        return (IntPtr)1;
                    }

                    // The configured macro start / stop hotkey ends the take too
                    // and is swallowed, even for a modifier chord, so it is never
                    // replayed from inside the macro.
                    if (_recording && _stopHotkey is { IsMouse: false } hotkey &&
                        vk == hotkey.VirtualKey && (down || up))
                    {
                        if (down)
                        {
                            if (!_stopHotkeyDown && HotkeyModifiersHeld(hotkey.Modifiers))
                            {
                                _stopHotkeyDown = true;
                                StripHotkeyModifierDowns(hotkey.Modifiers);
                                RaiseStopRequested();
                            }
                            if (_stopHotkeyDown) return (IntPtr)1;
                        }
                        else if (_stopHotkeyDown)
                        {
                            _stopHotkeyDown = false;
                            return (IntPtr)1;
                        }
                    }

                    if (_recording && !_stopSignal && (down || up) &&
                        (flags & (LLKHF_INJECTED | LLKHF_LOWER_IL_INJECTED)) == 0 &&
                        !Native.IsWindowForeground(_ownHwnd))
                    {
                        if (CheckLimit()) return Native.CallNextLowLevelHook(_keyHook, nCode, wParam, lParam);

                        _events.Add(new MacroEvent
                        {
                            TimeMs = Now,
                            Kind = down ? MacroEventKind.KeyDown : MacroEventKind.KeyUp,
                            KeyCode = vk,
                            ScanCode = scan,
                            Extended = (flags & LLKHF_EXTENDED) != 0
                        });
                    }
                }
            }
            catch { /* never let a hook exception reach the OS */ }
        }

        return Native.CallNextLowLevelHook(_keyHook, nCode, wParam, lParam);
    }

    private void HandleMouse(int message, IntPtr lParam)
    {
        if (!Native.GetMouseHookData(lParam, out int x, out int y, out uint mouseData, out uint flags))
            return;

        if ((flags & LLMHF_INJECTED) != 0) return;
        if (Native.IsPointOverWindow(_ownHwnd, x, y)) return; // ignore clicks on GClient itself
        if (CheckLimit()) return;

        int now = Now;
        switch (message)
        {
            case WM_MOUSEMOVE:
                if (now - _lastMoveMs < 8) return; // ~125 Hz movement sampling keeps macros light
                _lastMoveMs = now;
                _events.Add(new MacroEvent { TimeMs = now, Kind = MacroEventKind.Move, X = x, Y = y });
                break;

            case WM_LBUTTONDOWN: AddButton(now, x, y, 0, true); break;
            case WM_LBUTTONUP: AddButton(now, x, y, 0, false); break;
            case WM_RBUTTONDOWN: AddButton(now, x, y, 1, true); break;
            case WM_RBUTTONUP: AddButton(now, x, y, 1, false); break;
            case WM_MBUTTONDOWN: AddButton(now, x, y, 2, true); break;
            case WM_MBUTTONUP: AddButton(now, x, y, 2, false); break;
            case WM_XBUTTONDOWN:
            case WM_XBUTTONUP:
                int xb = (int)((mouseData >> 16) & 0xFFFF);
                AddButton(now, x, y, xb == 2 ? 4 : 3, message == WM_XBUTTONDOWN);
                break;

            case WM_MOUSEWHEEL:
            case WM_MOUSEHWHEEL:
                _events.Add(new MacroEvent
                {
                    TimeMs = now,
                    Kind = MacroEventKind.Wheel,
                    X = x,
                    Y = y,
                    WheelDelta = unchecked((short)((mouseData >> 16) & 0xFFFF)),
                    Horizontal = message == WM_MOUSEHWHEEL
                });
                break;
        }
    }

    private void AddButton(int now, int x, int y, int button, bool down)
    {
        _events.Add(new MacroEvent
        {
            TimeMs = now,
            Kind = down ? MacroEventKind.Down : MacroEventKind.Up,
            X = x,
            Y = y,
            Button = button
        });
    }

    private int Now => (int)Math.Clamp(_clock.ElapsedMilliseconds, 0, MaxDurationMs);

    private bool CheckLimit()
    {
        if (_events.Count < MaxEvents && _clock.ElapsedMilliseconds < MaxDurationMs) return false;

        LimitReached = true;
        RaiseStopRequested();
        return true;
    }

    private void RaiseStopRequested()
    {
        if (_stopSignal) return;
        _stopSignal = true;
        try { StopRequested?.Invoke(); } catch { }
    }

    private static bool IsAnyKeyDown(params int[] virtualKeys)
    {
        foreach (int vk in virtualKeys)
            if (Native.IsKeyDown(vk)) return true;
        return false;
    }

    private static bool HotkeyModifiersHeld(ModifierKeys modifiers)
    {
        if (modifiers.HasFlag(ModifierKeys.Control) && !IsAnyKeyDown(0x11, 0xA2, 0xA3)) return false;
        if (modifiers.HasFlag(ModifierKeys.Alt) && !IsAnyKeyDown(0x12, 0xA4, 0xA5)) return false;
        if (modifiers.HasFlag(ModifierKeys.Shift) && !IsAnyKeyDown(0x10, 0xA0, 0xA1)) return false;
        if (modifiers.HasFlag(ModifierKeys.Windows) && !IsAnyKeyDown(0x5B, 0x5C)) return false;
        return true;
    }

    /// <summary>
    /// Drops modifier key downs held only for the stop chord (for example the
    /// Ctrl and Shift in Ctrl+Shift+F7) while keeping earlier paired shortcuts.
    /// </summary>
    private void StripHotkeyModifierDowns(ModifierKeys modifiers)
    {
        var wanted = new HashSet<int>();
        if (modifiers.HasFlag(ModifierKeys.Control)) { wanted.Add(0x11); wanted.Add(0xA2); wanted.Add(0xA3); }
        if (modifiers.HasFlag(ModifierKeys.Alt)) { wanted.Add(0x12); wanted.Add(0xA4); wanted.Add(0xA5); }
        if (modifiers.HasFlag(ModifierKeys.Shift)) { wanted.Add(0x10); wanted.Add(0xA0); wanted.Add(0xA1); }
        if (modifiers.HasFlag(ModifierKeys.Windows)) { wanted.Add(0x5B); wanted.Add(0x5C); }
        if (wanted.Count == 0) return;

        var unmatchedUps = new HashSet<int>();
        for (int i = _events.Count - 1; i >= 0; i--)
        {
            var ev = _events[i];
            if (!wanted.Contains(ev.KeyCode)) continue;

            if (ev.Kind == MacroEventKind.KeyUp)
            {
                unmatchedUps.Add(ev.KeyCode);
            }
            else if (ev.Kind == MacroEventKind.KeyDown && !unmatchedUps.Remove(ev.KeyCode))
            {
                _events.RemoveAt(i);
            }
        }
    }

    /// <summary>Adds matching releases for anything still held when recording stops.</summary>
    private void CloseDanglingInputs()
    {
        var keys = new Dictionary<int, MacroEvent>();
        var buttons = new Dictionary<int, MacroEvent>();

        foreach (var ev in _events)
        {
            switch (ev.Kind)
            {
                case MacroEventKind.Down: buttons[ev.Button] = ev; break;
                case MacroEventKind.Up: buttons.Remove(ev.Button); break;
                case MacroEventKind.KeyDown: keys[ev.KeyCode] = ev; break;
                case MacroEventKind.KeyUp: keys.Remove(ev.KeyCode); break;
            }
        }

        int at = _events.Count == 0 ? 0 : _events[^1].TimeMs;
        foreach (var ev in buttons.Values)
            _events.Add(new MacroEvent { TimeMs = at, Kind = MacroEventKind.Up, Button = ev.Button, X = ev.X, Y = ev.Y });
        foreach (var ev in keys.Values)
            _events.Add(new MacroEvent
            {
                TimeMs = at,
                Kind = MacroEventKind.KeyUp,
                KeyCode = ev.KeyCode,
                ScanCode = ev.ScanCode,
                Extended = ev.Extended
            });
    }
}
