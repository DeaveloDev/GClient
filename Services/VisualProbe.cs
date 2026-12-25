using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using GClient.Interop;

namespace GClient.Services;

/// <summary>Settings for the "only click while this is on screen" condition.</summary>
public sealed class VisualCondition
{
    /// <summary>Off | Pixel | Image.</summary>
    public string Mode { get; set; } = "Off";

    /// <summary>Pixel mode: screen coordinate to read.</summary>
    public int X { get; set; }
    public int Y { get; set; }

    /// <summary>Pixel mode: #RRGGBB reference colour.</summary>
    public string ColorHex { get; set; } = "#FFFFFF";
    public int TolerancePct { get; set; } = 10;

    /// <summary>Image mode: template bitmap (PNG/BMP) and region of the screen to scan.</summary>
    public string ImagePath { get; set; } = "";
    public int RegionX { get; set; }
    public int RegionY { get; set; }
    public int RegionW { get; set; } = 800;
    public int RegionH { get; set; } = 600;

    /// <summary>How long to wait between failed checks.</summary>
    public int ScanMs { get; set; } = 250;
}

/// <summary>
/// Lightweight colour / template probe used by the click loop. Pixel mode reads a
/// single screen pixel with GDI; Image mode copies the search region to a 32bpp
/// buffer and runs a sampled template match, so no third-party vision library is
/// needed. Invalid files or colours simply never match.
/// </summary>
public sealed class VisualProbe
{
    private readonly VisualCondition _condition;
    private readonly Func<int, int, (bool ok, byte r, byte g, byte b)>? _pixelReader;
    private readonly Func<int, int, int, int, byte[]?>? _regionReader;

    private byte[]? _template;
    private int _templateW, _templateH;

    public VisualProbe(
        VisualCondition condition,
        Func<int, int, (bool ok, byte r, byte g, byte b)>? pixelReader = null,
        Func<int, int, int, int, byte[]?>? regionReader = null)
    {
        _condition = condition;
        _pixelReader = pixelReader;
        _regionReader = regionReader;

        if (string.Equals(condition.Mode, "Image", StringComparison.OrdinalIgnoreCase))
            LoadTemplate(condition.ImagePath);
    }

    public bool IsReady => !string.Equals(_condition.Mode, "Image", StringComparison.OrdinalIgnoreCase) || _template is not null;

    public bool Check()
    {
        if (string.Equals(_condition.Mode, "Off", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(_condition.Mode))
            return true;

        if (string.Equals(_condition.Mode, "Pixel", StringComparison.OrdinalIgnoreCase))
            return CheckPixel();

        if (string.Equals(_condition.Mode, "Image", StringComparison.OrdinalIgnoreCase))
            return CheckImage();

        return false;
    }

    private bool CheckPixel()
    {
        if (!TryParseColor(_condition.ColorHex, out byte tr, out byte tg, out byte tb)) return false;

        (bool ok, byte r, byte g, byte b) sample;
        if (_pixelReader is not null) sample = _pixelReader(_condition.X, _condition.Y);
        else if (Native.GetScreenPixel(_condition.X, _condition.Y, out byte r, out byte g, out byte b))
            sample = (true, r, g, b);
        else sample = (false, 0, 0, 0);

        return sample.ok && ColorsMatch(sample.r, sample.g, sample.b, tr, tg, tb, _condition.TolerancePct);
    }

    private bool CheckImage()
    {
        if (_template is null) return false;

        int w = Math.Clamp(_condition.RegionW, 1, 4096);
        int h = Math.Clamp(_condition.RegionH, 1, 4096);
        if (w < _templateW || h < _templateH) return false;

        byte[]? screen = _regionReader is not null
            ? _regionReader(_condition.RegionX, _condition.RegionY, w, h)
            : CaptureRegion(_condition.RegionX, _condition.RegionY, w, h);

        return screen is not null &&
               TemplateMatches(screen, w, h, _template, _templateW, _templateH, _condition.TolerancePct);
    }

    private void LoadTemplate(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;

            using var source = new Bitmap(path);
            // Normalise any PNG/BMP pixel format to 32bpp BGRA before reading.
            using var normalized = source.Clone(new Rectangle(0, 0, source.Width, source.Height), PixelFormat.Format32bppArgb)
                as Bitmap;
            if (normalized is null) return;

            int w = Math.Min(normalized.Width, 256);
            int h = Math.Min(normalized.Height, 256);
            if (w <= 0 || h <= 0) return;

            var rect = new Rectangle(0, 0, w, h);
            BitmapData data = normalized.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                byte[] bytes = new byte[w * h * 4];
                int stride = Math.Abs(data.Stride);
                for (int y = 0; y < h; y++)
                    Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), bytes, y * w * 4, w * 4);

