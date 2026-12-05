using DesktopHub.Models;

namespace DesktopHub.Services;

public static class DesktopGroupLayoutService
{
    private const int PanelWidth = 300;
    private const int PanelHeight = 260;
    private const int Margin = 24;
    private const int Gap = 16;

    public static bool AssignMissingPositions(IReadOnlyCollection<DesktopGroup> groups, int desktopWidth, int desktopHeight)
    {
        var changed = false;
        foreach (var group in groups.Where(group => !group.PositionX.HasValue && !group.PositionY.HasValue))
        {
            var position = GetNextPosition(groups, desktopWidth, desktopHeight);
            group.PositionX = position.X;
            group.PositionY = position.Y;
            changed = true;
        }

        return changed;
    }

    public static (int X, int Y) GetNextPosition(IReadOnlyCollection<DesktopGroup> groups, int desktopWidth, int desktopHeight)
    {
        var columns = Math.Max(1, (desktopWidth - Margin * 2 + Gap) / (PanelWidth + Gap));
        var rows = Math.Max(1, (desktopHeight - Margin * 2 + Gap) / (PanelHeight + Gap));
        for (var index = 0; index < columns * rows; index++)
        {
            var column = index % columns;
            var row = index / columns;
            var position = (
                X: Math.Clamp(desktopWidth - Margin - PanelWidth - column * (PanelWidth + Gap), 0, Math.Max(0, desktopWidth - PanelWidth)),
                Y: Math.Clamp(Margin + row * (PanelHeight + Gap), 0, Math.Max(0, desktopHeight - PanelHeight)));
            var overlaps = groups.Any(group =>
                group.PositionX is int x && group.PositionY is int y
                && position.X < x + PanelWidth && position.X + PanelWidth > x
                && position.Y < y + PanelHeight && position.Y + PanelHeight > y);
            if (!overlaps) return position;
        }

        var overflow = groups.Count;
        return (
            Math.Clamp(desktopWidth - Margin - PanelWidth - (overflow % columns) * (PanelWidth + Gap), 0, Math.Max(0, desktopWidth - PanelWidth)),
            Math.Clamp(Margin + (overflow / columns) * (PanelHeight + Gap), 0, Math.Max(0, desktopHeight - PanelHeight)));
    }
}
