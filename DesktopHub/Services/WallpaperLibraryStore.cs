using System.Text.Json;
using System.IO;
using DesktopHub.Models;

namespace DesktopHub.Services;

public sealed class WallpaperLibraryStore
{
    private readonly string _path = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AwesomeWallPaper", "wallpapers.json");

    public List<WallpaperItem> Load()
    {
        if (!File.Exists(_path)) return [];
        return JsonSerializer.Deserialize<List<WallpaperItem>>(File.ReadAllText(_path)) ?? [];
    }

    public void Save(IEnumerable<WallpaperItem> items)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        File.WriteAllText(_path, JsonSerializer.Serialize(items, new JsonSerializerOptions { WriteIndented = true }));
    }
}
