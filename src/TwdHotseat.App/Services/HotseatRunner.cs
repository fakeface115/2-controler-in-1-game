using System.Diagnostics;
using TwdHotseat.Core.Engine;
using TwdHotseat.Core.Models;
using TwdHotseat.Core.Native;
using TwdHotseat.Core.Web;

namespace TwdHotseat.App.Services;

public sealed record LiveTelemetry(
    bool P1Connected,
    bool P2Connected,
    GamepadState P1Raw,
    GamepadState P2Raw,
    GamepadState VirtualOutput,
    HotseatSnapshot Snapshot,
    IReadOnlyDictionary<string, GamepadState> ExtraRawStates,
    string WebServerText);

/// <summary>
/// Runs the 125 Hz background loop reading physical XInput slots (never colliding with the virtual ViGEm slot),
/// stepping HotseatEngine, serving LAN web votes, and deduplicating rumble updates.
/// </summary>
public sealed class HotseatRunner : IDisposable
{
    private const int VkF6 = 0x75;
    private const int VkF7 = 0x76;
    private const int VkF8 = 0x77;
    private const int VkF9 = 0x78;
    private const int VkF10 = 0x79;

    private readonly IControllerReader _reader;
    private readonly IVirtualGamepadSink _sink;
    private readonly HotseatEngine _engine;
    private readonly WindowFocusManager _focusManager = new();
    private readonly WebVoteServer _webServer;
    private readonly object _engineLock = new();
    private readonly object _rumbleLock = new();

    private CancellationTokenSource? _cts;
    private Task? _loopTask;

    private RumbleState _latestGameRumble = RumbleState.Zero;
    private readonly RumbleState[] _lastSentRumble = new RumbleState[4];
    private string _webServerStatus = "局域网网页投票未开启";
    private bool _prevF6, _prevF7, _prevF8, _prevF9, _prevF10;
    private long _lastSlotAutoCheckMs;

    public event Action<LiveTelemetry>? TelemetryUpdated;
    public event Action<FocusAction>? FocusActionRequested;
    public event Action? OverlayToggleRequested;

    public bool IsRunning => _loopTask is not null && !_loopTask.IsCompleted;
    public IVirtualGamepadSink Sink => _sink;
    public string WebServerStatus => _webServerStatus;
    public int WebBoundPort => _webServer.BoundPort;

    public HotseatRunner(IControllerReader reader, IVirtualGamepadSink sink, HotseatConfig config)
    {
        _reader = reader;
        _sink = sink;
        _engine = new HotseatEngine(config);

        _sink.RumbleReceived += rumble =>
        {
            lock (_rumbleLock) { _latestGameRumble = rumble; }
        };

        _webServer = new WebVoteServer(
            getState: BuildWebPayload,
            onRegisterVoter: (id, name) =>
            {
                lock (_engineLock) { _engine.RegisterWebVoter(id, name); }
            },
            onVoteSubmitted: (id, name, choice) =>
            {
                FocusAction action;
                lock (_engineLock)
                {
                    action = _engine.SubmitExternalVote(id, name, choice);
                }
                if (action != FocusAction.None)
                {
                    FocusActionRequested?.Invoke(action);
                }
            });
    }

    public void Start()
    {
        if (IsRunning) return;
        AutoPickPhysicalSlotsNow();
        SyncWebServerState();
        _cts = new CancellationTokenSource();
        _loopTask = Task.Run(() => RunLoopAsync(_cts.Token));
    }

    public void Stop()
    {
        _webServer.Stop();
        _webServerStatus = "局域网网页投票已停止";

        if (_cts is null) return;
        _cts.Cancel();
        try { _loopTask?.Wait(500); } catch { }
        _cts.Dispose();
        _cts = null;

        StopAllPhysicalRumble();
        _sink.Submit(GamepadState.Neutral);
    }

    public void ReconnectVirtualController()
    {
        StopAllPhysicalRumble();
        lock (_rumbleLock) { _latestGameRumble = RumbleState.Zero; }
        _sink.Reconnect();
        AutoPickPhysicalSlotsNow();
    }

    public void AutoPickPhysicalSlotsNow()
    {
        int? virtualSlot = _sink.VirtualUserIndex;
        var connected = new List<int>(4);
        for (int i = 0; i < 4; i++)
        {
            if (i != virtualSlot && _reader.TryGetState(i, out _))
                connected.Add(i);
        }

        lock (_engineLock)
        {
            var (p1, p2) = ControllerDetector.AutoPickPhysicalSlots(
                connected,
                virtualSlot,
                _engine.Config.P1Slot,
                _engine.Config.P2Slot);

            if (p1 != _engine.Config.P1Slot || p2 != _engine.Config.P2Slot)
            {
                _engine.Config.P1Slot = p1;
                _engine.Config.P2Slot = p2;
                StopAllPhysicalRumble();
            }
        }
    }

