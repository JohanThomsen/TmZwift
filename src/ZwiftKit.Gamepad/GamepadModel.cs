namespace ZwiftKit.Gamepad;

/// <summary>Xbox 360 / XInput buttons (values match the XInput wButtons bitmask).</summary>
[Flags]
public enum XButtons : ushort
{
    None = 0,
    DPadUp = 0x0001,
    DPadDown = 0x0002,
    DPadLeft = 0x0004,
    DPadRight = 0x0008,
    Start = 0x0010,
    Back = 0x0020,
    LeftThumb = 0x0040,
    RightThumb = 0x0080,
    LeftShoulder = 0x0100,
    RightShoulder = 0x0200,
    Guide = 0x0400,
    A = 0x1000,
    B = 0x2000,
    X = 0x4000,
    Y = 0x8000,
}

/// <summary>Complete state of a virtual XInput controller.</summary>
public readonly record struct GamepadState(
    XButtons Buttons,
    byte LeftTrigger,
    byte RightTrigger,
    short LeftThumbX,
    short LeftThumbY,
    short RightThumbX,
    short RightThumbY)
{
    public static readonly GamepadState Neutral = default;
}

/// <summary>Where the mapped state goes: a ViGEm virtual controller, a test fake, a log, ...</summary>
public interface IVirtualGamepad : IDisposable
{
    /// <summary>Human-readable status, e.g. "Connected" or why it isn't.</summary>
    string Status { get; }
    bool IsConnected { get; }
    void Submit(GamepadState state);
}

/// <summary>Used when no virtual controller driver is available: the app still shows a preview.</summary>
public sealed class PreviewOnlyGamepad : IVirtualGamepad
{
    public PreviewOnlyGamepad(string status) => Status = status;
    public string Status { get; }
    public bool IsConnected => false;
    public GamepadState Last { get; private set; }
    public void Submit(GamepadState state) => Last = state;
    public void Dispose() { }
}
