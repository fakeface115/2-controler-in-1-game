using System.Collections.Concurrent;
using System.Diagnostics;
using TwdHotseat.Core.Engine;
using TwdHotseat.Core.Models;
using TwdHotseat.Core.Native;

namespace TwdHotseat.App.Services;

public sealed record MergerUiSnapshot(
    IReadOnlyList<PlayerTelemetry> Players,
    MergedOutputFrame VirtualOutput,
    int ActivePlayerNumber,
    string ActivePlayerName,
    ControlMode Mode,
    VotingMode VotingMode,
    VoteTriggerKind VoteTrigger,
    double LatencyMs,
    int SampleRateHz,
    bool IsMergingPaused,
    bool AntiConsecutivePass,
    int AntiConsecutiveRemainingMs,
    bool HasValidInputSinceHandoff,
    IReadOnlyList<SpectatorVoteGroup> VoteGroups,
    HardcoreVoteSnapshot? HardcoreVote,
    IReadOnlyList<TimelinePulseItem> RecentTimelinePulses);

/// <summary>
/// High-frequency 250Hz (4ms) polling thread strictly decoupled from the 60fps UI render loop.
/// </summary>
public sealed class MergerRunner : IDisposable
{
    private const int VkShift = 0x10;
    private const int VkControl = 0x11;
    private const int VkH = 0x48;
    private const int VkL = 0x4C;
    private const int VkM = 0x4D;

    private readonly IControllerReader _reader;
    private readonly IVirtualGamepadSink _sink;
    private readonly HotseatCoordinator _coordinator;
    private readonly KeystrokeFeedTracker _keystrokeTracker = new();
    private readonly object _lock = new();

    private MergerConfig _config;
    private Thread? _workerThread;
    private volatile bool _stopRequested;
    private volatile bool _mergingPaused;
    private volatile bool _isReconnectingVirtual;

    private RumbleState _latestGameRumble = RumbleState.Zero;
    private readonly RumbleState[] _lastSentRumble = new RumbleState[4];
    private readonly long[] _lastRumbleWriteMs = new long[4];
    private readonly int[] _zeroConfirmRemaining = new int[4];
    private readonly ControllerBatteryInfo[] _cachedBatteries = new ControllerBatteryInfo[4];
    private readonly ControllerSlotSummary?[] _cachedSlotSummaries = new ControllerSlotSummary?[4];

    private readonly ConcurrentQueue<TimelinePulseItem> _timelineQueue = new();
    private readonly List<TimelinePulseItem> _timelineHistory = [];

    private volatile MergerUiSnapshot? _latestSnapshot;
    private bool _prevCtrlShiftH, _prevCtrlShiftL, _prevCtrlShiftM;

    public event Action<OverlayKeystrokeEvent>? KeystrokeRaised;
    public event Action<int, string>? BatonHandoffRaised;
    public event Action<IReadOnlyList<SpectatorVoteGroup>>? SpectatorVotesChanged;
    public event Action<HardcoreVoteSnapshot?>? HardcoreVoteUpdated;
    public event Action<HardcoreVoteOutcome>? HardcoreVoteResolved;
    public event Action<OverlayToastEvent>? ToastRaised;
    public event Action<bool>? OverlayEnabledChanged;
    public event Action? OverlayUnlockToggleRequested;

    public IVirtualGamepadSink Sink => _sink;
    public bool IsRunning => _workerThread is not null && _workerThread.IsAlive;
    public bool IsMergingPaused => _mergingPaused;
    public MergerUiSnapshot? LatestSnapshot => _latestSnapshot;

    public MergerRunner(IControllerReader reader, IVirtualGamepadSink sink, MergerConfig config)
    {
        _reader = reader;
        _sink = sink;
        _config = config;
        _coordinator = new HotseatCoordinator(config);

        _sink.RumbleReceived += rumble =>
        {
            lock (_lock) { _latestGameRumble = rumble; }
        };
    }

    public void Start()
    {
        if (IsRunning) return;
        _stopRequested = false;
        _keystrokeTracker.Reset();
        AutoAssignPhysicalSlots();
        RefreshHardwareMetadata();

        _workerThread = new Thread(PollingLoop)
        {
            IsBackground = true,
            Priority = ThreadPriority.AboveNormal,
            Name = "GamepadMerger-250Hz"
        };
        _workerThread.Start();
    }