    public void UpdateConfig(HotseatConfig config)
    {
        bool needSyncWeb;
        lock (_engineLock)
        {
            bool prevWeb = _engine.Config.EnableWebVoting;
            int prevPort = _engine.Config.WebVotePort;
            _engine.UpdateConfig(config);
            needSyncWeb = IsRunning && (prevWeb != config.EnableWebVoting || prevPort != config.WebVotePort);
        }

        if (needSyncWeb)
        {
            SyncWebServerState();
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

    public void ForceResolveVote()
    {
        FocusAction action;
        lock (_engineLock)
        {
            action = _engine.ForceResolveCurrentVote();
        }

        if (action != FocusAction.None)
        {
            FocusActionRequested?.Invoke(action);
        }
    }

    public void ClearWebVoters()
    {
        lock (_engineLock)
        {
            _engine.ClearWebVoters();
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

    private void SyncWebServerState()
    {
        bool enabled;
        int port;
        lock (_engineLock)
        {
            enabled = _engine.Config.EnableWebVoting;
            port = _engine.Config.WebVotePort;
        }

        if (!enabled)
        {
            _webServer.Stop();
            _webServerStatus = "局域网网页投票已关闭";
            return;
        }

        try
        {
            _webServer.Start(port);
            var urls = WebVoteServer.GetLanUrls(_webServer.BoundPort);
            _webServerStatus = string.Join("  |  ", urls);
        }
        catch (Exception ex)
        {
            _webServerStatus = $"网页投票端口 {port} 启动失败: {ex.Message}";
        }
    }

    private WebVoteStatePayload BuildWebPayload()
    {
        lock (_engineLock)
        {
            var snap = _engine.CreateSnapshot();
            bool revealChoices = snap.VotePhase is VotePhase.RestoringFocus or VotePhase.PulsingChoice or VotePhase.Revealing;
            var slots = _engine.Config.VoteSlots.Select(s => $"{s.Label} [{s.OutputButton}]").ToList();
            string? winningLabel = snap.WinningChoice.HasValue
                ? slots.ElementAtOrDefault((int)snap.WinningChoice.Value)
                : null;

            var voters = snap.Voters.Select(v => new WebVoterDto(
                VoterId: v.VoterId,
                DisplayName: v.DisplayName,
                IsWebVoter: v.IsWebVoter,
                HasVoted: v.HasVoted,
                RevealedChoice: revealChoices && v.Choice.HasValue ? v.Choice.Value.ToString() : null)).ToList();

            return new WebVoteStatePayload(
                VotePhase: snap.VotePhase.ToString(),
                StatusMessage: snap.StatusMessage,
                NextTieBreakerName: snap.NextTieBreakerName,
                WinningLabel: winningLabel,
                SlotLabels: slots,
                Voters: voters);
        }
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

            if (nowMs - _lastSlotAutoCheckMs >= 1500)
            {
                _lastSlotAutoCheckMs = nowMs;
                AutoPickPhysicalSlotsNow();
            }

            int? virtualSlot = _sink.VirtualUserIndex;
            int p1Slot, p2Slot;
            List<ExtraControllerConfig> extras;
            lock (_engineLock)
            {
                p1Slot = _engine.Config.P1Slot;
                p2Slot = _engine.Config.P2Slot;
                extras = _engine.Config.ExtraControllers.Where(e => e.Enabled).ToList();
            }

            GamepadState p1State = GamepadState.Neutral;
            GamepadState p2State = GamepadState.Neutral;
            bool p1Ok = p1Slot != virtualSlot && _reader.TryGetState(p1Slot, out p1State);
            bool p2Ok = p2Slot != virtualSlot && _reader.TryGetState(p2Slot, out p2State);

            var extraStates = new Dictionary<string, GamepadState>();
            foreach (var extra in extras)
            {
                if (extra.XInputSlot != virtualSlot && _reader.TryGetState(extra.XInputSlot, out var exState))
                    extraStates[extra.Id] = exState;
                else
                    extraStates[extra.Id] = GamepadState.Neutral;
            }

            EngineStepResult result;
            lock (_engineLock)
            {
                result = _engine.Step(p1State, p2State, elapsed, extraStates);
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

            if (p1Ok) ApplyRumbleIfChanged(p1Slot, p1Rumble);
            if (p2Ok && p2Slot != p1Slot) ApplyRumbleIfChanged(p2Slot, p2Rumble);

            if (nowMs - lastUiMs >= 33) // ~30 Hz UI snapshot updates
            {
                lastUiMs = nowMs;
                TelemetryUpdated?.Invoke(new LiveTelemetry(
                    p1Ok, p2Ok, p1State, p2State, result.VirtualOutput, result.Snapshot, extraStates, _webServerStatus));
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

    private void ApplyRumbleIfChanged(int slot, RumbleState target)
    {
        if (slot is < 0 or > 3 || slot == _sink.VirtualUserIndex)
            return;

        if (_lastSentRumble[slot] == target)
            return;

        _lastSentRumble[slot] = target;
        _reader.SetRumble(slot, target);
    }

    private void StopAllPhysicalRumble()
    {
        int? virtualSlot = _sink.VirtualUserIndex;
        for (int i = 0; i < 4; i++)
        {
            if (i == virtualSlot) continue;
            _lastSentRumble[i] = RumbleState.Zero;
            _reader.SetRumble(i, RumbleState.Zero);
        }
    }

    private void PollGlobalHotkeys()
    {
        bool f6 = WindowFocusManager.IsVirtualKeyDown(VkF6);
        bool f7 = WindowFocusManager.IsVirtualKeyDown(VkF7);
        bool f8 = WindowFocusManager.IsVirtualKeyDown(VkF8);
        bool f9 = WindowFocusManager.IsVirtualKeyDown(VkF9);
        bool f10 = WindowFocusManager.IsVirtualKeyDown(VkF10);

        if (f6 && !_prevF6)
        {
            ForceResolveVote();
        }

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

        _prevF6 = f6;
        _prevF7 = f7;
        _prevF8 = f8;
        _prevF9 = f9;
        _prevF10 = f10;
    }

    public void Dispose()
    {
        Stop();
        _webServer.Dispose();
        _sink.Dispose();
    }
}
