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

    public bool IsConnected { get; private set; }
    public int? VirtualUserIndex { get; private set; }
    public string StatusText { get; private set; } = string.Empty;
    public event Action<RumbleState>? RumbleReceived;

    public ViGEmOutputSink()
    {
        ConnectInternal();
    }

    public void Reconnect()
    {
        lock (_sync)
        {
            DisconnectInternal();
            Thread.Sleep(120);
            ConnectInternal();
        }
    }

    private void ConnectInternal()
    {
        try
        {
            var beforeSlots = ControllerDetector.GetConnectedXInputSlots().ToHashSet();

            _client = new ViGEmClient();
            _controller = _client.CreateXbox360Controller();
            _controller.AutoSubmitReport = false;
            _controller.FeedbackReceived += (_, args) =>
            {
                RumbleReceived?.Invoke(new RumbleState(args.LargeMotor, args.SmallMotor));
            };
            _controller.Connect();

            int? detectedSlot = null;
            for (int attempt = 0; attempt < 25; attempt++)
            {
                try
                {
                    int idx = _controller.UserIndex;
                    if (idx is >= 0 and <= 3)
                    {
                        detectedSlot = idx;
                        break;
                    }
                }
                catch
                {
                    // UserIndex may take a few milliseconds to settle
                }

                var afterSlots = ControllerDetector.GetConnectedXInputSlots();
                int newlyAppeared = afterSlots.FirstOrDefault(s => !beforeSlots.Contains(s), -1);
                if (newlyAppeared >= 0)
                {
                    detectedSlot = newlyAppeared;
                    break;
                }

                Thread.Sleep(15);
            }

            VirtualUserIndex = detectedSlot;
            IsConnected = true;
            StatusText = detectedSlot.HasValue
                ? $"虚拟 Xbox 360 手柄已连接 (占槽位 {detectedSlot.Value})"
                : "虚拟 Xbox 360 手柄已连接 (ViGEmBus)";
        }
        catch (Exception ex)
        {
            _controller = null;
            _client?.Dispose();
            _client = null;
            VirtualUserIndex = null;
            IsConnected = false;
            StatusText = $"预览模式（未检测到 ViGEmBus 驱动: {ex.Message}）";
        }
    }

    public void Submit(GamepadState state)
    {
        lock (_sync)
        {
            if (!IsConnected || _controller is null)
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
            VirtualUserIndex = null;
            _hasSubmitted = false;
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
