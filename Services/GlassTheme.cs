using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace GClient.Services;

/// <summary>
/// Runtime glass palette. Every accent colour and the shell tint in
/// <c>Theme/Glass.xaml</c> is looked up with DynamicResource, so replacing these
/// entries re-colours the whole app instantly without a restart or a reload.
/// </summary>
public static class GlassTheme
{
    public sealed record Preset(string Key, string Name, Color Tint, Color A, Color Mid, Color B);

    /// <summary>Tint RGB is the smoked glass colour; A / B drive every accent.</summary>
    public static IReadOnlyList<Preset> Presets { get; } = new[]
    {
        new Preset("Frost",    "Frost",    Hex("#0E1218"), Hex("#6FE3FF"), Hex("#8FBEFF"), Hex("#9D8CFF")),
        new Preset("Ocean",    "Ocean",    Hex("#0A1724"), Hex("#4FD1FF"), Hex("#4FA9FF"), Hex("#5C7CFF")),
        new Preset("Mint",     "Mint",     Hex("#0A1A17"), Hex("#5AF0C0"), Hex("#63E8D8"), Hex("#45D6FF")),
        new Preset("Ember",    "Ember",    Hex("#1A0F0B"), Hex("#FFB35C"), Hex("#FF9A6B"), Hex("#FF6F91")),
        new Preset("Rose",     "Rose",     Hex("#1A0C15"), Hex("#FF8FC7"), Hex("#FF9FB6"), Hex("#C08CFF")),
        new Preset("Graphite", "Graphite", Hex("#12141A"), Hex("#D7E2F2"), Hex("#AFBED4"), Hex("#8C9CB4"))
    };

    public const string DefaultKey = "Frost";
    public const int DefaultTintStrength = 56;
    public const int MinTintStrength = 30;
    public const int MaxTintStrength = 96;

    public static Preset Find(string? key) =>
        Presets.FirstOrDefault(p => string.Equals(p.Key, key, StringComparison.OrdinalIgnoreCase))
        ?? Presets[0];

    /// <summary>
    /// Applies a preset plus how strongly the shell is smoked (percent). A higher
    /// value hides more of the desktop behind the window; a lower one lets more
    /// through at the cost of contrast.
    /// </summary>
    public static void Apply(string? key, int tintStrength)
    {
        var app = Application.Current;
        if (app is null) return;

        var p = Find(key);
        int strength = Math.Clamp(tintStrength, MinTintStrength, MaxTintStrength);
        byte alpha = (byte)Math.Round(strength / 100.0 * 255);

        var res = app.Resources;
        res["Accent.ColorA"] = p.A;
        res["Accent.ColorMid"] = p.Mid;
        res["Accent.ColorB"] = p.B;
        res["Accent.ColorSoftA"] = WithAlpha(p.A, 0xC0);
        res["Accent.ColorSoftB"] = WithAlpha(p.B, 0xB0);
        res["Accent.BrushA"] = Frozen(new SolidColorBrush(p.A));
        res["Accent.BrushB"] = Frozen(new SolidColorBrush(p.B));
        res["Accent.SelectionBrush"] = Frozen(new SolidColorBrush(WithAlpha(p.A, 0x80)));
        res["Accent.FocusBrush"] = Frozen(new SolidColorBrush(WithAlpha(p.A, 0x99)));
        res["Glass.Tint"] = Frozen(new SolidColorBrush(Color.FromArgb(alpha, p.Tint.R, p.Tint.G, p.Tint.B)));

        // Surfaces follow the preset: a card is a lifted, faintly accent-tinged
        // version of the tint, so Ember gets warm charcoal cards and Mint gets
        // green-grey ones instead of one fixed navy that only suited Frost.
        res["Brush.CardBg"] = Frozen(new SolidColorBrush(Surface(p.Tint, p.A, 1.55, 0xE4, 0.06)));
        res["Brush.CardBgHi"] = Frozen(new SolidColorBrush(Surface(p.Tint, p.A, 1.90, 0xF2, 0.08)));
        res["Brush.CardDeep"] = Frozen(new SolidColorBrush(Surface(p.Tint, p.A, 1.75, 0xF7, 0.06)));

        // The selected segment of an ms/sec style switch.
        res["Accent.SegmentFill"] = Frozen(new SolidColorBrush(WithAlpha(p.A, 0x3C)));
        res["Accent.SegmentEdge"] = Frozen(new SolidColorBrush(WithAlpha(p.A, 0x66)));

        // Tab bar: the selected pill is a piece of accent-tinted glass and the
        // hover wash is the same accent at a much lower alpha.
        res["Accent.NavPill"] = Gradient(WithAlpha(p.A, 0x4A), WithAlpha(p.Mid, 0x30), WithAlpha(p.B, 0x24));
        res["Accent.NavEdge"] = Frozen(new SolidColorBrush(WithAlpha(p.A, 0x7A)));
        res["Accent.NavHover"] = Frozen(new SolidColorBrush(WithAlpha(p.A, 0x16)));

        // Gradients cannot follow a DynamicResource stop once a template has
        // cached the brush, so the brushes themselves are swapped instead and
        // every consumer resolves them with DynamicResource.
        res["AccentGrad"] = Gradient(p.A, p.Mid, p.B);
        res["AccentSoftGrad"] = Gradient(WithAlpha(p.A, 0xC0), WithAlpha(p.B, 0xB0));
    }

    /// <summary>Repaints the drop-shadow glows tagged "accentGlow" in the visual tree.</summary>
    public static void RefreshGlows(DependencyObject root, Color accent)
    {
        if (root is null) return;

        int count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);

            if (child is FrameworkElement fe && fe.Tag is string tag
                && tag.StartsWith("accentGlow", StringComparison.Ordinal)
                && fe.Effect is DropShadowEffect glow)
            {
                bool soft = tag == "accentGlowSoft";
                glow.Color = soft ? WithAlpha(accent, 0xC0) : accent;
            }

            RefreshGlows(child, accent);
        }
    }

    private static LinearGradientBrush Gradient(Color a, Color b) => Gradient(a, b, b);

    private static LinearGradientBrush Gradient(Color a, Color mid, Color b)
    {
        var brush = new LinearGradientBrush(a, b, new Point(0, 0), new Point(1, 1));
        brush.GradientStops.Insert(1, new GradientStop(mid, 0.55));
        brush.Freeze();
        return brush;
    }

    private static SolidColorBrush Frozen(SolidColorBrush brush)
    {
        brush.Freeze();
        return brush;
    }

    private static Color WithAlpha(Color c, byte alpha) => Color.FromArgb(alpha, c.R, c.G, c.B);

    /// <summary>
    /// Builds an opaque-ish surface colour in the preset's hue. The tint is very
    /// dark (it is meant to sit over the desktop), so it is lifted and mixed with
    /// a little of the accent before the alpha is applied.
    /// </summary>
    private static Color Surface(Color tint, Color accent, double lift, byte alpha, double accentMix)
    {
        byte Lifted(byte v) => (byte)Math.Clamp(v * lift + 10, 0, 255);
        byte Mixed(byte a, byte b) => (byte)Math.Round(a * (1 - accentMix) + b * accentMix);

        byte r = Lifted(tint.R), g = Lifted(tint.G), b = Lifted(tint.B);
        return Color.FromArgb(alpha, Mixed(r, accent.R), Mixed(g, accent.G), Mixed(b, accent.B));
    }

    private static Color Hex(string hex) => (Color)ColorConverter.ConvertFromString(hex);
}
