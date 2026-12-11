using System.Diagnostics;
using TwdHotseat.Core.Engine;
using TwdHotseat.Core.Models;
using TwdHotseat.Core.Native;

namespace TwdHotseat.App.Services;

public sealed record LiveTelemetry(
    bool P1Connected,
    bool P2Connected,
    GamepadState P1Raw,
    GamepadState P2Raw,
    GamepadState VirtualOutput,
    HotseatSnapshot Snapshot);

/// <summary>
/// Runs the 125 Hz background loop reading XInput controllers, stepping HotseatEngine,
/// submitting virtual controller reports, and forwarding rumble & focus actions.
/// </summary>
public sealed class HotseatRunner : IDisposable
{
    private const int VkF7 = 0x76;
    private const int VkF8 = 0x77;
    private const int VkF9 = 0x78;
    private const int VkF10 = 0x79;

    private readonly IControllerReader _reader;
    private readonly IVirtualGamepadSink _sink;
    private readonly HotseatEngine _engine;
    private readonly WindowFocusManager _focusManager = new();
    private readonly object _engineLock = new();
    private readonly object _rumbleLock = new();

    private CancellationTokenSource? _cts;
    private Task? _loopTask;

    private RumbleState _latestGameRumble = RumbleState.Zero;
    private bool _prevF7, _prevF8, _prevF9, _prevF10;

    public event Action<LiveTelemetry>? TelemetryUpdated;
    public event Action<FocusAction>? FocusActionRequested;
    public event Action? OverlayToggleRequested;

    public bool IsRunning => _loopTask is not null && !_loopTask.IsCompleted;
    public IVirtualGamepadSink Sink => _sink;

    public HotseatRunner(IControllerReader reader, IVirtualGamepadSink sink, HotseatConfig config)
    {
        _reader = reader;
        _sink = sink;
        _engine = new HotseatEngine(config);

        _sink.RumbleReceived += rumble =>
        {
            lock (_rumbleLock) { _latestGameRumble = rumble; }
        };
    }

    public void Start()
    {
        if (IsRunning) return;
        _cts = new CancellationTokenSource();
        _loopTask = Task.Run(() => RunLoopAsync(_cts.Token));
    }

    public void Stop()
    {
        if (_cts is null) return;
        _cts.Cancel();
        try { _loopTask?.Wait(500); } catch { }
        _cts.Dispose();
        _cts = null;

        _reader.SetRumble(_engine.Config.P1Slot, RumbleState.Zero);
        _reader.SetRumble(_engine.Config.P2Slot, RumbleState.Zero);
        _sink.Submit(GamepadState.Neutral);
    }

    public void UpdateConfig(HotseatConfig config)
    {
        lock (_engineLock)
        {
            _engine.UpdateConfig(config);
        }
    }

    public void SetMode(PlayMode mode)
    {
        lock (_engineLock)
        {
            _engine.SetMode(mode);
        }
    }

    public void SwitchTurnOrSwapHalves()
    {
        lock (_engineLock)
        {
            _engine.SwitchTurnOrSwapHalves();
        }
    }

    public void TriggerBlindVote()
    {
        FocusAction action;
        lock (_engineLock)
        {
            action = _engine.ToggleBlindVote();
        }

        if (action != FocusAction.None)
        {
            FocusActionRequested?.Invoke(action);
        }
    }

    public void CaptureGameWindowBeforeFocusSteal(IReadOnlySet<IntPtr> ownHandles)
    {
        string hint;
        lock (_engineLock)
        {
            hint = _engine.Config.TargetProcessHint;
        }
        _focusManager.CaptureForegroundBeforeVote(ownHandles, hint);
    }

    public void RestoreGameWindowFocus()
    {
        _focusManager.RestoreSavedGameWindow();
    }

    public void FocusWindowHandle(IntPtr hwnd)
    {
        _focusManager.FocusWindow(hwnd);
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        long lastMs = sw.ElapsedMilliseconds;
        long lastUiMs = 0;

        while (!ct.IsCancellationRequested)
        {
            long nowMs = sw.ElapsedMilliseconds;
            int elapsed = (int)Math.Clamp(nowMs - lastMs, 1, 100);
            lastMs = nowMs;

            PollGlobalHotkeys();

            int p1Slot, p2Slot;
            lock (_engineLock)
            {
                p1Slot = _engine.Config.P1Slot;
                p2Slot = _engine.Config.P2Slot;
            }

            bool p1Ok = _reader.TryGetState(p1Slot, out var p1State);
            bool p2Ok = _reader.TryGetState(p2Slot, out var p2State);

            EngineStepResult result;
            lock (_engineLock)
            {
                result = _engine.Step(p1State, p2State, elapsed);
            }

            _sink.Submit(result.VirtualOutput);

            if (result.FocusAction != FocusAction.None)
            {
                FocusActionRequested?.Invoke(result.FocusAction);
            }

            RumbleState gameRumble;
            lock (_rumbleLock) { gameRumble = _latestGameRumble; }
            var p1Rumble = result.P1OverrideRumble ?? (result.ForwardGameRumbleToP1 ? gameRumble : RumbleState.Zero);
            var p2Rumble = result.P2OverrideRumble ?? (result.ForwardGameRumbleToP2 ? gameRumble : RumbleState.Zero);

            if (p1Ok) _reader.SetRumble(p1Slot, p1Rumble);
            if (p2Ok && p2Slot != p1Slot) _reader.SetRumble(p2Slot, p2Rumble);

            if (nowMs - lastUiMs >= 33) // ~30 Hz UI snapshot updates
            {
                lastUiMs = nowMs;
                TelemetryUpdated?.Invoke(new LiveTelemetry(
                    p1Ok, p2Ok, p1State, p2State, result.VirtualOutput, result.Snapshot));
            }

            try
            {
                await Task.Delay(8, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private void PollGlobalHotkeys()
    {
        bool f7 = WindowFocusManager.IsVirtualKeyDown(VkF7);
        bool f8 = WindowFocusManager.IsVirtualKeyDown(VkF8);
        bool f9 = WindowFocusManager.IsVirtualKeyDown(VkF9);
        bool f10 = WindowFocusManager.IsVirtualKeyDown(VkF10);

        if (f7 && !_prevF7)
        {
            lock (_engineLock) { _engine.ToggleQteModeB(); }
        }

        if (f8 && !_prevF8)
        {
            TriggerBlindVote();
        }

        if (f9 && !_prevF9)
        {
            SwitchTurnOrSwapHalves();
        }

        if (f10 && !_prevF10)
        {
            OverlayToggleRequested?.Invoke();
        }

        _prevF7 = f7;
        _prevF8 = f8;
        _prevF9 = f9;
        _prevF10 = f10;
    }

    public void Dispose()
    {
        Stop();
        _sink.Dispose();
    }
}
