namespace DesktopShell;

public sealed class DesktopOverlayGroup(
    string id,
    string name,
    IEnumerable<string> itemPaths,
    int? x,
    int? y,
    IReadOnlyDictionary<string, DesktopOverlayItemPosition>? itemPositions = null,
    int? width = null,
    int? height = null)
{
    public string Id { get; } = id;
    public string Name { get; set; } = name;
    public IReadOnlyList<string> ItemPaths { get; } = itemPaths.ToArray();
    public int? X { get; set; } = x;
    public int? Y { get; set; } = y;
    public int? Width { get; set; } = width;
    public int? Height { get; set; } = height;
    public Dictionary<string, DesktopOverlayItemPosition> ItemPositions { get; } =
        itemPositions?.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase)
        ?? new(StringComparer.OrdinalIgnoreCase);
}

public sealed record DesktopOverlayItemPosition(int X, int Y);

public sealed record DesktopOverlayItemChange(string ItemPath, string? GroupId, int? X, int? Y);
