namespace TwdHotseat.Core.Models;

/// <summary>
/// Standard XInput digital button bitflags matching Microsoft's XINPUT_GAMEPAD_BUTTONS.
/// </summary>
[Flags]
public enum GamepadButtons : ushort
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
    A = 0x1000,
    B = 0x2000,
    X = 0x4000,
    Y = 0x8000,
}

/// <summary>
/// Immutable snapshot of a standard Xbox 360 / XInput controller state.
/// </summary>
public readonly record struct GamepadState(
    GamepadButtons Buttons,
    byte LeftTrigger,
    byte RightTrigger,
    short LeftThumbX,
    short LeftThumbY,
    short RightThumbX,
    short RightThumbY)
{
    public static GamepadState Neutral => default;

    public bool HasButton(GamepadButtons button) => (Buttons & button) == button;

    public GamepadState WithButton(GamepadButtons button, bool pressed)
    {
        var updated = pressed ? (Buttons | button) : (Buttons & ~button);
        return this with { Buttons = updated };
    }
}

/// <summary>
/// Rumble motor speeds (0-255).
/// </summary>
public readonly record struct RumbleState(byte LargeMotor, byte SmallMotor)
{
    public static RumbleState Zero => new(0, 0);
}
