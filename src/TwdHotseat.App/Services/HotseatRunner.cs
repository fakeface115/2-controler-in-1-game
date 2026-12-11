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
    string WebServerText,
    bool IsMergingPaused);

/// <summary>
/// Runs the 125 Hz background loop reading physical XInput slots, emitting decoupled transient
/// keystroke/toast events for OverlayWindow, handling global hotkeys (Ctrl+Shift+H/L/M, F6..F9),
/// and driving ViGEm virtual output without saturating the main UI thread.
/// </summary>
public sealed class HotseatRunner : IDisposable
{
    private const int VkShift = 0x10;
    private const int VkControl = 0x11;
    private const int VkH = 0x48;
    private const int VkL = 0x4C;
    private const int VkM = 0x4D;

    private const int VkF6 = 0x75;
    private const int VkF7 = 0x76;
    private const int VkF8 = 0x77;
    private const int VkF9 = 0x78;

    private readonly IControllerReader _reader;
    private readonly IVirtualGamepadSink _sink;
    private readonly HotseatEngine _engine;
    private readonly KeystrokeFeedTracker _keystrokeTracker = new();
    private readonly WindowFocusManager _focusManager = new();
    private readonly WebVoteServer _webServer;
    private readonly object _engineLock = new();
    private readonly object _rumbleLock = new();

    private CancellationTokenSource? _cts;
    private Task? _loopTask;

    private RumbleState _latestGameRumble = RumbleState.Zero;
    private readonly RumbleState[] _lastSentRumble = new RumbleState[4];
    private string _webServerStatus = "局域网网页投票未开启";
    private long _lastSlotAutoCheckMs;
    private volatile bool _mergingPaused;

    private ControllerLabelStyle _p1DisplayStyle = ControllerLabelStyle.Xbox;
    private ControllerLabelStyle _p2DisplayStyle = ControllerLabelStyle.Xbox;

    private bool _prevF6, _prevF7, _prevF8, _prevF9;
    private bool _prevCtrlShiftH, _prevCtrlShiftL, _prevCtrlShiftM;

    public event Action<LiveTelemetry>? TelemetryUpdated;
    public event Action<OverlayKeystrokeEvent>? KeystrokeRaised;
    public event Action<OverlayToastEvent>? ToastRaised;
    public event Action<bool>? OverlayEnabledChanged;
    public event Action? OverlayUnlockToggleRequested;
    public event Action<HotseatSnapshot>? VoteOverlayUpdated;
    public event Action<FocusAction>? FocusActionRequested;