    public void Stop()
    {
        _stopRequested = true;
        _workerThread?.Join(500);
        _workerThread = null;
        StopAllPhysicalRumble();
        _sink.Submit(GamepadState.Neutral);
    }

    public void UpdateConfig(MergerConfig config)
    {
        lock (_lock)
        {
            _config = config;
            _coordinator.UpdateConfig(config);
        }
    }

    public void TriggerManualBatonPass()
    {
        int? next;
        string name = string.Empty;
        lock (_lock)
        {
            next = _coordinator.TriggerManualBatonPassFromUi();
            if (next.HasValue)
                name = ResolvePlayerNameUnsafe(next.Value);
        }
        if (next.HasValue)
        {
            BatonHandoffRaised?.Invoke(next.Value, name);
        }
    }

    public void TriggerHardcoreVote()
    {
        bool ok;
        lock (_lock)
        {
            ok = _coordinator.TriggerHardcoreVoteFromUi();
        }
        if (!ok)
        {
            ToastRaised?.Invoke(new OverlayToastEvent("请先切到【剧情热座 + 硬核锁票】模式", OverlayToastTone.Warning, 1400));
        }
    }

    public void TriggerTestHaptics()
    {
        lock (_lock)
        {
            _coordinator.TriggerTestHapticsFromUi();
        }
        ToastRaised?.Invoke(new OverlayToastEvent("已向已启用手柄发送测试双震动", OverlayToastTone.Info, 1300));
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
        lock (_lock)
        {
            next = !_config.OverlayEnabled;
            _config.OverlayEnabled = next;
        }
        OverlayEnabledChanged?.Invoke(next);
        ToastRaised?.Invoke(new OverlayToastEvent(
            next ? "悬浮窗已开启" : "悬浮窗已关闭",
            next ? OverlayToastTone.Success : OverlayToastTone.Neutral,
            1000));
    }

    public void ReconnectVirtualController()
    {
        _isReconnectingVirtual = true;
        try
        {
            StopAllPhysicalRumble();
            lock (_lock) { _latestGameRumble = RumbleState.Zero; }
            _sink.Reconnect();
            AutoAssignPhysicalSlots();
            RefreshHardwareMetadata();
        }
        finally
        {
            _isReconnectingVirtual = false;
        }
    }

    public void ReconcilePhysicalSlotsAfterDeviceChange()
    {
        AutoAssignPhysicalSlots();
        RefreshHardwareMetadata();
    }

    public void AutoAssignPhysicalSlots()
    {
        int? virt = _sink.VirtualUserIndex;
        var connected = new List<int>(4);
        for (int s = 0; s < 4; s++)
        {
            if (s != virt && _reader.TryGetState(s, out _))
                connected.Add(s);
        }

        lock (_lock)
        {
            var used = new HashSet<int>();
            var ordered = _config.Players.OrderBy(p => p.PlayerNumber).ToList();

            foreach (var p in ordered)
            {
                if (p.XInputSlot == virt || !connected.Contains(p.XInputSlot) || !used.Add(p.XInputSlot))
                {
                    p.XInputSlot = -1;
                }
            }

            foreach (var p in ordered)
            {
                if (p.XInputSlot >= 0)
                    continue;

                int freeConn = connected.FirstOrDefault(s => !used.Contains(s), -1);
                if (freeConn >= 0)
                {
                    p.XInputSlot = freeConn;
                    used.Add(freeConn);
                }
            }
        }
    }

    private string ResolvePlayerNameUnsafe(int playerNumber)
    {
        return _config.Players.FirstOrDefault(p => p.PlayerNumber == playerNumber)?.EffectiveName
               ?? $"{playerNumber}P";
    }

    private void RefreshHardwareMetadata()
    {
        try
        {
            int? virt = _sink.VirtualUserIndex;
            var hidList = ControllerDetector.DetectPhysicalHidControllers();
            for (int slot = 0; slot < 4; slot++)
            {
                _cachedBatteries[slot] = _reader.GetBatteryInfo(slot);
                _cachedSlotSummaries[slot] = ControllerDetector.InspectXInputSlot(slot, virt, hidList);
            }
        }
        catch { }
    }