                _template = bytes;
                _templateW = w;
                _templateH = h;
            }
            finally { normalized.UnlockBits(data); }
        }
        catch { _template = null; }
    }

    private static byte[]? CaptureRegion(int x, int y, int w, int h)
    {
        try
        {
            using var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
                g.CopyFromScreen(x, y, 0, 0, new Size(w, h), CopyPixelOperation.SourceCopy);

            var rect = new Rectangle(0, 0, w, h);
            BitmapData data = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                byte[] bytes = new byte[w * h * 4];
                for (int row = 0; row < h; row++)
                    Marshal.Copy(IntPtr.Add(data.Scan0, row * data.Stride), bytes, row * w * 4, w * 4);
                return bytes;
            }
            finally { bmp.UnlockBits(data); }
        }
        catch { return null; }
    }

    /// <summary>Parses #RGB / #RRGGBB (with or without the hash).</summary>
    public static bool TryParseColor(string? text, out byte r, out byte g, out byte b)
    {
        r = g = b = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;

        string hex = text.Trim().TrimStart('#');
        if (hex.Length == 3)
            hex = string.Concat(hex[0], hex[0], hex[1], hex[1], hex[2], hex[2]);
        if (hex.Length != 6) return false;

        if (!int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int value)) return false;
        r = (byte)((value >> 16) & 0xFF);
        g = (byte)((value >> 8) & 0xFF);
        b = (byte)(value & 0xFF);
        return true;
    }

    public static bool ColorsMatch(byte r1, byte g1, byte b1, byte r2, byte g2, byte b2, int tolerancePct)
    {
        int tol = (int)Math.Round(Math.Clamp(tolerancePct, 0, 100) * 255.0 / 100.0);
        return Math.Abs(r1 - r2) <= tol && Math.Abs(g1 - g2) <= tol && Math.Abs(b1 - b2) <= tol;
    }

    /// <summary>
    /// Finds a BGRA template inside a BGRA screen buffer. Sampling every other
    /// pixel/row keeps the scan light enough for a 250 ms polling loop while still
    /// distinguishing icons and UI states reliably.
    /// </summary>
    public static bool TemplateMatches(byte[] screen, int sw, int sh, byte[] template, int tw, int th, int tolerancePct)
    {
        if (sw < tw || sh < th || tw <= 0 || th <= 0) return false;
        if (screen.Length < sw * sh * 4 || template.Length < tw * th * 4) return false;

        int tol = (int)Math.Round(Math.Clamp(tolerancePct, 0, 100) * 255.0 / 100.0);
        int step = sw * sh >= 250_000 ? 2 : 1;
        int sampleStep = tw >= 12 && th >= 12 ? 2 : 1;

        for (int y = 0; y <= sh - th; y += step)
        {
            for (int x = 0; x <= sw - tw; x += step)
            {
                int sIndex = (y * sw + x) * 4;
                if (Math.Abs(screen[sIndex] - template[0]) > tol ||
                    Math.Abs(screen[sIndex + 1] - template[1]) > tol ||
                    Math.Abs(screen[sIndex + 2] - template[2]) > tol)
                    continue;

                bool match = true;
                for (int ty = sampleStep; ty < th && match; ty += sampleStep)
                {
                    int tRow = ty * tw * 4;
                    int sRow = ((y + ty) * sw + x) * 4;
                    for (int tx = sampleStep; tx < tw; tx += sampleStep)
                    {
                        int ti = tRow + tx * 4;
                        int si = sRow + tx * 4;
                        if (Math.Abs(screen[si] - template[ti]) > tol ||
                            Math.Abs(screen[si + 1] - template[ti + 1]) > tol ||
                            Math.Abs(screen[si + 2] - template[ti + 2]) > tol)
                        {
                            match = false;
                            break;
                        }
                    }
                }

                if (match) return true;
            }
        }

        return false;
    }
}