    public bool IsRunning => _loopTask is not null && !_loopTask.IsCompleted;
    public bool IsMergingPaused => _mergingPaused;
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
                HotseatSnapshot snap;
                lock (_engineLock)
                {
                    action = _engine.SubmitExternalVote(id, name, choice);
                    snap = _engine.CreateSnapshot();
                }
                VoteOverlayUpdated?.Invoke(snap);
                if (action != FocusAction.None)
                {
                    FocusActionRequested?.Invoke(action);
                }
            });
    }

    public void SetDisplayStyles(ControllerLabelStyle p1Style, ControllerLabelStyle p2Style)
    {
        _p1DisplayStyle = p1Style;
        _p2DisplayStyle = p2Style;
    }

    public void Start()
    {
        if (IsRunning) return;
        _keystrokeTracker.Reset();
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
        HotseatSnapshot snap;
        lock (_engineLock)
        {
            _engine.SetMode(mode);
            snap = _engine.CreateSnapshot();
        }
        ToastRaised?.Invoke(new OverlayToastEvent(snap.StatusMessage, OverlayToastTone.Info, 1500));
    }

    public void SwitchTurnOrSwapHalves()
    {
        HotseatSnapshot snap;
        lock (_engineLock)
        {
            _engine.SwitchTurnOrSwapHalves();
            snap = _engine.CreateSnapshot();
        }
        ToastRaised?.Invoke(new OverlayToastEvent(snap.StatusMessage, OverlayToastTone.Info, 1500));
    }

    public void TriggerBlindVote()
    {
        FocusAction action;
        HotseatSnapshot snap;
        lock (_engineLock)
        {
            action = _engine.ToggleBlindVote();
            snap = _engine.CreateSnapshot();
        }

        VoteOverlayUpdated?.Invoke(snap);
        if (action != FocusAction.None)
        {
            FocusActionRequested?.Invoke(action);
        }
    }

    public void ForceResolveVote()
    {
        FocusAction action;
        HotseatSnapshot snap;
        lock (_engineLock)
        {
            action = _engine.ForceResolveCurrentVote();
            snap = _engine.CreateSnapshot();
        }

        VoteOverlayUpdated?.Invoke(snap);
        if (action != FocusAction.None)
        {
            FocusActionRequested?.Invoke(action);
        }
    }

    public void ToggleMergingPaused()
    {
        _mergingPaused = !_mergingPaused;
        if (_mergingPaused)
        {
            StopAllPhysicalRumble();
            _sink.Submit(GamepadState.Neutral);
            ToastRaised?.Invoke(new OverlayToastEvent("合并已暂停", OverlayToastTone.Neutral, 1500));
        }
        else
        {
            ToastRaised?.Invoke(new OverlayToastEvent("合并已恢复", OverlayToastTone.Success, 1500));
        }
    }

    public void ToggleOverlayEnabled()
    {
        bool next;
        lock (_engineLock)
        {
            next = !_engine.Config.OverlayEnabled;
            _engine.Config.OverlayEnabled = next;
        }
        OverlayEnabledChanged?.Invoke(next);
        ToastRaised?.Invoke(new OverlayToastEvent(
            next ? "悬浮窗已开启" : "悬浮窗已关闭",
            next ? OverlayToastTone.Success : OverlayToastTone.Neutral,
            1000));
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
        VotePhase prevVotePhase = VotePhase.Idle;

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
            bool overlayEnabled;
            List<ExtraControllerConfig> extras;
            lock (_engineLock)
            {
                p1Slot = _engine.Config.P1Slot;
                p2Slot = _engine.Config.P2Slot;
                overlayEnabled = _engine.Config.OverlayEnabled;
                extras = _engine.Config.ExtraControllers.Where(e => e.Enabled).ToList();
            }

            GamepadState p1State = GamepadState.Neutral;
            GamepadState p2State = GamepadState.Neutral;
            bool p1Ok = p1Slot != virtualSlot && _reader.TryGetState(p1Slot, out p1State);
            bool p2Ok = p2Slot != virtualSlot && _reader.TryGetState(p2Slot, out p2State);

            var extraStates = new Dictionary<string, GamepadState>();
            for (int idx = 0; idx < extras.Count; idx++)
            {
                var extra = extras[idx];
                GamepadState exState = GamepadState.Neutral;
                if (extra.XInputSlot != virtualSlot && _reader.TryGetState(extra.XInputSlot, out exState))
                    extraStates[extra.Id] = exState;
                else
                    extraStates[extra.Id] = GamepadState.Neutral;
            }

            // Transient keystroke feed emission (decoupled from MainWindow SVG loop)
            if (overlayEnabled && !_mergingPaused)
            {
                if (p1Ok)
                {
                    foreach (var ev in _keystrokeTracker.Sample(1, p1State, _p1DisplayStyle, nowMs))
                        KeystrokeRaised?.Invoke(ev);
                }

                if (p2Ok)
                {
                    foreach (var ev in _keystrokeTracker.Sample(2, p2State, _p2DisplayStyle, nowMs))
                        KeystrokeRaised?.Invoke(ev);
                }

                for (int idx = 0; idx < extras.Count; idx++)
                {
                    var extra = extras[idx];
                    if (extraStates.TryGetValue(extra.Id, out var exState))
                    {
                        foreach (var ev in _keystrokeTracker.Sample(3 + idx, exState, ControllerLabelStyle.Xbox, nowMs))
                            KeystrokeRaised?.Invoke(ev);
                    }
                }
            }

            if (_mergingPaused)
            {
                _sink.Submit(GamepadState.Neutral);
                if (nowMs - lastUiMs >= 33)
                {
                    lastUiMs = nowMs;
                    HotseatSnapshot snap;
                    lock (_engineLock) { snap = _engine.CreateSnapshot(); }
                    TelemetryUpdated?.Invoke(new LiveTelemetry(
                        p1Ok, p2Ok, p1State, p2State, GamepadState.Neutral, snap, extraStates, _webServerStatus, true));
                }
            }
            else
            {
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

                if (result.Snapshot.VotePhase != VotePhase.Idle || prevVotePhase != VotePhase.Idle)
                {
                    VoteOverlayUpdated?.Invoke(result.Snapshot);
                }
                prevVotePhase = result.Snapshot.VotePhase;

                RumbleState gameRumble;
                lock (_rumbleLock) { gameRumble = _latestGameRumble; }

                var p1Rumble = result.P1OverrideRumble ?? (result.ForwardGameRumbleToP1 ? gameRumble : RumbleState.Zero);
                var p2Rumble = result.P2OverrideRumble ?? (result.ForwardGameRumbleToP2 ? gameRumble : RumbleState.Zero);

                if (p1Ok) ApplyRumbleIfChanged(p1Slot, p1Rumble);
                if (p2Ok && p2Slot != p1Slot) ApplyRumbleIfChanged(p2Slot, p2Rumble);

                if (nowMs - lastUiMs >= 33) // ~30 Hz for MainWindow when visible
                {
                    lastUiMs = nowMs;
                    TelemetryUpdated?.Invoke(new LiveTelemetry(
                        p1Ok, p2Ok, p1State, p2State, result.VirtualOutput, result.Snapshot, extraStates, _webServerStatus, false));
                }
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
        bool ctrl = WindowFocusManager.IsVirtualKeyDown(VkControl);
        bool shift = WindowFocusManager.IsVirtualKeyDown(VkShift);

        bool csH = ctrl && shift && WindowFocusManager.IsVirtualKeyDown(VkH);
        bool csL = ctrl && shift && WindowFocusManager.IsVirtualKeyDown(VkL);
        bool csM = ctrl && shift && WindowFocusManager.IsVirtualKeyDown(VkM);

        if (csH && !_prevCtrlShiftH) ToggleOverlayEnabled();
        if (csL && !_prevCtrlShiftL) OverlayUnlockToggleRequested?.Invoke();
        if (csM && !_prevCtrlShiftM) ToggleMergingPaused();

        _prevCtrlShiftH = csH;
        _prevCtrlShiftL = csL;
        _prevCtrlShiftM = csM;

        bool f6 = WindowFocusManager.IsVirtualKeyDown(VkF6);
        bool f7 = WindowFocusManager.IsVirtualKeyDown(VkF7);
        bool f8 = WindowFocusManager.IsVirtualKeyDown(VkF8);
        bool f9 = WindowFocusManager.IsVirtualKeyDown(VkF9);

        if (f6 && !_prevF6) ForceResolveVote();
        if (f7 && !_prevF7)
        {
            HotseatSnapshot snap;
            lock (_engineLock)
            {
                _engine.ToggleQteModeB();
                snap = _engine.CreateSnapshot();
            }
            ToastRaised?.Invoke(new OverlayToastEvent(snap.StatusMessage, OverlayToastTone.Info, 1500));
        }
        if (f8 && !_prevF8) TriggerBlindVote();
        if (f9 && !_prevF9) SwitchTurnOrSwapHalves();

        _prevF6 = f6;
        _prevF7 = f7;
        _prevF8 = f8;
        _prevF9 = f9;
    }

    public void Dispose()
    {
        Stop();
        _webServer.Dispose();
        _sink.Dispose();
    }
}
