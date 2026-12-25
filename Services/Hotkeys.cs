using System.Runtime.InteropServices;
using System.Windows.Input;
using GClient.Interop;

namespace GClient.Services;

public enum HotkeyPointer { None, Middle, XButton1, XButton2 }

/// <summary>
/// A parsed global hotkey: either a keyboard chord (Ctrl+Shift+Q) or one of the
/// extra mouse buttons. The text form is round-trippable and stores verbatim in
/// settings.json.
/// </summary>
public sealed class HotkeyBinding
{
    private static readonly Dictionary<Key, string> Friendly = new()
    {
        [Key.Return] = "Enter",
        [Key.Escape] = "Esc",
        [Key.Back] = "Backspace",
        [Key.Space] = "Space",
        [Key.Tab] = "Tab",
        [Key.Capital] = "CapsLock",
        [Key.NumLock] = "NumLock",
        [Key.Scroll] = "ScrollLock",
        [Key.PrintScreen] = "PrintScreen",
        [Key.PageUp] = "PageUp",
        [Key.PageDown] = "PageDown",
        [Key.Insert] = "Insert",
        [Key.Delete] = "Delete",
        [Key.Home] = "Home",
        [Key.End] = "End",
        [Key.Up] = "Up",
        [Key.Down] = "Down",
        [Key.Left] = "Left",
        [Key.Right] = "Right",
        [Key.Apps] = "Menu",
    };

    private static readonly Dictionary<string, Key> FriendlyBack = BuildBackMap();

    public ModifierKeys Modifiers { get; private init; }
    public Key Key { get; private init; }
    public HotkeyPointer Pointer { get; private init; }

    public bool IsNone => Key == Key.None && Pointer == HotkeyPointer.None;
    public bool IsMouse => Pointer != HotkeyPointer.None;

