namespace MultiPointAutoClicker;

public enum AutomationActionType
{
    Delay,
    MouseClick,
    KeyPress
}

/// <summary>
/// Serializable action format shared by recorder captures and scenario playback.
/// DurationMs means wait time for Delay and hold time for MouseClick.
/// VirtualKey uses the Windows virtual-key code.
/// </summary>
public sealed record AutomationAction
{
    public AutomationActionType Type { get; init; }
    public int X { get; init; }
    public int Y { get; init; }
    public int DurationMs { get; init; }
    public ushort VirtualKey { get; init; }
}
