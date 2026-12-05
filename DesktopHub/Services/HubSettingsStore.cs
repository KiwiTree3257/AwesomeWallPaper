using System.IO;
using System.Text.Json;
using DesktopHub.Models;

namespace DesktopHub.Services;

public sealed class HubSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _settingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AwesomeWallPaper", "hub-settings.json");

    public HubSettings Load()
    {
        if (!File.Exists(_settingsPath)) return new HubSettings();
        return JsonSerializer.Deserialize<HubSettings>(File.ReadAllText(_settingsPath)) ?? new HubSettings();
    }

    public void Save(HubSettings settings)
    {
        var directory = Path.GetDirectoryName(_settingsPath)
            ?? throw new InvalidOperationException("The Hub settings directory could not be resolved.");
        Directory.CreateDirectory(directory);
        var temporaryPath = _settingsPath + ".tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(settings, JsonOptions));
        File.Move(temporaryPath, _settingsPath, true);
    }
}
