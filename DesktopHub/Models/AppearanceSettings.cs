namespace DesktopHub.Models;

public enum ThemeMode
{
    Dark,
    Light,
    System
}

public sealed class AppearanceSettings
{
    public ThemeMode Theme { get; set; } = ThemeMode.Dark;
    public string AccentColor { get; set; } = "#7898F5";
    public string? SurfaceColor { get; set; }
    public string? GroupHeaderColor { get; set; }
    public string? IconBackgroundColor { get; set; }
    public string? TextColor { get; set; }
    public double CornerRadius { get; set; } = 12;
    public double Transparency { get; set; }
    public double IconBackgroundTransparency { get; set; }
    public bool UseShadow { get; set; } = true;
    public bool UseAnimations { get; set; } = true;
}
