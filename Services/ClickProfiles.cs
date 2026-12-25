using System.IO;
using System.Text.Json;

namespace GClient.Services;

/// <summary>
/// A named snapshot of every Auto Clicker setting: timing, click type, limits,
/// targets, humanization, visual trigger and the recorded macro. Stored as one
/// small JSON file per profile under %APPDATA%\GClient\profiles.
/// </summary>
public sealed class ClickProfile
{
    public string Name { get; set; } = "";

    // timing
    public int ClickIntervalMs { get; set; } = 50;
    public string ClickIntervalUnit { get; set; } = "ms";
    public int ClickDurationMs { get; set; } = 10;
    public int ClickStartDelayMs { get; set; }

    // click type
    public string ClickButton { get; set; } = "Left";
    public string ClickMode { get; set; } = "Single";

    // limits
    public string ClickStopMode { get; set; } = "Infinite";
    public long ClickStopCount { get; set; } = 100;
    public int ClickStopAfterMs { get; set; } = 10_000;

    // target
    public string ClickTargetMode { get; set; } = "Cursor";
    public int ClickFixedX { get; set; }
    public int ClickFixedY { get; set; }
    public List<ClickPoint> ClickPoints { get; set; } = new();

    // humanization
    public int JitterMs { get; set; }
    public int ClickPosJitterPx { get; set; }
    public int ClickHoldJitterPct { get; set; }

    // visual trigger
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

    // macro
    public List<MacroEvent> MacroEvents { get; set; } = new();
    public bool MacroLoop { get; set; } = true;

    public static ClickProfile FromSettings(AppSettings s, string name) => new()
    {
        Name = name,
        ClickIntervalMs = s.ClickIntervalMs,
        ClickIntervalUnit = s.ClickIntervalUnit,
        ClickDurationMs = s.ClickDurationMs,
        ClickStartDelayMs = s.ClickStartDelayMs,
        ClickButton = s.ClickButton,
        ClickMode = s.ClickMode,
        ClickStopMode = s.ClickStopMode,
        ClickStopCount = s.ClickStopCount,
        ClickStopAfterMs = s.ClickStopAfterMs,
        ClickTargetMode = s.ClickTargetMode,
        ClickFixedX = s.ClickFixedX,
        ClickFixedY = s.ClickFixedY,
        ClickPoints = s.ClickPoints.Select(p => new ClickPoint(p.X, p.Y)).ToList(),
        JitterMs = s.JitterMs,
        ClickPosJitterPx = s.ClickPosJitterPx,
        ClickHoldJitterPct = s.ClickHoldJitterPct,
        VisualMode = s.VisualMode,
        VisualX = s.VisualX,
        VisualY = s.VisualY,
        VisualColor = s.VisualColor,
        VisualTolerancePct = s.VisualTolerancePct,
        VisualImagePath = s.VisualImagePath,
        VisualRegionX = s.VisualRegionX,
        VisualRegionY = s.VisualRegionY,
        VisualRegionW = s.VisualRegionW,
        VisualRegionH = s.VisualRegionH,
        VisualScanMs = s.VisualScanMs,
        MacroEvents = s.MacroEvents.Select(CloneEvent).ToList(),
        MacroLoop = s.MacroLoop
    };

    public void ApplyTo(AppSettings s)
    {
        s.ClickIntervalMs = ClickIntervalMs;
        s.ClickIntervalUnit = ClickIntervalUnit;
        s.ClickDurationMs = ClickDurationMs;
        s.ClickStartDelayMs = ClickStartDelayMs;
        s.ClickButton = ClickButton;
        s.ClickMode = ClickMode;
        s.ClickStopMode = ClickStopMode;
        s.ClickStopCount = ClickStopCount;
        s.ClickStopAfterMs = ClickStopAfterMs;
        s.ClickTargetMode = ClickTargetMode;
        s.ClickFixedX = ClickFixedX;
        s.ClickFixedY = ClickFixedY;
        s.ClickPoints = (ClickPoints ?? new List<ClickPoint>()).Where(p => p is not null)
            .Select(p => new ClickPoint(p.X, p.Y)).ToList();
        s.JitterMs = JitterMs;
        s.ClickPosJitterPx = ClickPosJitterPx;
        s.ClickHoldJitterPct = ClickHoldJitterPct;
        s.VisualMode = VisualMode;
        s.VisualX = VisualX;
        s.VisualY = VisualY;
        s.VisualColor = VisualColor;
        s.VisualTolerancePct = VisualTolerancePct;
        s.VisualImagePath = VisualImagePath ?? "";
        s.VisualRegionX = VisualRegionX;
        s.VisualRegionY = VisualRegionY;
        s.VisualRegionW = VisualRegionW;
        s.VisualRegionH = VisualRegionH;
        s.VisualScanMs = VisualScanMs;
        s.MacroEvents = (MacroEvents ?? new List<MacroEvent>()).Where(e => e is not null).Select(CloneEvent).ToList();
        s.MacroLoop = MacroLoop;
        s.NormalizeClickSettings();
    }

