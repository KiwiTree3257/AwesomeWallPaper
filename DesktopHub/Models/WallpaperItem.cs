namespace DesktopHub.Models;

public enum WallpaperKind
{
    Image,
    Slideshow,
    Video,
    Unity
}

public sealed class WallpaperItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public WallpaperKind Kind { get; set; }
    public List<string> Sources { get; set; } = [];
    public int IntervalMinutes { get; set; } = 5;
    [System.Text.Json.Serialization.JsonIgnore]
    public string KindLabel => Kind switch
    {
        WallpaperKind.Image => "이미지",
        WallpaperKind.Slideshow => "이미지 슬라이드쇼",
        WallpaperKind.Video => "동영상",
        WallpaperKind.Unity => "Unity 플레이어",
        _ => Kind.ToString()
    };
}
