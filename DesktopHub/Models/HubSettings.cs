namespace DesktopHub.Models;

public sealed class HubSettings
{
    public bool StartWithWindows { get; set; }
    public bool ResumeDesktopOverlayOnLogin { get; set; }
    public int StartupRestoreDelaySeconds { get; set; } = 100;
    public Guid? ActiveWallpaperId { get; set; }
    public bool UnityInputForwarding { get; set; }
    public bool UnityStateForwarding { get; set; }
    public bool UnityAudioForwarding { get; set; }
}