    private static MacroEvent CloneEvent(MacroEvent e) => new()
    {
        TimeMs = e.TimeMs,
        Kind = e.Kind,
        X = e.X,
        Y = e.Y,
        Button = e.Button,
        WheelDelta = e.WheelDelta,
        Horizontal = e.Horizontal,
        KeyCode = e.KeyCode,
        ScanCode = e.ScanCode,
        Extended = e.Extended
    };
}

public static class ClickProfileStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public static string Directory => Path.Combine(AppSettings.Directory, "profiles");

    /// <summary>Turns a display name into a safe file base name ("" when unusable).</summary>
    public static string SanitizeName(string? name)
    {
        string trimmed = (name ?? string.Empty).Trim();
        if (trimmed.Length == 0) return "";

        var invalid = Path.GetInvalidFileNameChars();
        var chars = trimmed.Select(c => invalid.Contains(c) || char.IsControl(c) ? '_' : c).ToArray();
        string clean = new string(chars).Trim().TrimEnd('.', ' ');
        if (clean.Length == 0 || clean == "." || clean == "..") return "";
        return clean.Length > 60 ? clean[..60].TrimEnd('.', ' ') : clean;
    }

    public static List<string> List()
    {
        try
        {
            if (!System.IO.Directory.Exists(Directory)) return new List<string>();
            return System.IO.Directory.EnumerateFiles(Directory, "*.json")
                .Select(n => Path.GetFileNameWithoutExtension(n))
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Select(n => n!)
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch { return new List<string>(); }
    }

    public static bool Save(ClickProfile profile, out string message)
    {
        message = string.Empty;
        string safe = SanitizeName(profile.Name);
        if (safe.Length == 0) { message = "Enter a profile name first"; return false; }

        try
        {
            System.IO.Directory.CreateDirectory(Directory);
            profile.Name = profile.Name.Trim();
            File.WriteAllText(PathFor(safe), JsonSerializer.Serialize(profile, Options));
            return true;
        }
        catch (Exception ex)
        {
            message = "Could not save profile: " + ex.Message;
            return false;
        }
    }

    public static ClickProfile? Load(string name, out string message)
    {
        message = string.Empty;
        string safe = SanitizeName(name);
        if (safe.Length == 0) { message = "Select a profile to load"; return null; }

        try
        {
            string path = PathFor(safe);
            if (!File.Exists(path)) { message = "Profile not found"; return null; }

            var profile = JsonSerializer.Deserialize<ClickProfile>(File.ReadAllText(path), Options);
            if (profile is null) { message = "Profile file is empty"; return null; }
            profile.Name = safe;
            return profile;
        }
        catch (Exception ex)
        {
            message = "Could not load profile: " + ex.Message;
            return null;
        }
    }

    public static bool Delete(string name, out string message)
    {
        message = string.Empty;
        string safe = SanitizeName(name);
        if (safe.Length == 0) { message = "Select a profile to delete"; return false; }

        try
        {
            string path = PathFor(safe);
            if (!File.Exists(path)) { message = "Profile not found"; return false; }
            File.Delete(path);
            return true;
        }
        catch (Exception ex)
        {
            message = "Could not delete profile: " + ex.Message;
            return false;
        }
    }

    public static bool Export(ClickProfile profile, string destinationPath, out string message)
    {
        message = string.Empty;
        try
        {
            File.WriteAllText(destinationPath, JsonSerializer.Serialize(profile, Options));
            return true;
        }
        catch (Exception ex)
        {
            message = "Could not export profile: " + ex.Message;
            return false;
        }
    }

    public static ClickProfile? Import(string sourcePath, out string message)
    {
        message = string.Empty;
        try
        {
            if (!File.Exists(sourcePath)) { message = "That profile file does not exist"; return null; }

            var profile = JsonSerializer.Deserialize<ClickProfile>(File.ReadAllText(sourcePath), Options);
            if (profile is null) { message = "That file is not a valid GClient profile"; return null; }

            if (string.IsNullOrWhiteSpace(profile.Name))
                profile.Name = Path.GetFileNameWithoutExtension(sourcePath);
            profile.Name = profile.Name.Trim();
            if (SanitizeName(profile.Name).Length == 0)
            {
                message = "That profile has no usable name";
                return null;
            }
            return profile;
        }
        catch (Exception ex)
        {
            message = "Could not import profile: " + ex.Message;
            return null;
        }
    }

    private static string PathFor(string safe) => Path.Combine(Directory, safe + ".json");
}
