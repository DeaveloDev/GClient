using System.IO;
using System.Text.Json;

namespace GClient.Services;

public sealed class AppSettings
{
    public const int MaxClickIntervalMs = 86_400_000;   // 24 hours
    public const int MaxClickStartDelayMs = 86_400_000; // 24 hours
    public const long MaxClickStopCount = 1_000_000_000;
    public const int MaxClickStopAfterMs = 86_400_000;  // 24 hours

    // ---- Auto Clicker: timing ----
    public int ClickIntervalMs { get; set; } = 50;
    /// <summary>Legacy flag, kept in sync with ClickIntervalUnit == "s".</summary>
    public bool UseSeconds { get; set; }
    /// <summary>ms | s | min | hr</summary>
    public string ClickIntervalUnit { get; set; } = "ms";
    /// <summary>How long the button stays pressed per physical click, in ms (0 = instant).</summary>
    public int ClickDurationMs { get; set; } = 10;
    public int ClickStartDelayMs { get; set; }

    // ---- Auto Clicker: click type ----
    public string ClickButton { get; set; } = "Left";
    /// <summary>Single | Double | Triple | Hold</summary>
    public string ClickMode { get; set; } = "Single";
    /// <summary>Legacy flag, kept in sync with ClickMode == "Double".</summary>
    public bool DoubleClick { get; set; }

    // ---- Auto Clicker: limits ----
    /// <summary>Infinite | Clicks | Timer</summary>
    public string ClickStopMode { get; set; } = "Infinite";
    public long ClickStopCount { get; set; } = 100;
    public int ClickStopAfterMs { get; set; } = 10_000;

    // ---- Auto Clicker: target ----
    /// <summary>Cursor | Fixed | Sequence</summary>
    public string ClickTargetMode { get; set; } = "Cursor";
    public int ClickFixedX { get; set; }
    public int ClickFixedY { get; set; }
    public List<ClickPoint> ClickPoints { get; set; } = new();

    // ---- Auto Clicker: humanization ----
    public int JitterMs { get; set; }
    public int ClickPosJitterPx { get; set; }
    public int ClickHoldJitterPct { get; set; }

    // ---- Auto Clicker: visual trigger ----
    /// <summary>Off | Pixel | Image</summary>
    public string VisualMode { get; set; } = "Off";
    public int VisualX { get; set; }
    public int VisualY { get; set; }
    public string VisualColor { get; set; } = "#FFFFFF";
    public int VisualTolerancePct { get; set; } = 10;
    public string VisualImagePath { get; set; } = "";
    public int VisualRegionX { get; set; }
    public int VisualRegionY { get; set; }
    public int VisualRegionW { get; set; } = 800;
    public int VisualRegionH { get; set; } = 600;
    public int VisualScanMs { get; set; } = 250;

    // ---- Auto Clicker: macro ----
    public List<MacroEvent> MacroEvents { get; set; } = new();
    public bool MacroLoop { get; set; } = true;

    public List<string> Messages { get; set; } = new()
    {
        "Hello from GClient",
        "Liquid glass auto typer",
        "GG"
    };
    public int MessageDelayMs { get; set; } = 2000;
    public string OrderMode { get; set; } = "Top → Bottom";
    public bool EnterAfterMessage { get; set; } = true;
    /// <summary>True: a line break in a message sends Shift+Enter (new line). False: Enter.</summary>
    public bool LineBreakShiftEnter { get; set; } = true;

    /// <summary>Delay between individual characters, in milliseconds.</summary>
    public int TypingCharDelayMs { get; set; } = 6;
    /// <summary>Random +/- spread applied to each keystroke delay, in ms. 0 = off.</summary>
    public int TypingJitterMs { get; set; }
    /// <summary>How many full passes through the message list (1 = once).</summary>
    public int TypingRepeatCount { get; set; } = 1;
    public bool TypingInfinite { get; set; } = true;

    public string HotkeyClickToggle { get; set; } = "F6";
    public string HotkeyTypeToggle { get; set; } = "F9";
    public string HotkeyTypeReset { get; set; } = "Shift+F6";
    public string HotkeyHolderToggle { get; set; } = "F8";
    public string HotkeyMacroToggle { get; set; } = "F7";

    // ---- Holder tab ----
    public string HolderTargetMode { get; set; } = "Mouse";     // Mouse | Key
    public string HolderButton { get; set; } = "Left";          // Left | Right | Middle
    public string HolderKey { get; set; } = "W";
    public string HolderMode { get; set; } = "Until stopped";   // Until stopped | Timed
    public int HolderDurationMs { get; set; } = 1000;
    public bool HolderUseSeconds { get; set; }

    public bool MinimizeToTray { get; set; } = true;
    public bool AlwaysOnTop { get; set; }
    public bool StartMinimized { get; set; }

