using System.Windows;
using System.Windows.Media;
using Budget.Models;
using Microsoft.Win32;

namespace Budget.Look;

/// <summary>
/// The Mac app's palette, type sizes and metrics. Colours are read through
/// here rather than stored, so a screen rebuilt after Windows switches between
/// light and dark comes out in the right ones.
/// </summary>
internal static class Theme
{
    public static bool IsDark { get; private set; } = ReadIsDark();

    private static Color Pick(int light, int dark) => FromRgb(IsDark ? dark : light);
    private static Color FromRgb(int rgb) => Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    public static Color Canvas => Pick(0xFAFAFC, 0x0E0E11);
    public static Color Surface => Pick(0xFFFFFF, 0x1A1A1F);
    public static Color Sunken => Pick(0xF1F1F5, 0x232329);
    public static Color Ink => Pick(0x0A0A0B, 0xF7F7FA);
    public static Color InkMuted => Pick(0x7A7B83, 0x93939E);
    public static Color Line => Pick(0xE8E8EE, 0x2C2C33);
    public static Color Bloom => Pick(0xD8EFF0, 0x16323A);

    public static Color Violet => Pick(0xA837F7, 0xBC8BF6);
    public static Color VioletSoft => Pick(0xC880FC, 0x8F46E5);
    public static Color Cyan => Pick(0x3BCDDF, 0x57E1EA);
    public static Color Mint => Pick(0x099073, 0x48D1B4);
    public static Color Pink => Pick(0xE05885, 0xFF92B6);
    public static Color Amber => Pick(0xE08A15, 0xFFC46B);
    public static Color Alert => Pick(0xE0453F, 0xFF7A70);

    /// <summary>Money in, kept apart from Mint so its meaning does not shift with the palette.</summary>
    public static Color Positive => Pick(0x099073, 0x48D1B4);

    /// <summary>Rotated through for anything that needs a colour but has none of its own.</summary>
    public static Color Carousel(int index) => (Math.Abs(index) % 6) switch
    {
        0 => Violet, 1 => Cyan, 2 => Mint, 3 => Pink, 4 => Amber, _ => VioletSoft
    };

    public static Color Hex(string? hex)
    {
        var digits = hex?.TrimStart('#');
        return digits?.Length == 6 && int.TryParse(digits, System.Globalization.NumberStyles.HexNumber, null, out var rgb)
            ? FromRgb(rgb) : InkMuted;
    }

    public static Color Tint(this Category? category) => category is null ? InkMuted : Hex(category.ColorHex);

    public static Color Fade(this Color color, double opacity) =>
        Color.FromArgb((byte)Math.Round(color.A * Math.Clamp(opacity, 0, 1)), color.R, color.G, color.B);

    private static readonly Dictionary<Color, SolidColorBrush> Brushes = [];

    public static SolidColorBrush Brush(this Color color)
    {
        if (Brushes.TryGetValue(color, out var brush)) return brush;
        brush = new SolidColorBrush(color);
        brush.Freeze();
        return Brushes[color] = brush;
    }

    public static class Radius
    {
        public const double Card = 22, Tile = 18, Row = 14, Pill = 999;
    }

    public static class Space
    {
        public const double Page = 26, Card = 20, Stack = 16;
    }

    /// <summary>Segoe UI Variable came with Windows 11; Windows 10 falls through to Segoe UI.</summary>
    public static readonly FontFamily Text = new("Segoe UI Variable Text, Segoe UI");

    /// <summary>Segoe UI's black weight ships with both, as a family of its own.</summary>
    public static readonly FontFamily Display = new("Segoe UI Black, Segoe UI");

    public static event Action? Changed;

    /// <summary>Follows the app mode picked in Windows Settings.</summary>
    public static void Follow(Application app)
    {
        app.ThemeMode = IsDark ? ThemeMode.Dark : ThemeMode.Light;
        SystemEvents.UserPreferenceChanged += (_, _) => app.Dispatcher.BeginInvoke(() => Set(app, ReadIsDark()));
    }

    public static void Set(Application app, bool dark)
    {
        if (dark == IsDark) return;
        IsDark = dark;
        app.ThemeMode = dark ? ThemeMode.Dark : ThemeMode.Light;
        Changed?.Invoke();
    }

    private static bool ReadIsDark() =>
        Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0;
}
