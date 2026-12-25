using System.Runtime.InteropServices;

namespace GClient.Interop;

public enum MouseButtonKind { Left, Right, Middle }

public static class Native
{
    // ---------------- SendInput ----------------
    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT { public uint type; public InputUnion U; }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] public HARDWAREINPUT hi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }

    [StructLayout(LayoutKind.Sequential)]
    private struct HARDWAREINPUT { public uint uMsg; public ushort wParamL, wParamH; }

    private const uint INPUT_MOUSE = 0, INPUT_KEYBOARD = 1;
    private const uint KEYEVENTF_KEYUP = 0x0002, KEYEVENTF_UNICODE = 0x0004;
    private const uint MOUSEEVENTF_LEFTDOWN = 0x0002, MOUSEEVENTF_LEFTUP = 0x0004;
    private const uint MOUSEEVENTF_RIGHTDOWN = 0x0008, MOUSEEVENTF_RIGHTUP = 0x0010;
    private const uint MOUSEEVENTF_MIDDLEDOWN = 0x0020, MOUSEEVENTF_MIDDLEUP = 0x0040;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKey(uint uCode, uint uMapType);

    /// <summary>Scan code for a virtual key, so games that read raw input see the hold.</summary>
    private static ushort ScanOf(ushort vk)
    {
        try { return (ushort)MapVirtualKey(vk, 0); }
        catch { return 0; }
    }

    public static void Click(MouseButtonKind button, bool doubleClick)
    {
        (uint down, uint up) = button switch
        {
            MouseButtonKind.Right => (MOUSEEVENTF_RIGHTDOWN, MOUSEEVENTF_RIGHTUP),
            MouseButtonKind.Middle => (MOUSEEVENTF_MIDDLEDOWN, MOUSEEVENTF_MIDDLEUP),
            _ => (MOUSEEVENTF_LEFTDOWN, MOUSEEVENTF_LEFTUP),
        };

        var list = new List<INPUT>(8);
        void Pair()
        {
            list.Add(new INPUT { type = INPUT_MOUSE, U = new InputUnion { mi = new MOUSEINPUT { dwFlags = down } } });
            list.Add(new INPUT { type = INPUT_MOUSE, U = new InputUnion { mi = new MOUSEINPUT { dwFlags = up } } });
        }
        Pair();
        if (doubleClick) Pair();

        var arr = list.ToArray();
        SendInput((uint)arr.Length, arr, Marshal.SizeOf<INPUT>());
    }

    public static void TypeChar(char c)
    {
        var down = new INPUT { type = INPUT_KEYBOARD, U = new InputUnion { ki = new KEYBDINPUT { wScan = c, dwFlags = KEYEVENTF_UNICODE } } };
        var up = new INPUT { type = INPUT_KEYBOARD, U = new InputUnion { ki = new KEYBDINPUT { wScan = c, dwFlags = KEYEVENTF_UNICODE | KEYEVENTF_KEYUP } } };
        var arr = new[] { down, up };
        SendInput(2, arr, Marshal.SizeOf<INPUT>());
    }

    public static void TypeVk(ushort vk)
    {
        ushort scan = ScanOf(vk);
        var down = new INPUT { type = INPUT_KEYBOARD, U = new InputUnion { ki = new KEYBDINPUT { wVk = vk, wScan = scan } } };
        var up = new INPUT { type = INPUT_KEYBOARD, U = new InputUnion { ki = new KEYBDINPUT { wVk = vk, wScan = scan, dwFlags = KEYEVENTF_KEYUP } } };
        var arr = new[] { down, up };
        SendInput(2, arr, Marshal.SizeOf<INPUT>());
    }

    /// <summary>
    /// Sends Shift+Enter as one chord, so a line break inside a message drops to
    /// a new line without acting like a send / submit key press.
    /// </summary>
    public static void TypeShiftEnter()
    {
        ushort shiftScan = ScanOf(VK_LSHIFT);
        ushort enterScan = ScanOf(VK_RETURN);
        var arr = new[]
        {
            new INPUT { type = INPUT_KEYBOARD, U = new InputUnion { ki = new KEYBDINPUT { wVk = VK_LSHIFT, wScan = shiftScan } } },
            new INPUT { type = INPUT_KEYBOARD, U = new InputUnion { ki = new KEYBDINPUT { wVk = VK_RETURN, wScan = enterScan } } },
            new INPUT { type = INPUT_KEYBOARD, U = new InputUnion { ki = new KEYBDINPUT { wVk = VK_RETURN, wScan = enterScan, dwFlags = KEYEVENTF_KEYUP } } },
            new INPUT { type = INPUT_KEYBOARD, U = new InputUnion { ki = new KEYBDINPUT { wVk = VK_LSHIFT, wScan = shiftScan, dwFlags = KEYEVENTF_KEYUP } } },
        };
        SendInput((uint)arr.Length, arr, Marshal.SizeOf<INPUT>());
    }

    // ---------------- Hold helpers (Holder tab) ----------------

    /// <summary>Presses a virtual key and leaves it down until KeyUp is called.</summary>
    public static void KeyDown(ushort vk)
    {
        var down = new INPUT { type = INPUT_KEYBOARD, U = new InputUnion { ki = new KEYBDINPUT { wVk = vk, wScan = ScanOf(vk) } } };
        SendInput(1, new[] { down }, Marshal.SizeOf<INPUT>());
    }

    public static void KeyUp(ushort vk)
    {
        var up = new INPUT { type = INPUT_KEYBOARD, U = new InputUnion { ki = new KEYBDINPUT { wVk = vk, wScan = ScanOf(vk), dwFlags = KEYEVENTF_KEYUP } } };
        SendInput(1, new[] { up }, Marshal.SizeOf<INPUT>());
    }

    public static void MouseDown(MouseButtonKind button)
    {
        var down = new INPUT { type = INPUT_MOUSE, U = new InputUnion { mi = new MOUSEINPUT { dwFlags = ButtonFlags(button).down } } };
        SendInput(1, new[] { down }, Marshal.SizeOf<INPUT>());
    }

    public static void MouseUp(MouseButtonKind button)
    {
        var up = new INPUT { type = INPUT_MOUSE, U = new InputUnion { mi = new MOUSEINPUT { dwFlags = ButtonFlags(button).up } } };
        SendInput(1, new[] { up }, Marshal.SizeOf<INPUT>());
    }

    private static (uint down, uint up) ButtonFlags(MouseButtonKind button) => button switch
    {
        MouseButtonKind.Right => (MOUSEEVENTF_RIGHTDOWN, MOUSEEVENTF_RIGHTUP),
        MouseButtonKind.Middle => (MOUSEEVENTF_MIDDLEDOWN, MOUSEEVENTF_MIDDLEUP),
        _ => (MOUSEEVENTF_LEFTDOWN, MOUSEEVENTF_LEFTUP),
    };

    public const ushort VK_RETURN = 0x0D;
    public const ushort VK_LSHIFT = 0xA0;

    // ---------------- Hotkeys ----------------
    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    // ---------------- Timer resolution ----------------
    [DllImport("winmm.dll", EntryPoint = "timeBeginPeriod")]
    public static extern uint TimeBeginPeriod(uint uPeriod);

    [DllImport("winmm.dll", EntryPoint = "timeEndPeriod")]
    public static extern uint TimeEndPeriod(uint uPeriod);

    // ---------------- DWM glass ----------------
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    [StructLayout(LayoutKind.Sequential)]
    private struct MARGINS { public int cxLeftWidth, cxRightWidth, cyTopHeight, cyBottomHeight; }

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS margins);

    [StructLayout(LayoutKind.Sequential)]
    private struct DwmBlurBehind
    {
        public int Flags;
        [MarshalAs(UnmanagedType.Bool)] public bool Enable;
        public IntPtr Region;
        [MarshalAs(UnmanagedType.Bool)] public bool TransitionOnMaximized;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmEnableBlurBehindWindow(IntPtr hwnd, ref DwmBlurBehind blur);

    private const int DWM_BB_ENABLE = 0x1;

    // Undocumented but stable since Windows 10 1803: the accent policy that
    // turns on the real DWM acrylic blur behind a window.
    [StructLayout(LayoutKind.Sequential)]
    private struct AccentPolicy
    {
        public int AccentState;
        public int AccentFlags;
        public int GradientColor;
        public int AnimationId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowCompositionAttributeData
    {
        public int Attribute;
        public IntPtr Data;
        public int SizeOfData;
    }

    private const int WCA_ACCENT_POLICY = 19;
    private const int ACCENT_ENABLE_ACRYLICBLURBEHIND = 4;

    [DllImport("user32.dll")]
    private static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref WindowCompositionAttributeData data);

    /// <summary>
    /// Frosted smoked-glass tint (#78121622, stored as AABBGGRR) drawn by DWM
    /// behind the window. The alpha is ~47%, so desktop icons blur into soft
    /// colour washes without washing out the white UI text.
    /// </summary>
    public const uint AcrylicTint = 0x78221612;

    /// <summary>Enables the DWM acrylic backdrop with the smoked-glass tint.</summary>
    public static bool ApplyAcrylic(IntPtr hwnd, uint tint = AcrylicTint)
    {
        try
        {
            var accent = new AccentPolicy
            {
                AccentState = ACCENT_ENABLE_ACRYLICBLURBEHIND,
                AccentFlags = 2,
                GradientColor = unchecked((int)tint),
                AnimationId = 0
            };

            int size = Marshal.SizeOf<AccentPolicy>();
            IntPtr buffer = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(accent, buffer, false);
                var data = new WindowCompositionAttributeData
                {
                    Attribute = WCA_ACCENT_POLICY,
                    Data = buffer,
                    SizeOfData = size
                };
                return SetWindowCompositionAttribute(hwnd, ref data) != 0;
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        catch { return false; }
    }

    /// <summary>
    /// Marks the window as dark and keeps the DWM out of the corner shaping; with a
    /// layered window the alpha corners come from the shell itself.
    /// </summary>
    public static void PrepareCustomChrome(IntPtr hwnd)
    {
        try
        {
            int dark = 1;                                   // DWMWA_USE_IMMERSIVE_DARK_MODE
            DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));

            int dontRound = 1;                              // DWMWA_WINDOW_CORNER_PREFERENCE -> do not round
            DwmSetWindowAttribute(hwnd, 33, ref dontRound, sizeof(int));
        }
        catch { /* chrome is cosmetic */ }
    }

    public static void ApplyGlass(IntPtr hwnd)
    {
        try
        {
            int dark = 1;                                   // DWMWA_USE_IMMERSIVE_DARK_MODE
            DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));

            int round = 2;                                  // DWMWA_WINDOW_CORNER_PREFERENCE -> round
            DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int));

            // Accent acrylic paints the smoked slate backdrop. The client area
            // is not extended into the frame: on Windows 11 the Aero glass fill
            // ignores the accent colour (it uses the system accent palette).
            ApplyAcrylic(hwnd);

            var blur = new DwmBlurBehind
            {
                Flags = DWM_BB_ENABLE,
                Enable = true,
                Region = IntPtr.Zero,
                TransitionOnMaximized = false
            };
            DwmEnableBlurBehindWindow(hwnd, ref blur);
        }
        catch { /* backdrop is cosmetic; the app draws its own glass */ }
    }

    // ---------------- auto clicker / macro input ----------------

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out POINT point);

    public static bool MoveCursorTo(int x, int y)
    {
        try { return SetCursorPos(x, y); }
        catch { return false; }
    }

    public static bool GetCursorPosition(out int x, out int y)
    {
        x = y = 0;
        try
        {
            if (!GetCursorPos(out POINT p)) return false;
            x = p.X;
            y = p.Y;
            return true;
        }
        catch { return false; }
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    private const int SM_XVIRTUALSCREEN = 76, SM_YVIRTUALSCREEN = 77;
    private const int SM_CXVIRTUALSCREEN = 78, SM_CYVIRTUALSCREEN = 79;

    /// <summary>Bounding box of the whole virtual desktop in physical pixels.</summary>
    public static void GetVirtualScreenBounds(out int x, out int y, out int w, out int h)
    {
        x = y = 0;
        w = h = 0;
        try
        {
            x = GetSystemMetrics(SM_XVIRTUALSCREEN);
            y = GetSystemMetrics(SM_YVIRTUALSCREEN);
            w = Math.Max(1, GetSystemMetrics(SM_CXVIRTUALSCREEN));
            h = Math.Max(1, GetSystemMetrics(SM_CYVIRTUALSCREEN));
        }
        catch
        {
            x = y = 0;
            w = Math.Max(1, w);
            h = Math.Max(1, h);
        }
    }
    private const uint MOUSEEVENTF_MOVE = 0x0001, MOUSEEVENTF_ABSOLUTE = 0x8000, MOUSEEVENTF_VIRTUALDESK = 0x4000;
    private const uint MOUSEEVENTF_WHEEL = 0x0800, MOUSEEVENTF_HWHEEL = 0x1000;
    private const uint MOUSEEVENTF_XDOWN = 0x0080, MOUSEEVENTF_XUP = 0x0100;
    private const uint KEYEVENTF_EXTENDEDKEY = 0x0001;

    /// <summary>Moves the pointer through SendInput so raw-input apps and games see it.</summary>
    public static void SendMacroMouseMove(int x, int y)
    {
        try
        {
            int vx = GetSystemMetrics(SM_XVIRTUALSCREEN);
            int vy = GetSystemMetrics(SM_YVIRTUALSCREEN);
            int vw = Math.Max(1, GetSystemMetrics(SM_CXVIRTUALSCREEN));
            int vh = Math.Max(1, GetSystemMetrics(SM_CYVIRTUALSCREEN));

            int nx = (int)Math.Round((x - vx) * 65535.0 / Math.Max(1, vw - 1));
            int ny = (int)Math.Round((y - vy) * 65535.0 / Math.Max(1, vh - 1));
            nx = Math.Clamp(nx, 0, 65535);
            ny = Math.Clamp(ny, 0, 65535);

            var input = new INPUT
            {
                type = INPUT_MOUSE,
                U = new InputUnion
                {
                    mi = new MOUSEINPUT
                    {
                        dx = nx,
                        dy = ny,
                        dwFlags = MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK
                    }
                }
            };
            SendInput(1, new[] { input }, Marshal.SizeOf<INPUT>());
        }
        catch { /* best effort */ }
    }

    /// <summary>Macro buttons: 0 left, 1 right, 2 middle, 3 X1, 4 X2.</summary>
    public static void SendMacroMouseButton(int button, bool down)
    {
        try
        {
            uint flag;
            uint data = 0;
            switch (button)
            {
                case 1: flag = down ? MOUSEEVENTF_RIGHTDOWN : MOUSEEVENTF_RIGHTUP; break;
                case 2: flag = down ? MOUSEEVENTF_MIDDLEDOWN : MOUSEEVENTF_MIDDLEUP; break;
                case 3: flag = down ? MOUSEEVENTF_XDOWN : MOUSEEVENTF_XUP; data = 1; break;
                case 4: flag = down ? MOUSEEVENTF_XDOWN : MOUSEEVENTF_XUP; data = 2; break;
                default: flag = down ? MOUSEEVENTF_LEFTDOWN : MOUSEEVENTF_LEFTUP; break;
            }

            var input = new INPUT
            {
                type = INPUT_MOUSE,
                U = new InputUnion { mi = new MOUSEINPUT { mouseData = data, dwFlags = flag } }
            };
            SendInput(1, new[] { input }, Marshal.SizeOf<INPUT>());
        }
        catch { /* best effort */ }
    }

    public static void SendMacroMouseWheel(int delta, bool horizontal)
    {
        try
        {
            var input = new INPUT
            {
                type = INPUT_MOUSE,
                U = new InputUnion
                {
                    mi = new MOUSEINPUT
                    {
                        mouseData = unchecked((uint)delta),
                        dwFlags = horizontal ? MOUSEEVENTF_HWHEEL : MOUSEEVENTF_WHEEL
                    }
                }
            };
            SendInput(1, new[] { input }, Marshal.SizeOf<INPUT>());
        }
        catch { /* best effort */ }
    }

    public static void SendMacroKey(int vk, int scan, bool up, bool extended)
    {
        try
        {
            uint flags = (up ? KEYEVENTF_KEYUP : 0) | (extended ? KEYEVENTF_EXTENDEDKEY : 0);
            var input = new INPUT
            {
                type = INPUT_KEYBOARD,
                U = new InputUnion
                {
                    ki = new KEYBDINPUT { wVk = (ushort)vk, wScan = (ushort)scan, dwFlags = flags }
                }
            };
            SendInput(1, new[] { input }, Marshal.SizeOf<INPUT>());
        }
        catch { /* best effort */ }
    }

    // ---------------- screen pixel (visual trigger) ----------------

    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern uint GetPixel(IntPtr hdc, int x, int y);

    public static bool GetScreenPixel(int x, int y, out byte r, out byte g, out byte b)
    {
        r = g = b = 0;
        try
        {
            IntPtr dc = GetDC(IntPtr.Zero);
            if (dc == IntPtr.Zero) return false;
            try
            {
                uint color = GetPixel(dc, x, y);
                if (color == 0xFFFFFFFF) return false;
                r = (byte)(color & 0xFF);
                g = (byte)((color >> 8) & 0xFF);
                b = (byte)((color >> 16) & 0xFF);
                return true;
            }
            finally { ReleaseDC(IntPtr.Zero, dc); }
        }
        catch { return false; }
    }

    // ---------------- low-level input hooks (macro recorder) ----------------

    public delegate IntPtr LowLevelHookProc(int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelHookProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    private const int WH_KEYBOARD_LL = 13, WH_MOUSE_LL = 14;

    public static IntPtr InstallLowLevelMouseHook(LowLevelHookProc proc)
    {
        try { return SetWindowsHookEx(WH_MOUSE_LL, proc, GetModuleHandle(null), 0); }
        catch { return IntPtr.Zero; }
    }

    public static IntPtr InstallLowLevelKeyboardHook(LowLevelHookProc proc)
    {
        try { return SetWindowsHookEx(WH_KEYBOARD_LL, proc, GetModuleHandle(null), 0); }
        catch { return IntPtr.Zero; }
    }

    public static void UninstallHook(IntPtr hook)
    {
        if (hook == IntPtr.Zero) return;
        try { UnhookWindowsHookEx(hook); } catch { /* best effort */ }
    }

    public static IntPtr CallNextLowLevelHook(IntPtr hook, int nCode, IntPtr wParam, IntPtr lParam)
    {
        try { return CallNextHookEx(hook, nCode, wParam, lParam); }
        catch { return IntPtr.Zero; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSLLHOOKSTRUCT
    {
        public POINT pt;
        public uint mouseData, flags, time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KBDLLHOOKSTRUCT
    {
        public uint vkCode, scanCode, flags, time;
        public IntPtr dwExtraInfo;
    }

    public static bool GetMouseHookData(IntPtr lParam, out int x, out int y, out uint mouseData, out uint flags)
    {
        x = y = 0;
        mouseData = flags = 0;
        try
        {
            var data = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
            x = data.pt.X;
            y = data.pt.Y;
            mouseData = data.mouseData;
            flags = data.flags;
            return true;
        }
        catch { return false; }
    }

    public static bool GetKeyboardHookData(IntPtr lParam, out int vk, out int scanCode, out uint flags)
    {
        vk = scanCode = 0;
        flags = 0;
        try
        {
            var data = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
            vk = (int)data.vkCode;
            scanCode = (int)data.scanCode;
            flags = data.flags;
            return true;
        }
        catch { return false; }
    }

    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);

    /// <summary>True while a physical or injected key is currently held (high bit of GetAsyncKeyState).</summary>
    public static bool IsKeyDown(int virtualKey)
    {
        try { return (GetAsyncKeyState(virtualKey) & 0x8000) != 0; }
        catch { return false; }
    }

    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(POINT point);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();

    public static bool IsPointOverWindow(IntPtr hwnd, int x, int y)
    {
        if (hwnd == IntPtr.Zero) return false;
        try
        {
            IntPtr at = WindowFromPoint(new POINT { X = x, Y = y });
            return at != IntPtr.Zero && GetAncestor(at, 2) == hwnd; // GA_ROOT = 2
        }
        catch { return false; }
    }

    public static bool IsWindowForeground(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        try { return GetForegroundWindow() == hwnd; }
        catch { return false; }
    }

    // ---------------- shutdown timer ----------------

    public const uint ES_CONTINUOUS = 0x80000000;
    public const uint ES_SYSTEM_REQUIRED = 0x00000001;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint SetThreadExecutionState(uint esFlags);

    /// <summary>
    /// Tells Windows that the calling thread needs the system to stay awake
    /// until the flag is released. Only stops automatic sleep; the display can
    /// still turn off. Per-thread, so the UI thread that starts a countdown
    /// must also be the one that releases it.
    /// </summary>
    public static void SetSystemAwake(bool on)
    {
        try { SetThreadExecutionState(ES_CONTINUOUS | (on ? ES_SYSTEM_REQUIRED : 0)); }
        catch { /* best effort */ }
    }

    private const uint EWX_LOGOFF = 0x00000000;
    private const uint EWX_SHUTDOWN = 0x00000001;
    private const uint EWX_REBOOT = 0x00000002;
    private const uint EWX_FORCE = 0x00000004;
    private const uint EWX_POWEROFF = 0x00000008;

    // Planned application maintenance, so Event Viewer records a clean reason.
    private const uint ShutdownReason = 0x80000000 | 0x00040000 | 0x00000004;

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ExitWindowsEx(uint flags, uint reason);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LockWorkStation();

    [DllImport("powrprof.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetSuspendState(
        [MarshalAs(UnmanagedType.U1)] bool hibernate,
        [MarshalAs(UnmanagedType.U1)] bool force,
        [MarshalAs(UnmanagedType.U1)] bool disableWakeEvent);

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID { public uint LowPart; public int HighPart; }

    [StructLayout(LayoutKind.Sequential)]
    private struct TOKEN_PRIVILEGES
    {
        public uint PrivilegeCount;
        public LUID Luid;
        public uint Attributes;
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(IntPtr process, uint desiredAccess, out IntPtr token);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LookupPrivilegeValue(string? system, string name, out LUID luid);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AdjustTokenPrivileges(IntPtr token, [MarshalAs(UnmanagedType.Bool)] bool disableAll,
        ref TOKEN_PRIVILEGES newState, uint bufferLength, IntPtr previousState, IntPtr returnLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    private const uint TOKEN_ADJUST_PRIVILEGES = 0x0020;
    private const uint TOKEN_QUERY = 0x0008;
    private const uint SE_PRIVILEGE_ENABLED = 0x0002;
    private const int ERROR_SUCCESS = 0;

    /// <summary>Enables SeShutdownPrivilege for this process; required by ExitWindowsEx.</summary>
    private static bool EnableShutdownPrivilege()
    {
        try
        {
            if (!OpenProcessToken(GetCurrentProcess(), TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, out IntPtr token))
                return false;

            try
            {
                if (!LookupPrivilegeValue(null, "SeShutdownPrivilege", out LUID luid)) return false;

                var state = new TOKEN_PRIVILEGES
                {
                    PrivilegeCount = 1,
                    Luid = luid,
                    Attributes = SE_PRIVILEGE_ENABLED
                };

                if (!AdjustTokenPrivileges(token, false, ref state, 0, IntPtr.Zero, IntPtr.Zero)) return false;

                // AdjustTokenPrivileges succeeds with ERROR_NOT_ALL_ASSIGNED when the
                // account is not allowed to shut down the machine.
                return Marshal.GetLastWin32Error() == ERROR_SUCCESS;
            }
            finally { CloseHandle(token); }
        }
        catch { return false; }
    }

    /// <summary>
    /// Shuts down and powers off Windows. Force closes running programs
    /// without prompting; non-force lets them ask about unsaved work.
    /// </summary>
    public static bool ShutdownWindows(bool force)
    {
        try
        {
            if (!EnableShutdownPrivilege()) return false;
            uint flags = EWX_SHUTDOWN | EWX_POWEROFF | (force ? EWX_FORCE : 0);
            return ExitWindowsEx(flags, ShutdownReason);
        }
        catch { return false; }
    }

    public static bool RestartWindows(bool force)
    {
        try
        {
            if (!EnableShutdownPrivilege()) return false;
            return ExitWindowsEx(EWX_REBOOT | (force ? EWX_FORCE : 0), ShutdownReason);
        }
        catch { return false; }
    }

    public static bool LogoffWindows(bool force)
    {
        try
        {
            if (!EnableShutdownPrivilege()) return false;
            return ExitWindowsEx(EWX_LOGOFF | (force ? EWX_FORCE : 0), 0);
        }
        catch { return false; }
    }

    /// <summary>Sleeps or hibernates the machine. Force suspends without app veto prompts.</summary>
    public static bool SuspendWindows(bool hibernate, bool force)
    {
        try { return SetSuspendState(hibernate, force, false); }
        catch { return false; }
    }

    /// <summary>Locks the workstation (the Win+L equivalent).</summary>
    public static bool LockWindows()
    {
        try { return LockWorkStation(); }
        catch { return false; }
    }

    // ---------------- memory ----------------

    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
    [DllImport("psapi.dll", SetLastError = true)] private static extern bool EmptyWorkingSet(IntPtr process);

    /// <summary>
    /// Drops resident pages while the window is hidden. The private heap is
    /// untouched (there is no safe way to shrink a live WPF tree), but a tray
    /// process then reports a fraction of the memory it uses while visible.
    /// Pages fault back in when the window is shown again.
    /// </summary>
    public static void TrimWorkingSet()
    {
        try { EmptyWorkingSet(GetCurrentProcess()); }
        catch { /* trimming is best effort */ }
    }

    // ---------------- maximize bounds ----------------

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    public struct MINMAXINFO
    {
        public POINT ptReserved, ptMaxSize, ptMaxPosition, ptMinTrackSize, ptMaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor, rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);

    private const uint MONITOR_DEFAULTTONEAREST = 2;

    /// <summary>
    /// Limits maximize to the monitor work area and applies the window's
    /// minimum size. WindowChrome otherwise lets the frame overhang the screen
    /// by the resize border, which crops the glass edge and slides it under the
    /// taskbar. Our hook runs in place of WPF's own WM_GETMINMAXINFO handler, so
    /// the MinWidth / MinHeight from the Window have to be enforced here too.
    /// </summary>
    public static bool ConstrainToWorkArea(IntPtr hwnd, IntPtr lParam, double minWidthDip = 0, double minHeightDip = 0)
    {
        try
        {
            IntPtr monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
            if (monitor == IntPtr.Zero) return false;

            var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (!GetMonitorInfo(monitor, ref info)) return false;

            var mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);
            mmi.ptMaxPosition.X = info.rcWork.Left - info.rcMonitor.Left;
            mmi.ptMaxPosition.Y = info.rcWork.Top - info.rcMonitor.Top;
            mmi.ptMaxSize.X = info.rcWork.Right - info.rcWork.Left;
            mmi.ptMaxSize.Y = info.rcWork.Bottom - info.rcWork.Top;

            uint dpi = GetDpiForWindow(hwnd);
            if (dpi == 0) dpi = 96;
            double scale = dpi / 96.0;

            if (minWidthDip > 0)
                mmi.ptMinTrackSize.X = (int)Math.Round(minWidthDip * scale);
            if (minHeightDip > 0)
                mmi.ptMinTrackSize.Y = (int)Math.Round(minHeightDip * scale);

            Marshal.StructureToPtr(mmi, lParam, false);
            return true;
        }
        catch { return false; }
    }

    // ---------------- rounded window region ----------------

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int SetWindowRgn(IntPtr hwnd, IntPtr region, bool redraw);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateRoundRectRgn(int left, int top, int right, int bottom, int width, int height);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);

    /// <summary>
    /// Clips the whole HWND to the same rounded outline as the glass shell, so
    /// the square DWM acrylic sheet cannot peek out behind the rounded corners.
    /// The radius is in device-independent units and scaled by the window DPI.
    /// </summary>
    public static void ApplyRoundedRegion(IntPtr hwnd, double radiusDip)
    {
        try
        {
            if (hwnd == IntPtr.Zero) return;
            if (!GetWindowRect(hwnd, out var rect)) return;

            int w = rect.Right - rect.Left;
            int h = rect.Bottom - rect.Top;
            if (w <= 0 || h <= 0) return;

            uint dpi = GetDpiForWindow(hwnd);
            if (dpi == 0) dpi = 96;

            int diameter = Math.Max(2, (int)Math.Round(radiusDip * 2.0 * dpi / 96.0));
            IntPtr region = CreateRoundRectRgn(0, 0, w + 1, h + 1, diameter, diameter);
            if (region == IntPtr.Zero) return;

            // On success the system owns the region; only delete on failure.
            if (SetWindowRgn(hwnd, region, true) == 0) DeleteObject(region);
        }
        catch { /* clipping is cosmetic */ }
    }
}
