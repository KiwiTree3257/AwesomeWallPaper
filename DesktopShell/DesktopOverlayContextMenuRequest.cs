namespace DesktopShell;

public sealed record DesktopOverlayContextMenuRequest(string? GroupId, int ScreenX, int ScreenY, nint OwnerHwnd = default);
public sealed record DesktopOverlayPointerRequest(int ScreenX, int ScreenY, bool IsRightClick);

public enum DesktopIconArrangeDirection
{
    HorizontalFirst,
    VerticalFirst
}

public enum DesktopIconSortOrder
{
    NameAscending,
    NameDescending
}

public enum DesktopIconSortCriteria
{
    Name,
    Type,
    DateModified,
    Size
}