    private static Dictionary<string, Key> BuildBackMap()
    {
        var map = new Dictionary<string, Key>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in Friendly) map[pair.Value] = pair.Key;
        map["Return"] = Key.Return;
        map["Escape"] = Key.Escape;
        map["Backspace"] = Key.Back;
        map["Del"] = Key.Delete;
        map["Ins"] = Key.Insert;
        map["PgUp"] = Key.PageUp;
        map["PgDn"] = Key.PageDown;
        return map;
    }

    public static HotkeyBinding None { get; } = new();

    public string Display
    {
        get
        {
            if (IsNone) return "None";
            if (IsMouse) return Pointer.ToString();

            var parts = new List<string>(4);
            if (Modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
            if (Modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
            if (Modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
            if (Modifiers.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
            parts.Add(KeyName(Key));
            return string.Join("+", parts);
        }
    }

    public static HotkeyBinding FromKey(Key key, ModifierKeys modifiers)
    {
        // A modifier held on its own is not a usable shortcut; the field keeps
        // waiting for the real key.
        if (key is Key.None or Key.LeftShift or Key.RightShift or Key.LeftCtrl or Key.RightCtrl
            or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin)
            return None;

        return new HotkeyBinding
        {
            Key = key,
            Modifiers = modifiers & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift | ModifierKeys.Windows)
        };
    }

    public static HotkeyBinding FromPointer(HotkeyPointer pointer) => new() { Pointer = pointer };

    public static HotkeyBinding Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return None;

        string raw = text.Trim();
        if (raw.Equals("None", StringComparison.OrdinalIgnoreCase)) return None;

        if (TryParsePointer(raw, out var pointer)) return FromPointer(pointer);

        var tokens = raw.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 0) return None;

        var modifiers = ModifierKeys.None;
        for (int i = 0; i < tokens.Length - 1; i++)
        {
            switch (tokens[i].ToLowerInvariant())
            {
                case "ctrl":
                case "control": modifiers |= ModifierKeys.Control; break;
                case "alt": modifiers |= ModifierKeys.Alt; break;
                case "shift": modifiers |= ModifierKeys.Shift; break;
                case "win":
                case "windows":
                case "meta": modifiers |= ModifierKeys.Windows; break;
                default: return None;
            }
        }

        var key = ParseKey(tokens[^1]);
        if (key == Key.None) return None;

        return FromKey(key, modifiers);
    }

    private static bool TryParsePointer(string text, out HotkeyPointer pointer)
    {
        pointer = HotkeyPointer.None;
        switch (text.ToLowerInvariant())
        {
            case "middle":
            case "mbutton":
            case "mmb":
                pointer = HotkeyPointer.Middle;
                return true;
            case "xbutton1":
            case "mouse4":
            case "m4":
            case "back":
                pointer = HotkeyPointer.XButton1;
                return true;
            case "xbutton2":
            case "mouse5":
            case "m5":
            case "forward":
                pointer = HotkeyPointer.XButton2;
                return true;
            default:
                return false;
        }
    }

    public static Key ParseKey(string token)
    {
        if (string.IsNullOrWhiteSpace(token)) return Key.None;

        if (FriendlyBack.TryGetValue(token, out var friendly)) return friendly;

        if (token.Length == 1)
        {
            char c = char.ToUpperInvariant(token[0]);
            if (c is >= 'A' and <= 'Z') return Key.A + (c - 'A');
            if (c is >= '0' and <= '9')
            {
                // The main row digits live in D0..D9.
                return Key.D0 + (c - '0');
            }
        }

        if (Enum.TryParse<Key>(token, ignoreCase: true, out var parsed) && parsed != Key.None)
            return parsed;

        try
        {
            var converted = new KeyConverter().ConvertFromString(token);
            if (converted is Key k) return k;
        }
        catch { /* not a key name */ }

        return Key.None;
    }

    public static string KeyName(Key key)
    {
        if (Friendly.TryGetValue(key, out var name)) return name;

        if (key is >= Key.D0 and <= Key.D9) return ((int)(key - Key.D0)).ToString();
        if (key is >= Key.A and <= Key.Z) return key.ToString();

        return key.ToString();
    }

    // ------------------------------------------------------------------ registration

    public uint NativeModifiers
    {
        get
        {
            uint mods = 0;
            if (Modifiers.HasFlag(ModifierKeys.Alt)) mods |= HotkeyService.MOD_ALT;
            if (Modifiers.HasFlag(ModifierKeys.Control)) mods |= HotkeyService.MOD_CONTROL;
            if (Modifiers.HasFlag(ModifierKeys.Shift)) mods |= HotkeyService.MOD_SHIFT;
            if (Modifiers.HasFlag(ModifierKeys.Windows)) mods |= HotkeyService.MOD_WIN;
            return mods;
        }
    }

    public uint VirtualKey => IsMouse ? 0 : (uint)KeyInterop.VirtualKeyFromKey(Key);
}

/// <summary>
/// Owns the RegisterHotKey keyboard chords plus a low-level mouse hook for the
/// extra mouse buttons. Pressed fires on the UI thread with the slot id.
/// </summary>
public sealed class HotkeyService : IDisposable
{
    public const uint MOD_ALT = 0x0001;
    public const uint MOD_CONTROL = 0x0002;
    public const uint MOD_SHIFT = 0x0004;
    public const uint MOD_WIN = 0x0008;
    private const uint MOD_NOREPEAT = 0x4000;

    private const int WH_MOUSE_LL = 14;
    private const int WM_MBUTTONDOWN = 0x0207;
    private const int WM_XBUTTONDOWN = 0x020B;
    private const int WM_XBUTTONUP = 0x020C;
    private const uint LLMHF_INJECTED = 0x01;

    private readonly IntPtr _hwnd;
    private readonly Dictionary<int, HotkeyBinding> _keyboard = new();
    private readonly Dictionary<int, HotkeyPointer> _mouse = new();