    private void PollingLoop()
    {
        const double targetPeriodMs = 4.0; // 250Hz
        var sw = Stopwatch.StartNew();
        long prevTick = sw.ElapsedTicks;
        long lastHardwareScanMs = 0;
        long rateWindowStartMs = 0;
        int cyclesInWindow = 0;
        int measuredHz = 250;
        double smoothedLatencyMs = 0.8;

        bool wasHardcoreVoting = false;
        int lastHardcoreLockedCount = -1;
        long lastHardcoreUiPushMs = 0;

        while (!_stopRequested)
        {
            if (_isReconnectingVirtual)
            {
                Thread.Sleep(5);
                prevTick = sw.ElapsedTicks;
                continue;
            }

            long cycleStartTicks = sw.ElapsedTicks;
            double nowMs = cycleStartTicks * 1000.0 / Stopwatch.Frequency;
            int elapsedMs = (int)Math.Clamp((cycleStartTicks - prevTick) * 1000.0 / Stopwatch.Frequency, 1, 50);
            prevTick = cycleStartTicks;

            PollGlobalHotkeys();

            if (nowMs - lastHardwareScanMs >= 2000)
            {
                lastHardwareScanMs = (long)nowMs;
                AutoAssignPhysicalSlots();
                RefreshHardwareMetadata();
            }

            List<PlayerSlotConfig> players;
            MergerConfig cfgCopy;
            lock (_lock)
            {
                cfgCopy = _config;
                players = _config.Players.ToList();
            }

            int? virtSlot = _sink.VirtualUserIndex;
            var rawByPlayer = new Dictionary<int, GamepadState>(4);
            var connectedByPlayer = new Dictionary<int, bool>(4);
            var connectedPlayerNums = new HashSet<int>();

            foreach (var p in players)
            {
                if (p.XInputSlot < 0 || p.XInputSlot == virtSlot)
                {
                    connectedByPlayer[p.PlayerNumber] = false;
                    rawByPlayer[p.PlayerNumber] = GamepadState.Neutral;
                    continue;
                }

                bool ok = _reader.TryGetState(p.XInputSlot, out var st);
                connectedByPlayer[p.PlayerNumber] = ok;
                if (!p.Enabled)
                {
                    rawByPlayer[p.PlayerNumber] = GamepadState.Neutral;
                    continue;
                }

                rawByPlayer[p.PlayerNumber] = ok ? st : GamepadState.Neutral;
                if (ok) connectedPlayerNums.Add(p.PlayerNumber);
            }

            if (_mergingPaused)
            {
                _sink.Submit(GamepadState.Neutral);
                if (wasHardcoreVoting)
                {
                    wasHardcoreVoting = false;
                    HardcoreVoteUpdated?.Invoke(null);
                }
                PublishSnapshot(players, connectedByPlayer, rawByPlayer,
                    new MergedOutputFrame(GamepadState.Neutral, new OutputProvenance(null, null, null, null, new Dictionary<GamepadButtons, int>())),
                    _coordinator.ActivePlayerNumber, cfgCopy, smoothedLatencyMs, measuredHz, 0, true, [], null, (long)nowMs);
            }
            else
            {
                CoordinatorStepResult step;
                bool overlayEnabled, showKeystrokes, forwardGameRumble;
                ControlMode mode;
                string? handoffName = null;

                lock (_lock)
                {
                    overlayEnabled = _config.OverlayEnabled;
                    showKeystrokes = _config.ShowKeystrokeFeed;
                    forwardGameRumble = _config.ForwardGameRumble;
                    mode = _config.Mode;

                    step = _coordinator.Step(rawByPlayer, elapsedMs, connectedPlayerNums);
                    if (step.HandoffToPlayerNumber.HasValue)
                        handoffName = ResolvePlayerNameUnsafe(step.HandoffToPlayerNumber.Value);
                }

                _sink.Submit(step.OutputFrame.Output);

                // Emit keystroke feed & timeline pulses using live custom Nicknames
                foreach (var p in players)
                {
                    if (!p.Enabled || !connectedByPlayer[p.PlayerNumber]) continue;
                    var summary = p.XInputSlot is >= 0 and <= 3 ? _cachedSlotSummaries[p.XInputSlot] : null;
                    var style = ControllerDetector.ResolveLabelStyle(ControllerLabelStyle.Auto, summary?.InferredBrand ?? ControllerBrandKind.Unknown);

                    var events = _keystrokeTracker.Sample(p.PlayerNumber, rawByPlayer[p.PlayerNumber], style, (long)nowMs, p.EffectiveName);
                    foreach (var ev in events)
                    {
                        _timelineQueue.Enqueue(new TimelinePulseItem(p.PlayerNumber, ev.DisplayKeycap, (long)nowMs));
                        if (overlayEnabled && showKeystrokes)
                        {
                            KeystrokeRaised?.Invoke(ev);
                        }
                    }
                }

                if (step.HandoffToPlayerNumber.HasValue && overlayEnabled)
                {
                    BatonHandoffRaised?.Invoke(step.HandoffToPlayerNumber.Value, handoffName ?? $"{step.HandoffToPlayerNumber.Value}P");
                }

                if (step.BlockedPassToast is not null && overlayEnabled)
                {
                    ToastRaised?.Invoke(new OverlayToastEvent(step.BlockedPassToast, OverlayToastTone.Warning, 1200));
                }

                if (step.VotesChanged && overlayEnabled)
                {
                    SpectatorVotesChanged?.Invoke(step.VoteGroups);
                }

                // Hardcore voting live bar + resolution flash
                if (step.HardcoreVote is { } hv)
                {
                    bool shouldPush = !wasHardcoreVoting ||
                                      lastHardcoreLockedCount != hv.LockedCount ||
                                      ((long)nowMs - lastHardcoreUiPushMs) >= 65;
                    wasHardcoreVoting = true;
                    if (shouldPush && overlayEnabled)
                    {
                        lastHardcoreLockedCount = hv.LockedCount;
                        lastHardcoreUiPushMs = (long)nowMs;
                        HardcoreVoteUpdated?.Invoke(hv);
                    }
                }
                else if (wasHardcoreVoting)
                {
                    wasHardcoreVoting = false;
                    lastHardcoreLockedCount = -1;
                    HardcoreVoteUpdated?.Invoke(null);
                }

                if (step.HardcoreOutcome is { } outcome && overlayEnabled)
                {
                    HardcoreVoteResolved?.Invoke(outcome);
                }

                // Haptic routing (Double pulse on handoff, 55ms confirm tick on lock-in, keepalive to defeat wireless/driver drop)
                RumbleState gameRumble;
                lock (_lock) { gameRumble = _latestGameRumble; }

                foreach (var p in players)
                {
                    if (!p.Enabled || !connectedByPlayer[p.PlayerNumber] || p.XInputSlot is < 0 or > 3)
                        continue;

                    RumbleState targetRumble;
                    if (step.HapticOverrides.TryGetValue(p.PlayerNumber, out var ovr) && ovr.HasValue)
                    {
                        targetRumble = ovr.Value;
                    }
                    else if (forwardGameRumble && (p.PlayerNumber == step.ActivePlayerNumber || mode == ControlMode.FreeMerge))
                    {
                        targetRumble = gameRumble;
                    }
                    else
                    {
                        targetRumble = RumbleState.Zero;
                    }

                    ApplyRumbleWithKeepalive(p.XInputSlot, targetRumble, (long)nowMs);
                }

                double workMs = (sw.ElapsedTicks - cycleStartTicks) * 1000.0 / Stopwatch.Frequency;
                smoothedLatencyMs = smoothedLatencyMs * 0.9 + Math.Max(0.1, workMs) * 0.1;

                PublishSnapshot(players, connectedByPlayer, rawByPlayer, step.OutputFrame,
                    step.ActivePlayerNumber, cfgCopy, smoothedLatencyMs, measuredHz,
                    step.AntiConsecutiveRemainingMs, step.HasValidInputSinceHandoff, step.VoteGroups, step.HardcoreVote, (long)nowMs);
            }

            cyclesInWindow++;
            if (nowMs - rateWindowStartMs >= 1000.0)
            {
                measuredHz = cyclesInWindow;
                cyclesInWindow = 0;
                rateWindowStartMs = (long)nowMs;
            }

            double elapsedCycleMs = (sw.ElapsedTicks - cycleStartTicks) * 1000.0 / Stopwatch.Frequency;
            double remainingMs = targetPeriodMs - elapsedCycleMs;
            if (remainingMs > 2.2)
                Thread.Sleep(2);
            else if (remainingMs > 0.5)
                Thread.Sleep(1);
            else
                Thread.Yield();
        }
    }

