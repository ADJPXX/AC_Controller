namespace AC_Controller.Models;

public sealed record Config
{
    public string? DeviceMac { get; init; }
    public string? LastKnownIp { get; init; }
    public bool StartWithWindows { get; init; }
    public bool DarkMode { get; init; } = true;
}
