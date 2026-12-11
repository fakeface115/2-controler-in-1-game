using System.Runtime.InteropServices;
using TwdHotseat.Core.Models;

namespace TwdHotseat.Core.Native;

public enum ControllerBatteryKind : byte
{
    Disconnected = 0x00,
    Wired = 0x01,
    Alkaline = 0x02,
    Nimh = 0x03,
    Unknown = 0xFF
}

public readonly record struct ControllerBatteryInfo(
    ControllerBatteryKind Kind,
    int? PercentEstimate,
    string DisplayText);

public interface IControllerReader
{
    bool TryGetState(int userIndex, out GamepadState state);
    ControllerBatteryInfo GetBatteryInfo(int userIndex);
    void SetRumble(int userIndex, RumbleState rumble);
}

public interface IVirtualGamepadSink : IDisposable
{
    bool IsConnected { get; }
    int? VirtualUserIndex { get; }
    string StatusText { get; }
    event Action<RumbleState>? RumbleReceived;
    void Submit(GamepadState state);
    void Reconnect();
}

/// <summary>
/// P/Invoke wrapper over Windows XInput (xinput1_4.dll with xinput9_1_0.dll fallback)
/// including gamepad state, rumble output, and battery telemetry.
/// </summary>
public sealed class XInputControllerReader : IControllerReader
{
    private const int ErrorSuccess = 0;
    private const byte BatteryDevTypeGamepad = 0x00;

    [StructLayout(LayoutKind.Sequential)]
    private struct XInputGamepadNative
    {
        public ushort wButtons;
        public byte bLeftTrigger;
        public byte bRightTrigger;
        public short sThumbLX;
        public short sThumbLY;
        public short sThumbRX;
        public short sThumbRY;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XInputStateNative
    {
        public uint dwPacketNumber;
        public XInputGamepadNative Gamepad;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XInputVibrationNative
    {
        public ushort wLeftMotorSpeed;
        public ushort wRightMotorSpeed;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XInputBatteryInformationNative
    {
        public byte BatteryType;
        public byte BatteryLevel;
    }

    private static class XInput14
    {
        [DllImport("xinput1_4.dll", EntryPoint = "XInputGetState")]
        public static extern int GetState(int dwUserIndex, out XInputStateNative pState);

        [DllImport("xinput1_4.dll", EntryPoint = "XInputSetState")]
        public static extern int SetState(int dwUserIndex, ref XInputVibrationNative pVibration);

        [DllImport("xinput1_4.dll", EntryPoint = "XInputGetBatteryInformation")]
        public static extern int GetBatteryInformation(int dwUserIndex, byte devType, out XInputBatteryInformationNative pBatteryInformation);
    }

    private static class XInput910
    {
        [DllImport("xinput9_1_0.dll", EntryPoint = "XInputGetState")]
        public static extern int GetState(int dwUserIndex, out XInputStateNative pState);

        [DllImport("xinput9_1_0.dll", EntryPoint = "XInputSetState")]
        public static extern int SetState(int dwUserIndex, ref XInputVibrationNative pVibration);
    }

    private bool _useFallback910;

    public bool TryGetState(int userIndex, out GamepadState state)
    {
        if (userIndex is < 0 or > 3)
        {
            state = GamepadState.Neutral;
            return false;
        }

        int result;
        XInputStateNative native;

        if (!_useFallback910)
        {
            try
            {
                result = XInput14.GetState(userIndex, out native);
            }
            catch (DllNotFoundException)
            {
                _useFallback910 = true;
                result = XInput910.GetState(userIndex, out native);
            }
        }
        else
        {
            result = XInput910.GetState(userIndex, out native);
        }

        if (result != ErrorSuccess)
        {
            state = GamepadState.Neutral;
            return false;
        }

        state = new GamepadState(
            Buttons: (GamepadButtons)native.Gamepad.wButtons,
            LeftTrigger: native.Gamepad.bLeftTrigger,
            RightTrigger: native.Gamepad.bRightTrigger,
            LeftThumbX: native.Gamepad.sThumbLX,
            LeftThumbY: native.Gamepad.sThumbLY,
            RightThumbX: native.Gamepad.sThumbRX,
            RightThumbY: native.Gamepad.sThumbRY);
        return true;
    }

    public ControllerBatteryInfo GetBatteryInfo(int userIndex)
    {
        if (_useFallback910 || userIndex is < 0 or > 3)
            return new ControllerBatteryInfo(ControllerBatteryKind.Unknown, null, "--");

        try
        {
            if (XInput14.GetBatteryInformation(userIndex, BatteryDevTypeGamepad, out var info) != ErrorSuccess)
                return new ControllerBatteryInfo(ControllerBatteryKind.Disconnected, null, "--");

            var kind = (ControllerBatteryKind)info.BatteryType;
            if (kind == ControllerBatteryKind.Wired)
                return new ControllerBatteryInfo(kind, 100, "有线");
            if (kind == ControllerBatteryKind.Disconnected)
                return new ControllerBatteryInfo(kind, null, "--");

            int pct = info.BatteryLevel switch
            {
                0 => 15,  // BATTERY_LEVEL_EMPTY
                1 => 40,  // BATTERY_LEVEL_LOW
                2 => 75,  // BATTERY_LEVEL_MEDIUM
                3 => 100, // BATTERY_LEVEL_FULL
                _ => 50
            };

            return new ControllerBatteryInfo(kind, pct, $"{pct}%");
        }
        catch
        {
            return new ControllerBatteryInfo(ControllerBatteryKind.Unknown, null, "--");
        }
    }

    public void SetRumble(int userIndex, RumbleState rumble)
    {
        if (userIndex is < 0 or > 3)
            return;

        var vib = new XInputVibrationNative
        {
            wLeftMotorSpeed = (ushort)(rumble.LargeMotor * 257),
            wRightMotorSpeed = (ushort)(rumble.SmallMotor * 257)
        };

        try
        {
            if (!_useFallback910)
                XInput14.SetState(userIndex, ref vib);
            else
                XInput910.SetState(userIndex, ref vib);
        }
        catch (DllNotFoundException)
        {
            _useFallback910 = true;
            try { XInput910.SetState(userIndex, ref vib); } catch { }
        }
    }
}