    private void PublishSnapshot(
        List<PlayerSlotConfig> players,
        Dictionary<int, bool> connectedByPlayer,
        Dictionary<int, GamepadState> rawByPlayer,
        MergedOutputFrame outputFrame,
        int activePlayer,
        MergerConfig cfg,
        double latencyMs,
        int sampleRateHz,
        int antiConsecRemMs,
        bool hasValidInput,
        IReadOnlyList<SpectatorVoteGroup> voteGroups,
        HardcoreVoteSnapshot? hardcoreVote,
        long nowMs)
    {
        while (_timelineQueue.TryDequeue(out var item))
            _timelineHistory.Add(item);

        _timelineHistory.RemoveAll(t => (nowMs - t.TimestampMs) > 6000);

        var playerCards = new List<PlayerTelemetry>(4);
        string activeName = $"{activePlayer}P";

        foreach (var p in players.OrderBy(x => x.PlayerNumber))
        {
            string effName = p.EffectiveName;
            if (p.PlayerNumber == activePlayer)
                activeName = effName;

            int slot = p.XInputSlot;
            bool conn = connectedByPlayer.GetValueOrDefault(p.PlayerNumber);
            var sum = (slot is >= 0 and <= 3) ? _cachedSlotSummaries[slot] : null;
            var bat = (slot is >= 0 and <= 3) ? _cachedBatteries[slot] : new ControllerBatteryInfo(ControllerBatteryKind.Disconnected, null, "--");
            var raw = rawByPlayer.GetValueOrDefault(p.PlayerNumber);
            var calibrated = InputMerger.Calibrate(raw, cfg.StickDeadzonePercent, cfg.TriggerThresholdPercent);
            var brand = sum?.InferredBrand ?? ControllerBrandKind.Unknown;
            var style = ControllerDetector.ResolveLabelStyle(ControllerLabelStyle.Auto, brand);

            playerCards.Add(new PlayerTelemetry(
                PlayerNumber: p.PlayerNumber,
                Nickname: effName,
                Enabled: p.Enabled,
                XInputSlot: slot,
                IsConnected: conn,
                ModelName: conn ? (sum?.InferredLabel ?? "XInput 手柄") : "未连接",
                Brand: brand,
                LabelStyle: style,
                LatencyMs: conn ? Math.Round(latencyMs + 0.4, 1) : 0.0,
                Battery: bat,
                HasControlToken: p.Enabled && p.PlayerNumber == activePlayer,
                CalibratedState: calibrated));
        }

        _latestSnapshot = new MergerUiSnapshot(
            Players: playerCards,
            VirtualOutput: outputFrame,
            ActivePlayerNumber: activePlayer,
            ActivePlayerName: activeName,
            Mode: cfg.Mode,
            VotingMode: cfg.VotingMode,
            VoteTrigger: cfg.VoteTrigger,
            LatencyMs: Math.Round(latencyMs, 2),
            SampleRateHz: sampleRateHz,
            IsMergingPaused: _mergingPaused,
            AntiConsecutivePass: cfg.AntiConsecutivePass,
            AntiConsecutiveRemainingMs: antiConsecRemMs,
            HasValidInputSinceHandoff: hasValidInput,
            VoteGroups: voteGroups,
            HardcoreVote: hardcoreVote,
            RecentTimelinePulses: _timelineHistory.ToList());
    }

