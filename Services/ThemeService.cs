using System.Windows;
using System.Windows.Media;

namespace ACL.Services;

public sealed record ThemeSeed(string Id, string Name, string Hex, string Hex2);

/// <summary>
/// Builds a Material 3-like tonal palette from a seed color and pushes it into application resources.
/// The palette is intentionally simpler than HCT but keeps M3 role names and layering.
/// </summary>
public static class ThemeService
{
    private static readonly ThemeSeed[] BuiltInSeeds =
    {
        new("purple", "紫", "#6750A4", "#8B6FD1"),
        new("teal", "青", "#00696D", "#3BA7A9"),
        new("green", "绿", "#3F6B29", "#74A85B"),
        new("orange", "橙", "#8B5000", "#D98A2B"),
        new("pink", "粉", "#984061", "#D97A9D"),
        new("gray", "灰", "#5D5F5F", "#929494"),
    };

    /// <summary>Built-in seeds plus enabled plugin palettes (palettes.json).</summary>
    public static IReadOnlyList<ThemeSeed> Seeds => GetSeeds();

    public static IReadOnlyList<ThemeSeed> GetSeeds()
    {
        var list = BuiltInSeeds.ToList();
        var seen = new HashSet<string>(BuiltInSeeds.Select(s => s.Id), StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var plugin in PluginService.GetInstalled().Where(p => p.Enabled))
            {
                foreach (var palette in PluginService.GetPalettes(plugin))
                {
                    if (!seen.Add(palette.Id)) continue;
                    list.Add(new ThemeSeed(palette.Id, palette.Name, palette.Color, palette.Color));
                }
            }
        }
        catch (Exception ex)
        {
            LogService.Warn("加载插件调色盘失败: " + ex.Message);
        }
        return list;
    }

    public static ThemeSeed GetSeed(string id) =>
        Seeds.FirstOrDefault(s => s.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) ?? Seeds[0];

    public static void Apply(string themeId, bool dark)
    {
        var seed = GetSeed(themeId).Hex;
        var (h, s, _) = RgbToHsl(Parse(seed));
        var palette = Build(h, s, dark);

        var res = Application.Current.Resources;
        foreach (var (key, color) in palette)
        {
            res[key + "Brush"] = Frozen(new SolidColorBrush(color));
            res[key + "Color"] = color;
        }
        res["IsDarkMode"] = dark;

        // A couple of derived brushes used by hover/pressed states.
        res["PrimaryHoverBrush"] = Frozen(new SolidColorBrush(Blend(palette["Primary"], Colors.White, dark ? 0.15 : 0.10)));
        res["PrimaryPressedBrush"] = Frozen(new SolidColorBrush(Blend(palette["Primary"], Colors.Black, 0.12)));
        res["SurfaceHoverBrush"] = Frozen(new SolidColorBrush(Blend(palette["SurfaceContainerHigh"], palette["Primary"], 0.05)));
        res["ScrimBrush"] = Frozen(new SolidColorBrush(Color.FromArgb(120, 0, 0, 0)));
    }

    private static Dictionary<string, Color> Build(double h, double s, bool dark)
    {
        s = Math.Clamp(s, 0.18, 0.85);
        Color C(double hue, double sat, double light) => HslToColor(hue, Math.Clamp(sat, 0, 1), Math.Clamp(light, 0, 1));

        if (!dark)
        {
            return new()
            {
                ["Primary"] = C(h, s, 0.38),
                ["OnPrimary"] = C(h, 0.15, 0.99),
                ["PrimaryContainer"] = C(h, s * 0.55, 0.90),
                ["OnPrimaryContainer"] = C(h, s, 0.18),
                ["Secondary"] = C(h + 0.08, s * 0.35, 0.40),
                ["OnSecondary"] = C(h, 0.10, 0.99),
                ["SecondaryContainer"] = C(h + 0.08, s * 0.28, 0.91),
                ["OnSecondaryContainer"] = C(h + 0.08, s * 0.45, 0.19),
                ["Tertiary"] = C(h + 0.50, s * 0.55, 0.40),
                ["OnTertiary"] = C(h, 0.10, 0.99),
                ["TertiaryContainer"] = C(h + 0.50, s * 0.40, 0.91),
                ["OnTertiaryContainer"] = C(h + 0.50, s * 0.55, 0.19),
                ["Error"] = Color.FromRgb(0xB3, 0x26, 0x1E),
                ["OnError"] = Colors.White,
                ["ErrorContainer"] = Color.FromRgb(0xF9, 0xDE, 0xDC),
                ["OnErrorContainer"] = Color.FromRgb(0x41, 0x0E, 0x0B),
                ["Surface"] = C(h, 0.10, 0.982),
                ["OnSurface"] = C(h, 0.14, 0.10),
                ["SurfaceVariant"] = C(h, 0.12, 0.91),
                ["OnSurfaceVariant"] = C(h, 0.10, 0.31),
                ["SurfaceContainerLowest"] = C(h, 0.06, 1.0),
                ["SurfaceContainerLow"] = C(h, 0.09, 0.962),
                ["SurfaceContainer"] = C(h, 0.10, 0.94),
                ["SurfaceContainerHigh"] = C(h, 0.11, 0.915),
                ["SurfaceContainerHighest"] = C(h, 0.12, 0.89),
                ["Outline"] = C(h, 0.08, 0.50),
                ["OutlineVariant"] = C(h, 0.10, 0.81),
                ["InverseSurface"] = C(h, 0.12, 0.18),
                ["InverseOnSurface"] = C(h, 0.10, 0.94),
                ["Scrim"] = Colors.Black,
                ["Success"] = Color.FromRgb(0x2E, 0x7D, 0x32),
                ["Warning"] = Color.FromRgb(0x9A, 0x6A, 0x00),
            };
        }

        return new()
        {
            ["Primary"] = C(h, s * 0.72, 0.80),
            ["OnPrimary"] = C(h, s, 0.20),
            ["PrimaryContainer"] = C(h, s * 0.80, 0.30),
            ["OnPrimaryContainer"] = C(h, s * 0.55, 0.92),
            ["Secondary"] = C(h + 0.08, s * 0.38, 0.80),
            ["OnSecondary"] = C(h + 0.08, s * 0.40, 0.20),
            ["SecondaryContainer"] = C(h + 0.08, s * 0.42, 0.30),
            ["OnSecondaryContainer"] = C(h + 0.08, s * 0.35, 0.91),
            ["Tertiary"] = C(h + 0.50, s * 0.50, 0.82),
            ["OnTertiary"] = C(h + 0.50, s * 0.45, 0.20),
            ["TertiaryContainer"] = C(h + 0.50, s * 0.45, 0.31),
            ["OnTertiaryContainer"] = C(h + 0.50, s * 0.40, 0.92),
            ["Error"] = Color.FromRgb(0xF2, 0xB8, 0xB4),
            ["OnError"] = Color.FromRgb(0x60, 0x14, 0x10),
            ["ErrorContainer"] = Color.FromRgb(0x8C, 0x1D, 0x18),
            ["OnErrorContainer"] = Color.FromRgb(0xF9, 0xDE, 0xDC),
            ["Surface"] = C(h, 0.16, 0.062),
            ["OnSurface"] = C(h, 0.10, 0.92),
            ["SurfaceVariant"] = C(h, 0.13, 0.30),
            ["OnSurfaceVariant"] = C(h, 0.10, 0.78),
            ["SurfaceContainerLowest"] = C(h, 0.14, 0.04),
            ["SurfaceContainerLow"] = C(h, 0.15, 0.085),
            ["SurfaceContainer"] = C(h, 0.15, 0.11),
            ["SurfaceContainerHigh"] = C(h, 0.15, 0.14),
            ["SurfaceContainerHighest"] = C(h, 0.14, 0.17),
            ["Outline"] = C(h, 0.10, 0.55),
            ["OutlineVariant"] = C(h, 0.12, 0.29),
            ["InverseSurface"] = C(h, 0.10, 0.90),
            ["InverseOnSurface"] = C(h, 0.14, 0.16),
            ["Scrim"] = Colors.Black,
            ["Success"] = Color.FromRgb(0x7B, 0xD3, 0x88),
            ["Warning"] = Color.FromRgb(0xE8, 0xC0, 0x6A),
        };
    }

    private static Color Parse(string hex)
    {
        var c = (Color)ColorConverter.ConvertFromString(hex);
        return c;
    }

    private static SolidColorBrush Frozen(SolidColorBrush b)
    {
        b.Freeze();
        return b;
    }

    public static Color Blend(Color a, Color b, double t)
    {
        return Color.FromArgb(
            (byte)(a.A + (b.A - a.A) * t),
            (byte)(a.R + (b.R - a.R) * t),
            (byte)(a.G + (b.G - a.G) * t),
            (byte)(a.B + (b.B - a.B) * t));
    }

    private static (double H, double S, double L) RgbToHsl(Color c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
        double h = 0, s, l = (max + min) / 2;
        if (Math.Abs(max - min) < 1e-6) { s = 0; }
        else
        {
            double d = max - min;
            s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
            if (max == r) h = (g - b) / d + (g < b ? 6 : 0);
            else if (max == g) h = (b - r) / d + 2;
            else h = (r - g) / d + 4;
            h /= 6;
        }
        return (h, s, l);
    }

    private static Color HslToColor(double h, double s, double l)
    {
        h = ((h % 1) + 1) % 1;
        if (s <= 0)
        {
            var v = (byte)Math.Round(l * 255);
            return Color.FromRgb(v, v, v);
        }
        double q = l < 0.5 ? l * (1 + s) : l + s - l * s;
        double p = 2 * l - q;
        double H(double t)
        {
            if (t < 0) t += 1;
            if (t > 1) t -= 1;
            if (t < 1.0 / 6) return p + (q - p) * 6 * t;
            if (t < 0.5) return q;
            if (t < 2.0 / 3) return p + (q - p) * (2.0 / 3 - t) * 6;
            return p;
        }
        return Color.FromRgb(
            (byte)Math.Round(H(h + 1.0 / 3) * 255),
            (byte)Math.Round(H(h) * 255),
            (byte)Math.Round(H(h - 1.0 / 3) * 255));
    }
}