    private LowLevelMouseProc? _mouseProc;
    private IntPtr _mouseHook;

    public event Action<int>? Pressed;

    public HotkeyService(IntPtr hwnd) => _hwnd = hwnd;

    public bool TryRegister(int id, string? text, out string display, out string error)
    {
        Unregister(id);

        var binding = HotkeyBinding.Parse(text);
        display = binding.Display;
        error = string.Empty;

        if (binding.IsNone) return true;

        if (binding.IsMouse)
        {
            _mouse[id] = binding.Pointer;
            EnsureMouseHook();
            return true;
        }

        uint vk = binding.VirtualKey;
        if (vk == 0)
        {
            error = $"{display} cannot be used as a global hotkey";
            return false;
        }

        if (!Native.RegisterHotKey(_hwnd, id, MOD_NOREPEAT | binding.NativeModifiers, vk))
        {
            error = $"{display} is already used by another app";
            return false;
        }

        _keyboard[id] = binding;
        return true;
    }

    public void Unregister(int id)
    {
        _keyboard.Remove(id);
        _mouse.Remove(id);

        if (_hwnd != IntPtr.Zero) Native.UnregisterHotKey(_hwnd, id);

        if (_mouse.Count == 0) RemoveMouseHook();
    }

    public void UnregisterAll()
    {
        foreach (int id in _keyboard.Keys.ToArray())
            if (_hwnd != IntPtr.Zero) Native.UnregisterHotKey(_hwnd, id);
        _keyboard.Clear();
        _mouse.Clear();
        RemoveMouseHook();
    }

    /// <summary>Called from the window proc when WM_HOTKEY arrives.</summary>
    public void Raise(int id) => Pressed?.Invoke(id);

    // ------------------------------------------------------------------ mouse hook

    private void EnsureMouseHook()
    {
        if (_mouseHook != IntPtr.Zero) return;

        _mouseProc = MouseProc;
        _mouseHook = SetWindowsHookEx(WH_MOUSE_LL, _mouseProc, GetModuleHandle(null), 0);
    }

    private void RemoveMouseHook()
    {
        if (_mouseHook == IntPtr.Zero) return;
        UnhookWindowsHookEx(_mouseHook);
        _mouseHook = IntPtr.Zero;
        _mouseProc = null;
    }

    private IntPtr MouseProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            int msg = wParam.ToInt32();
            var data = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);

            // Software-generated clicks (macro playback, the auto clicker, UI
            // automation) must not re-trigger a mouse-bound global hotkey.
            if ((data.flags & LLMHF_INJECTED) != 0)
                return CallNextHookEx(_mouseHook, nCode, wParam, lParam);

            HotkeyPointer? hit = null;

            if (msg == WM_MBUTTONDOWN)
            {
                hit = HotkeyPointer.Middle;
            }
            else if (msg == WM_XBUTTONDOWN || msg == WM_XBUTTONUP)
            {
                int button = (int)((data.mouseData >> 16) & 0xFFFF);
                hit = button == 1 ? HotkeyPointer.XButton1
                    : button == 2 ? HotkeyPointer.XButton2
                    : null;
            }

            if (hit is not null && msg != WM_XBUTTONUP)
            {
                int id = FindMouseSlot(hit.Value);
                if (id > 0)
                {
                    var dispatcher = System.Windows.Application.Current?.Dispatcher;
                    if (dispatcher is not null) dispatcher.BeginInvoke(new Action(() => Pressed?.Invoke(id)));
                }
            }
        }

        return CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    private int FindMouseSlot(HotkeyPointer pointer)
    {
        foreach (var pair in _mouse)
            if (pair.Value == pointer) return pair.Key;
        return 0;
    }

    public void Dispose() => UnregisterAll();

    // ------------------------------------------------------------------ win32

    private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int x, y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSLLHOOKSTRUCT
    {
        public POINT pt;
        public uint mouseData;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);
}
