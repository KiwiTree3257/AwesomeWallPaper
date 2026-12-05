using System.Text.Json;
using System.IO;
using DesktopHub.Models;

namespace DesktopHub.Services;

public sealed class AppearanceSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _settingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AwesomeWallPaper",
        "appearance.json");

    public AppearanceSettings Load()
    {
        if (!File.Exists(_settingsPath))
        {
            return new AppearanceSettings();
        }

        var json = File.ReadAllText(_settingsPath);
        var settings = JsonSerializer.Deserialize<AppearanceSettings>(json) ?? new AppearanceSettings();
        Normalize(settings);
        return settings;
    }

    public void Save(AppearanceSettings settings)
    {
        Normalize(settings);
        var directory = Path.GetDirectoryName(_settingsPath)
            ?? throw new InvalidOperationException("The appearance settings directory could not be resolved.");
        Directory.CreateDirectory(directory);

        var temporaryPath = _settingsPath + ".tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(settings, JsonOptions));
        File.Move(temporaryPath, _settingsPath, true);
    }

    private static void Normalize(AppearanceSettings settings)
    {
        if (!Enum.IsDefined(settings.Theme))
        {
            settings.Theme = ThemeMode.Dark;
        }

        settings.AccentColor = ThemeService.NormalizeColor(settings.AccentColor, "#7898F5");
        settings.SurfaceColor = NormalizeOptionalColor(settings.SurfaceColor);
        settings.GroupHeaderColor = NormalizeOptionalColor(settings.GroupHeaderColor);
        settings.IconBackgroundColor = NormalizeOptionalColor(settings.IconBackgroundColor);
        settings.TextColor = NormalizeOptionalColor(settings.TextColor);
        settings.CornerRadius = Math.Clamp(settings.CornerRadius, 0, 24);
        settings.Transparency = Math.Clamp(settings.Transparency, 0, 80);
        settings.IconBackgroundTransparency = Math.Clamp(settings.IconBackgroundTransparency, 0, 100);
    }

    private static string? NormalizeOptionalColor(string? color)
    {
        return ThemeService.IsValidColor(color) ? ThemeService.NormalizeColor(color, string.Empty) : null;
    }
}
