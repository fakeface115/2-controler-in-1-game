using Nefarius.ViGEm.Client;
using Nefarius.ViGEm.Client.Targets;
using Nefarius.ViGEm.Client.Targets.Xbox360;
using TwdHotseat.Core.Models;
using TwdHotseat.Core.Native;

namespace TwdHotseat.App.Services;

/// <summary>
/// Wraps Nefarius.ViGEm.Client to emit a single virtual Xbox 360 controller
/// and exposes its assigned XInput UserIndex so physical polling never collides with it.
/// </summary>
public sealed class ViGEmOutputSink : IVirtualGamepadSink
{
    private readonly object _sync = new();
    private ViGEmClient? _client;
    private IXbox360Controller? _controller;
    private GamepadState _lastSubmitted;
    private bool _hasSubmitted;
    private volatile int _virtualSlot = -1;
    public bool IsConnected { get; private set; }
    public int? VirtualUserIndex => _virtualSlot switch { < 0 => null, var slot => slot };

    public string StatusText { get; private set; } = string.Empty;
    public event Action<RumbleState>? RumbleReceived;

    public void Connect()
    {
        lock (_sync)
        {
            if (!IsConnected) ConnectInternal();
        }
    }

    public void Reconnect()
    {
        lock (_sync)
        {
            DisconnectInternal();
            Thread.Sleep(150);
            ConnectInternal();
        }
    }

    // Only probe during connection, before merging. Require a unique match that follows
    // both transitions so a stationary physical stick cannot claim the virtual slot.
    private int? TryProbeVirtualSlotUnsafe()
    {
        if (_controller is null) return null;
        var reader = new XInputControllerReader();
        int? matched = null;
        try
        {
            foreach (short value in new short[] { 17, -23 })
            {
                _controller.SetAxisValue(Xbox360Axis.LeftThumbX, value);
                _controller.SetAxisValue(Xbox360Axis.RightThumbY, (short)-value);
                _controller.SubmitReport();
                Thread.Sleep(20);
                int? found = null;
                for (int s = 0; s < 4; s++)
                {
                    if (!reader.TryGetState(s, out var st) ||
                        st.LeftThumbX != value || st.RightThumbY != -value) continue;
                    if (found.HasValue) return null;
                    found = s;
                }
                if (!found.HasValue || (matched.HasValue && matched != found)) return null;
                matched = found;
            }
            return matched;
        }
        finally
        {
            _controller.SetAxisValue(Xbox360Axis.LeftThumbX, 0);
            _controller.SetAxisValue(Xbox360Axis.RightThumbY, 0);
            _controller.SubmitReport();
        }
    }

    private void ConnectInternal()
    {
        try
        {
            _client = new ViGEmClient();
            _controller = _client.CreateXbox360Controller();
            _controller.AutoSubmitReport = false;
            _controller.FeedbackReceived += (_, args) =>
            {
                RumbleReceived?.Invoke(new RumbleState(args.LargeMotor, args.SmallMotor));
            };
            _controller.Connect();
            _controller.SubmitReport();
            Thread.Sleep(35);

            IsConnected = true;
            long deadline = Environment.TickCount64 + 2000;
            do
            {
                if (TryProbeVirtualSlotUnsafe() is int slot)
                {
                    _virtualSlot = slot;
                    StatusText = $"虚拟 Xbox 360 手柄已连接 (Slot {slot + 1})";
                    return;
                }
                Thread.Sleep(40);
            } while (Environment.TickCount64 < deadline);

            // Keep the neutral target quarantined until a device change triggers a retry.
            StatusText = "虚拟槽位未确认，已暂停合并";
        }
        catch (Exception ex)
        {
            DisconnectInternal();
            StatusText = $"预览模式（虚拟手柄连接失败: {ex.Message}）";
        }
    }

    public void Submit(GamepadState state)
    {
        lock (_sync)
        {
            if (!IsConnected || _controller is null || _virtualSlot < 0)
                return;

            if (_hasSubmitted && state == _lastSubmitted)
                return;

            _controller.SetButtonState(Xbox360Button.Up, state.HasButton(GamepadButtons.DPadUp));
            _controller.SetButtonState(Xbox360Button.Down, state.HasButton(GamepadButtons.DPadDown));
            _controller.SetButtonState(Xbox360Button.Left, state.HasButton(GamepadButtons.DPadLeft));
            _controller.SetButtonState(Xbox360Button.Right, state.HasButton(GamepadButtons.DPadRight));
            _controller.SetButtonState(Xbox360Button.Start, state.HasButton(GamepadButtons.Start));
            _controller.SetButtonState(Xbox360Button.Back, state.HasButton(GamepadButtons.Back));
            _controller.SetButtonState(Xbox360Button.LeftThumb, state.HasButton(GamepadButtons.LeftThumb));
            _controller.SetButtonState(Xbox360Button.RightThumb, state.HasButton(GamepadButtons.RightThumb));
            _controller.SetButtonState(Xbox360Button.LeftShoulder, state.HasButton(GamepadButtons.LeftShoulder));
            _controller.SetButtonState(Xbox360Button.RightShoulder, state.HasButton(GamepadButtons.RightShoulder));
            _controller.SetButtonState(Xbox360Button.A, state.HasButton(GamepadButtons.A));
            _controller.SetButtonState(Xbox360Button.B, state.HasButton(GamepadButtons.B));
            _controller.SetButtonState(Xbox360Button.X, state.HasButton(GamepadButtons.X));
            _controller.SetButtonState(Xbox360Button.Y, state.HasButton(GamepadButtons.Y));

            _controller.SetSliderValue(Xbox360Slider.LeftTrigger, state.LeftTrigger);
            _controller.SetSliderValue(Xbox360Slider.RightTrigger, state.RightTrigger);

            _controller.SetAxisValue(Xbox360Axis.LeftThumbX, state.LeftThumbX);
            _controller.SetAxisValue(Xbox360Axis.LeftThumbY, state.LeftThumbY);
            _controller.SetAxisValue(Xbox360Axis.RightThumbX, state.RightThumbX);
            _controller.SetAxisValue(Xbox360Axis.RightThumbY, state.RightThumbY);

            _controller.SubmitReport();
            _lastSubmitted = state;
            _hasSubmitted = true;
        }
    }

    private void DisconnectInternal()
    {
        int? prevSlot = VirtualUserIndex;
        try
        {
            if (_controller is not null)
            {
                Submit(GamepadState.Neutral);
                _controller.Disconnect();
            }
        }
        catch
        {
            // Ignore cleanup errors during disconnect
        }
        finally
        {
            _client?.Dispose();
            _controller = null;
            _client = null;
            IsConnected = false;
            _virtualSlot = -1;
            _hasSubmitted = false;
        }

        if (prevSlot is int s)
        {
            var xReader = new XInputControllerReader();
            for (int i = 0; i < 20; i++)
            {
                if (!xReader.TryGetState(s, out _))
                    break;
                Thread.Sleep(25);
            }
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            DisconnectInternal();
        }
    }
}
