using Microsoft.Win32;

namespace MeshPilot;

/// <summary>Windows 11-style palette that follows the system light/dark setting and accent colour.</summary>
public sealed record Theme(bool Dark, Color Bg, Color Card, Color CardHover, Color Border, Color BorderHover, Color Subtle, Color Text, Color SubText,
                           Color Accent, Color AccentHover, Color OnAccent, Color Track)
{
    public static Theme Current { get; private set; } = Detect();
    public static void Refresh(bool? forceDark = null) => Current = Detect(forceDark);

    public static string TextFont { get; } = FontExists("Segoe UI Variable Text") ? "Segoe UI Variable Text" : "Segoe UI";
    public static string DisplayFont { get; } = FontExists("Segoe UI Variable Display") ? "Segoe UI Variable Display" : "Segoe UI";
    public static string GlyphFont { get; } = FontExists("Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";

    static Theme Detect(bool? forceDark = null)
    {
        bool dark = forceDark ?? IsSystemDark();
        var accent = SystemAccent() ?? Color.FromArgb(0, 103, 192);
        if (dark)
        {
            var a = Mix(accent, Color.White, 0.45);          // Win11 uses a lighter accent on dark surfaces
            return new Theme(true,
                Bg: Color.FromArgb(32, 32, 32), Card: Color.FromArgb(43, 43, 43), CardHover: Color.FromArgb(50, 50, 50),
                Border: Color.FromArgb(58, 58, 58), BorderHover: Color.FromArgb(78, 78, 78), Subtle: Color.FromArgb(55, 55, 55), Text: Color.FromArgb(255, 255, 255), SubText: Color.FromArgb(160, 160, 160),
                Accent: a, AccentHover: Mix(a, Color.White, 0.12), OnAccent: Color.FromArgb(0, 0, 0), Track: Color.FromArgb(120, 120, 120));
        }
        return new Theme(false,
            Bg: Color.FromArgb(243, 243, 243), Card: Color.FromArgb(251, 251, 251), CardHover: Color.FromArgb(255, 255, 255),
            Border: Color.FromArgb(229, 229, 229), BorderHover: Color.FromArgb(206, 206, 206), Subtle: Color.FromArgb(232, 232, 232), Text: Color.FromArgb(27, 27, 27), SubText: Color.FromArgb(96, 96, 96),
            Accent: accent, AccentHover: Mix(accent, Color.Black, 0.1), OnAccent: Color.White, Track: Color.FromArgb(134, 134, 134));
    }

    static bool IsSystemDark()
    {
        using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return k?.GetValue("SystemUsesLightTheme") is int v && v == 0;
    }

    static Color? SystemAccent()
    {
        using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM");
        if (k?.GetValue("AccentColor") is not int abgr) return null;
        return Color.FromArgb(abgr & 0xFF, (abgr >> 8) & 0xFF, (abgr >> 16) & 0xFF);
    }

    public static Color Mix(Color a, Color b, double t) =>
        Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));

    static bool FontExists(string name)
    {
        using var f = new Font(name, 10);
        return string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>Segoe Fluent Icons / MDL2 code points used in the UI.</summary>
public static class Glyph
{
    public const string Refresh = "", Pin = "", PinFilled = "", Unpin = "", Edit = "", Speed = "",
                        Cancel = "", Doc = "", Settings = "", Power = "", Wifi = "";
}
