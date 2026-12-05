using System.ComponentModel;
using DesktopShell;

namespace DesktopHub.Models;

public sealed class DesktopGroupState
{
    public int SchemaVersion { get; set; } = 2;
    public List<DesktopGroup> Groups { get; set; } = [];
    public Dictionary<string, DesktopGroupItemPosition> DesktopItemPositions { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public bool SnapToGrid { get; set; }
    public int GridSpacing { get; set; } = 88;
    public int IconSize { get; set; } = 48;
    public DesktopIconArrangeDirection ArrangeDirection { get; set; } = DesktopIconArrangeDirection.HorizontalFirst;
    public DesktopIconSortOrder SortOrder { get; set; } = DesktopIconSortOrder.NameAscending;
    public DesktopIconSortCriteria SortCriteria { get; set; } = DesktopIconSortCriteria.Name;
}

public sealed class DesktopGroup : INotifyPropertyChanged
{
    public string Id { get; set; } = string.Empty;
    private string _name = string.Empty;
    public string Name
    {
        get => _name;
        set
        {
            if (_name == value) return;
            _name = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Name)));
        }
    }
    public List<string> ItemPaths { get; set; } = [];
    public Dictionary<string, DesktopGroupItemPosition> ItemPositions { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public int? PositionX { get; set; }
    public int? PositionY { get; set; }
    public int? Width { get; set; }
    public int? Height { get; set; }
    public int ItemCount => ItemPaths.Count;

    public event PropertyChangedEventHandler? PropertyChanged;

    internal void NotifyItemsChanged() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ItemCount)));
}

public sealed record DesktopGroupItemPosition(int X, int Y);
