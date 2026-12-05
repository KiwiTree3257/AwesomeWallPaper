namespace DesktopShell;

public enum DesktopPointerInputKind : byte
{
    Move = 0,
    ButtonDown = 1,
    ButtonUp = 2,
    Wheel = 3,
    Cancel = 4,
    Leave = 5
}

public enum DesktopPointerButton : byte
{
    None = 0,
    Left = 1,
    Right = 2,
    Middle = 3
}

/// <summary>Physical-screen mouse snapshot received by the Hub's desktop input HWND.</summary>
public readonly record struct DesktopPointerInputEvent(
    DesktopPointerInputKind Kind,
    DesktopPointerButton Button,
    int ScreenX,
    int ScreenY,
    byte Buttons,
    int WheelX,
    int WheelY,
    long Timestamp);