    private void ApplyRumbleWithKeepalive(int slot, RumbleState target, long nowMs)
    {
        if (slot is < 0 or > 3 || slot == _sink.VirtualUserIndex) return;

        if (_lastSentRumble[slot] != target)
        {
            _lastSentRumble[slot] = target;
            _lastRumbleWriteMs[slot] = nowMs;
            _zeroConfirmRemaining[slot] = target == RumbleState.Zero ? 1 : 0;
            _reader.SetRumble(slot, target);
            return;
        }

        if (target != RumbleState.Zero && (nowMs - _lastRumbleWriteMs[slot]) >= 20)
        {
            _lastRumbleWriteMs[slot] = nowMs;
            _reader.SetRumble(slot, target);
            return;
        }

        if (target == RumbleState.Zero && _zeroConfirmRemaining[slot] > 0 && (nowMs - _lastRumbleWriteMs[slot]) >= 20)
        {
            _zeroConfirmRemaining[slot]--;
            _lastRumbleWriteMs[slot] = nowMs;
            _reader.SetRumble(slot, RumbleState.Zero);
        }
    }

    private void StopAllPhysicalRumble()
    {
        int? virt = _sink.VirtualUserIndex;
        for (int i = 0; i < 4; i++)
        {
            if (i == virt) continue;
            _lastSentRumble[i] = RumbleState.Zero;
            _zeroConfirmRemaining[i] = 0;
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
    }

    public void Dispose()
    {
        Stop();
        _sink.Dispose();
    }
}