    // ---- Shutdown Timer ----
    /// <summary>Shutdown | Restart | Hibernate | Sleep | Logout | Lock.</summary>
    public string ShutdownAction { get; set; } = "Shutdown";
    public int ShutdownHours { get; set; }
    public int ShutdownMinutes { get; set; } = 30;
    public int ShutdownSeconds { get; set; }
    /// <summary>False (default) force-closes apps at zero; true lets Windows ask about unsaved work.</summary>
    public bool ShutdownGraceful { get; set; }
    /// <summary>Hold ES_SYSTEM_REQUIRED so the PC does not sleep on its own during the countdown.</summary>
    public bool ShutdownPreventSleep { get; set; } = true;

    // ---- Appearance ----
    /// <summary>Glass palette key, see Services/GlassTheme.Presets.</summary>
    public string GlassTheme { get; set; } = "Frost";
    /// <summary>How strongly the shell is smoked, in percent (30 = very clear, 96 = almost solid).</summary>
    public int GlassTintStrength { get; set; } = 56;

    public static string Directory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GClient");

    public static string FilePath => Path.Combine(Directory, "settings.json");

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var json = File.ReadAllText(FilePath);
                var s = JsonSerializer.Deserialize<AppSettings>(json, Options);
                if (s is not null)
                {
                    s.Messages ??= new List<string>();

                    using var doc = JsonDocument.Parse(json);
                    var root = doc.RootElement;

                    // Older builds saved the jitter under a message-gap name.
                    if (s.TypingJitterMs == 0 &&
                        root.TryGetProperty("MessageJitterMs", out var legacy) &&
                        legacy.TryGetInt32(out int legacyMs))
                    {
                        s.TypingJitterMs = Math.Clamp(legacyMs, 0, 1000);
                    }

                    s.ShutdownHours = Math.Clamp(s.ShutdownHours, 0, 99);
                    s.ShutdownMinutes = Math.Clamp(s.ShutdownMinutes, 0, 59);
                    s.ShutdownSeconds = Math.Clamp(s.ShutdownSeconds, 0, 59);
                    if (!Enum.TryParse<PowerAction>(s.ShutdownAction, true, out var power) || !Enum.IsDefined(power))
                        s.ShutdownAction = "Shutdown";
                    else
                        s.ShutdownAction = power.ToString();

                    // ---- Auto Clicker migration (older builds only had UseSeconds / DoubleClick) ----
                    string unit = NormalizeUnit(s.ClickIntervalUnit);
                    if (!root.TryGetProperty("ClickIntervalUnit", out _))
                        unit = s.UseSeconds ? "s" : "ms";
                    s.ClickIntervalUnit = unit;

                    string mode = NormalizeMode(s.ClickMode);
                    if (!root.TryGetProperty("ClickMode", out _))
                        mode = s.DoubleClick ? "Double" : "Single";
                    s.ClickMode = mode;

                    s.NormalizeClickSettings();
                    return s;
                }
            }
        }
        catch { /* corrupt settings fall back to defaults */ }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            System.IO.Directory.CreateDirectory(Directory);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Options));
        }
        catch { /* never crash the UI over a settings write */ }
    }

    // ------------------------------------------------------------------ auto clicker helpers

    public static string NormalizeUnit(string? value)
    {
        switch ((value ?? string.Empty).Trim().ToLowerInvariant())
        {
            case "s":
            case "sec":
            case "secs":
            case "second":
            case "seconds":
                return "s";
            case "m":
            case "min":
            case "mins":
            case "minute":
            case "minutes":
                return "min";
            case "h":
            case "hr":
            case "hrs":
            case "hour":
            case "hours":
                return "hr";
            default:
                return "ms";
        }
    }

    public static string NormalizeMode(string? value)
    {
        switch ((value ?? string.Empty).Trim().ToLowerInvariant())
        {
            case "double":
            case "doubleclick":
                return "Double";
            case "triple":
            case "tripleclick":
                return "Triple";
            case "hold":
                return "Hold";
            default:
                return "Single";
        }
    }

    private static string NormalizeOneOf(string? value, params string[] allowed)
    {
        foreach (var item in allowed)
            if (string.Equals(value?.Trim(), item, StringComparison.OrdinalIgnoreCase))
                return item;
        return allowed[0];
    }

    /// <summary>Clamps every persisted Auto Clicker value so bad or hand-edited JSON is harmless.</summary>
    public void NormalizeClickSettings()
    {
        ClickIntervalUnit = NormalizeUnit(ClickIntervalUnit);
        UseSeconds = ClickIntervalUnit == "s";

        ClickMode = NormalizeMode(ClickMode);
        DoubleClick = ClickMode == "Double";
        if (ClickMode == "Hold" && string.Equals(ClickStopMode, "Clicks", StringComparison.OrdinalIgnoreCase))
            ClickStopMode = "Infinite";

        ClickIntervalMs = Math.Clamp(ClickIntervalMs, 1, MaxClickIntervalMs);
        ClickDurationMs = Math.Clamp(ClickDurationMs, 0, 60_000);
        ClickStartDelayMs = Math.Clamp(ClickStartDelayMs, 0, MaxClickStartDelayMs);

        ClickButton = NormalizeOneOf(ClickButton, "Left", "Right", "Middle");
        ClickStopMode = NormalizeOneOf(ClickStopMode, "Infinite", "Clicks", "Timer");
        ClickStopCount = Math.Clamp(ClickStopCount, 1, MaxClickStopCount);
        ClickStopAfterMs = Math.Clamp(ClickStopAfterMs, 100, MaxClickStopAfterMs);
        ClickTargetMode = NormalizeOneOf(ClickTargetMode, "Cursor", "Fixed", "Sequence");

        ClickFixedX = Math.Clamp(ClickFixedX, -100_000, 100_000);
        ClickFixedY = Math.Clamp(ClickFixedY, -100_000, 100_000);

        ClickPoints = (ClickPoints ?? new List<ClickPoint>())
            .Where(p => p is not null)
            .Take(200)
            .Select(p => new ClickPoint(Math.Clamp(p.X, -100_000, 100_000), Math.Clamp(p.Y, -100_000, 100_000)))
            .ToList();

        JitterMs = Math.Clamp(JitterMs, 0, MaxClickIntervalMs);
        ClickPosJitterPx = Math.Clamp(ClickPosJitterPx, 0, 500);
        ClickHoldJitterPct = Math.Clamp(ClickHoldJitterPct, 0, 80);

        VisualMode = NormalizeOneOf(VisualMode, "Off", "Pixel", "Image");
        VisualX = Math.Clamp(VisualX, -100_000, 100_000);
        VisualY = Math.Clamp(VisualY, -100_000, 100_000);
        VisualColor = VisualProbe.TryParseColor(VisualColor, out byte r, out byte g, out byte b)
            ? $"#{r:X2}{g:X2}{b:X2}"
            : "#FFFFFF";
        VisualTolerancePct = Math.Clamp(VisualTolerancePct, 0, 100);
        VisualImagePath ??= string.Empty;
        VisualRegionX = Math.Clamp(VisualRegionX, -100_000, 100_000);
        VisualRegionY = Math.Clamp(VisualRegionY, -100_000, 100_000);
        VisualRegionW = Math.Clamp(VisualRegionW, 1, 4096);
        VisualRegionH = Math.Clamp(VisualRegionH, 1, 4096);
        VisualScanMs = Math.Clamp(VisualScanMs, 50, 5000);

        MacroEvents ??= new List<MacroEvent>();
        NormalizeMacroEvents(MacroEvents);

        // Looping is only safe with a global macro start / stop hotkey. Without
        // one, a loop that moves the mouse or clicks could trap the user.
        if (MacroLoop && HotkeyBinding.Parse(HotkeyMacroToggle).IsNone)
            MacroLoop = false;
    }

    private static void NormalizeMacroEvents(List<MacroEvent> events)
    {
        events.RemoveAll(e => e is null);
        if (events.Count > 30_000) events.RemoveRange(30_000, events.Count - 30_000);

        int last = 0;
        foreach (var ev in events)
        {
            ev.TimeMs = Math.Clamp(ev.TimeMs, last, 300_000);
            last = ev.TimeMs;
            ev.X = Math.Clamp(ev.X, -100_000, 100_000);
            ev.Y = Math.Clamp(ev.Y, -100_000, 100_000);
            ev.Button = Math.Clamp(ev.Button, 0, 4);
            ev.WheelDelta = Math.Clamp(ev.WheelDelta, short.MinValue, short.MaxValue);
            ev.KeyCode = Math.Clamp(ev.KeyCode, 0, 255);
            ev.ScanCode = Math.Clamp(ev.ScanCode, 0, 0xFFFF);
        }
    }

    /// <summary>Restores every Auto Clicker field (including points, visual trigger and macro) to defaults.</summary>
    public void ResetClickSettings()
    {
        var d = new AppSettings();
        ClickIntervalMs = d.ClickIntervalMs;
        UseSeconds = d.UseSeconds;
        ClickIntervalUnit = d.ClickIntervalUnit;
        ClickDurationMs = d.ClickDurationMs;
        ClickStartDelayMs = d.ClickStartDelayMs;
        ClickButton = d.ClickButton;
        ClickMode = d.ClickMode;
        DoubleClick = d.DoubleClick;
        ClickStopMode = d.ClickStopMode;
        ClickStopCount = d.ClickStopCount;
        ClickStopAfterMs = d.ClickStopAfterMs;
        ClickTargetMode = d.ClickTargetMode;
        ClickFixedX = d.ClickFixedX;
        ClickFixedY = d.ClickFixedY;
        ClickPoints = new List<ClickPoint>();
        JitterMs = d.JitterMs;
        ClickPosJitterPx = d.ClickPosJitterPx;
        ClickHoldJitterPct = d.ClickHoldJitterPct;
        VisualMode = d.VisualMode;
        VisualX = d.VisualX;
        VisualY = d.VisualY;
        VisualColor = d.VisualColor;
        VisualTolerancePct = d.VisualTolerancePct;
        VisualImagePath = d.VisualImagePath;
        VisualRegionX = d.VisualRegionX;
        VisualRegionY = d.VisualRegionY;
        VisualRegionW = d.VisualRegionW;
        VisualRegionH = d.VisualRegionH;
        VisualScanMs = d.VisualScanMs;
        MacroEvents = new List<MacroEvent>();
        MacroLoop = d.MacroLoop;
        NormalizeClickSettings();
    }
}
