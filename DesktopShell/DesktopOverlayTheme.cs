namespace DesktopShell;

public sealed record DesktopOverlayTheme(
    int SurfaceColor,
    int ElevatedSurfaceColor,
    int IconBackgroundColor,
    int AccentColor,
    int TextColor,
    byte Opacity,
    byte IconBackgroundOpacity,
    bool UseShadow,
    int CornerRadius);
