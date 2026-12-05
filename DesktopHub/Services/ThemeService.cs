using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using DesktopHub.Models;
using AppearanceThemeMode = DesktopHub.Models.ThemeMode;

namespace DesktopHub.Services;

public static class ThemeService
{
    private static readonly Palette DarkPalette = new(
        "#17191F", "#1D2027", "#252933", "#2D323E", "#394457", "#F1F2F5", "#A1A6B2", "#373C48");

    private static readonly Palette LightPalette = new(
        "#F3F4F7", "#E9EBF0", "#FFFFFF", "#F0F1F5", "#E3E7EF", "#20232A", "#656B77", "#DADDE5");

    public static void Apply(ResourceDictionary resources, AppearanceSettings settings)
    {
        var palette = GetPalette(settings.Theme);
        var baseBackground = ParseColor(palette.Background);
        var surface = ParseColor(settings.SurfaceColor ?? palette.Surface);
        var header = ParseColor(settings.GroupHeaderColor ?? palette.ElevatedSurface);
        var iconBackground = ParseColor(settings.IconBackgroundColor ?? palette.IconBackground);
        var text = ParseColor(settings.TextColor ?? palette.PrimaryText);
        var alpha = (byte)Math.Round(255 * (1 - settings.Transparency / 100));
        var iconBackgroundAlpha = (byte)Math.Round(alpha * (1 - settings.IconBackgroundTransparency / 100));

        SetBrush(resources, "AppBackgroundBrush", baseBackground);
        SetBrush(resources, "SidebarBrush", ParseColor(palette.Sidebar));
        SetBrush(resources, "SurfaceBrush", Color.FromArgb(alpha, surface.R, surface.G, surface.B));
        SetBrush(resources, "ElevatedSurfaceBrush", Color.FromArgb(alpha, header.R, header.G, header.B));
        SetBrush(resources, "GroupPanelBrush", Color.FromArgb(alpha, surface.R, surface.G, surface.B));
        SetBrush(resources, "GroupHeaderBrush", Color.FromArgb(alpha, header.R, header.G, header.B));
        SetBrush(resources, "IconBackgroundBrush", Color.FromArgb(iconBackgroundAlpha, iconBackground.R, iconBackground.G, iconBackground.B));
        SetBrush(resources, "GroupTextBrush", Color.FromArgb(alpha, text.R, text.G, text.B));
        SetBrush(resources, "AccentBrush", ParseColor(settings.AccentColor));
        SetBrush(resources, "PrimaryTextBrush", text);
        SetBrush(resources, "SecondaryTextBrush", ParseColor(palette.SecondaryText));
        SetBrush(resources, "BorderBrush", ParseColor(palette.Border));
        SetBrush(resources, "SuccessBrush", ParseColor("#69C99A"));
        SetBrush(resources, "DisabledBrush", ParseColor(palette.SecondaryText));
        resources["CardCornerRadius"] = new CornerRadius(settings.CornerRadius);
        resources["CardShadow"] = new DropShadowEffect
        {
            BlurRadius = 16,
            ShadowDepth = 2,
            Opacity = settings.UseShadow ? 0.18 : 0,
            Color = Colors.Black
        };
    }

    public static string NormalizeColor(string? value, string fallback)
    {
        return string.IsNullOrWhiteSpace(value) ? fallback : TryParseColor(value, out var color) ? color.ToString() : fallback;
    }

    public static bool IsValidColor(string? value) => TryParseColor(value, out _);

    public static string GetDefaultSurfaceColor(AppearanceThemeMode mode) => GetPalette(mode).Surface;

    public static string GetDefaultGroupHeaderColor(AppearanceThemeMode mode) => GetPalette(mode).ElevatedSurface;

    public static string GetDefaultIconBackgroundColor(AppearanceThemeMode mode) => GetPalette(mode).IconBackground;

    public static string GetDefaultTextColor(AppearanceThemeMode mode) => GetPalette(mode).PrimaryText;

    private static bool IsSystemDark()
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("AppsUseLightTheme") is int lightTheme && lightTheme == 0;
    }

    private static Palette GetPalette(AppearanceThemeMode mode)
    {
        var isDark = mode switch
        {
            AppearanceThemeMode.Light => false,
            AppearanceThemeMode.System => IsSystemDark(),
            _ => true
        };
        return isDark ? DarkPalette : LightPalette;
    }

    private static void SetBrush(ResourceDictionary resources, string key, Color color)
    {
        resources[key] = new SolidColorBrush(color);
    }

    private static Color ParseColor(string value)
    {
        TryParseColor(value, out var color);
        return color;
    }

    private static bool TryParseColor(string? value, out Color color)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(value) &&
                new ColorConverter().ConvertFromString(null, CultureInfo.InvariantCulture, value) is Color parsed)
            {
                color = parsed;
                return true;
            }
        }
        catch (FormatException)
        {
        }

        color = Colors.Transparent;
        return false;
    }

    private sealed record Palette(
        string Background,
        string Sidebar,
        string Surface,
        string ElevatedSurface,
        string IconBackground,
        string PrimaryText,
        string SecondaryText,
        string Border);
}
