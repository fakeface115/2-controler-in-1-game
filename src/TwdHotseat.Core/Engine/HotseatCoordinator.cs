using TwdHotseat.Core.Models;

namespace TwdHotseat.Core.Engine;

public sealed record CoordinatorStepResult(
    int ActivePlayerNumber,
    MergedOutputFrame OutputFrame,
    IReadOnlyDictionary<int, RumbleState?> HapticOverrides,
    int? HandoffToPlayerNumber,
    string? BlockedPassToast,
    IReadOnlyList<SpectatorVoteGroup> VoteGroups,
    bool VotesChanged,
    int AntiConsecutiveRemainingMs,
    bool HasValidInputSinceHandoff,
    HardcoreVoteSnapshot? HardcoreVote = null,
    HardcoreVoteOutcome? HardcoreOutcome = null);

/// <summary>
/// Deterministic state machine for 1P-4P Baton Pass (LB+RB), Anti-Consecutive-Pass protection,
/// high-torque double-pulse haptic handoff, Story Hotseat Soft Spectator Voting,
/// and Hardcore Lock-In Voting (Input Lockout, No Regrets, Instant Early Resolution, Auto-Execute & Tie-Breaker).
/// </summary>
public sealed class HotseatCoordinator
{
    private enum HapticKind
    {
        BatonDoublePulse = 0,
        LockTick = 1,
        VoteOpenPulse = 2
    }

    private sealed class ActiveHapticState
    {
        public HapticKind Kind { get; init; }
        public int ElapsedMs { get; set; }
        public bool SkipNextAdvance { get; set; }
    }

    private static readonly GamepadButtons[] SoftVoteButtons =
    [
        GamepadButtons.A,
        GamepadButtons.B,
        GamepadButtons.X,
        GamepadButtons.Y,
        GamepadButtons.DPadUp,
        GamepadButtons.DPadDown,
        GamepadButtons.DPadLeft,
        GamepadButtons.DPadRight
    ];

    private static readonly GamepadButtons[] HardcoreFaceButtons =
    [
        GamepadButtons.A,
        GamepadButtons.B,
        GamepadButtons.X,
        GamepadButtons.Y
    ];

    private static readonly GamepadButtons[] HardcoreFaceAndDPadButtons =
    [
        GamepadButtons.A,
        GamepadButtons.B,
        GamepadButtons.X,
        GamepadButtons.Y,
        GamepadButtons.DPadUp,
        GamepadButtons.DPadDown,
        GamepadButtons.DPadLeft,
        GamepadButtons.DPadRight
    ];

    private readonly Func<int, int> _tieRandom;
    private MergerConfig _config;
    private int _activePlayerNumber = 1;
    private int _tokenHeldMs;
    private bool _hasValidInputSinceHandoff = true;
    private bool _waitingForComboReleaseAfterHandoff;

    private readonly Dictionary<int, ActiveHapticState> _activeHaptics = [];
    private readonly Dictionary<int, GamepadState> _prevCalibrated = [];
    private readonly Dictionary<int, string> _spectatorVotes = [];
    private readonly Dictionary<int, long> _spectatorLastVoteMs = [];
    private long _lastAnyVoteMs;
    private long _totalElapsedMs;
    private long _lastBlockedToastMs = -10000;

    // Hardcore Voting State
    private bool _hardcoreVotingActive;
    private int _voteElapsedMs;
    private int _voteDurationMs = 3000;
    private int _expectedVotersCount;
    private int? _voteInitiatorPlayerNumber;
    private List<int> _currentVoterPool = [];
    private long _lastVoteEndedMs = -10000;
    private long _lastVoteDeniedToastMs = -10000;
    private readonly Dictionary<int, long> _lastSpectatorVoteTriggerMs = [];
    private readonly Dictionary<int, GamepadButtons> _lockedVotes = [];
    private readonly Dictionary<int, GamepadButtons> _heldAtVoteStart = [];
    private readonly Dictionary<int, int> _viewHoldMs = [];
    private readonly Dictionary<int, bool> _viewHoldLatched = [];
    private readonly HashSet<int> _suppressBackStartUntilRelease = [];
    private bool _uiTriggerVoteRequested;
    private bool _uiCancelVoteRequested;
    private HardcoreVoteOutcome? _deferredUiOutcome;
    private IReadOnlySet<int>? _lastConnectedPlayers;

    // Auto-execute virtual pulse after Hardcore Vote resolution
    private GamepadButtons? _pendingInjectedButton;
    private int _pendingInjectRemainingMs;

    public HotseatCoordinator(MergerConfig config, Func<int, int>? tieBreakerNext = null)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _tieRandom = tieBreakerNext ?? (count => Random.Shared.Next(count));
        EnsureValidActivePlayer();
    }

    public int ActivePlayerNumber => _activePlayerNumber;
    public bool IsHardcoreVotingActive => _hardcoreVotingActive;

    public void UpdateConfig(MergerConfig config)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        EnsureValidActivePlayer();

        if (_config.Mode != ControlMode.StoryHotseat || _config.VotingMode != VotingMode.SoftSuggestion)
        {
            _spectatorVotes.Clear();
        }

        if (_hardcoreVotingActive && (_config.Mode != ControlMode.StoryHotseat || _config.VotingMode != VotingMode.HardcoreLockIn))
        {
            CancelHardcoreVoteInternal(fromUi: true);
        }
    }

    public int? TriggerManualBatonPassFromUi()
    {
        if (_hardcoreVotingActive) return null;
        var passable = GetPassablePlayerNumbers(GetEnabledPlayerNumbers(), _lastConnectedPlayers);
        if (passable.Count <= 1) return null;
        return AdvanceTokenToNext(passable, bypassProtection: true, insideStep: false);
    }

    public void TriggerTestHapticsFromUi()
    {
        foreach (int p in GetEnabledPlayerNumbers())
        {
            EnqueueHaptic(p, HapticKind.BatonDoublePulse, insideStep: false);
        }
    }

    public bool TriggerHardcoreVoteFromUi()
    {
        if (_config.Mode != ControlMode.StoryHotseat || _config.VotingMode != VotingMode.HardcoreLockIn)
            return false;

        if (_hardcoreVotingActive)
        {
            _uiCancelVoteRequested = true;
            return true;
        }

        _uiTriggerVoteRequested = true;
        return true;
    }

    public CoordinatorStepResult Step(
        IReadOnlyDictionary<int, GamepadState> rawStatesByPlayer,
        int elapsedMs,
        IReadOnlySet<int>? connectedPlayers = null)
    {
        if (elapsedMs < 0) elapsedMs = 0;
        _totalElapsedMs += elapsedMs;
        _tokenHeldMs += elapsedMs;

        _lastConnectedPlayers = connectedPlayers;
        var enabled = GetEnabledPlayerNumbers();
        var passable = GetPassablePlayerNumbers(enabled, connectedPlayers);
        EnsureValidActivePlayer(passable);

        // 1. Calibrate all enabled players
        var calibrated = new Dictionary<int, GamepadState>(4);
        foreach (int p in enabled)
        {
            rawStatesByPlayer.TryGetValue(p, out var raw);
            calibrated[p] = InputMerger.Calibrate(raw, _config.StickDeadzonePercent, _config.TriggerThresholdPercent);
        }

        // Release Back/Start trigger suppression once player lets go
        foreach (int p in enabled)
        {
            if (_suppressBackStartUntilRelease.Contains(p) &&
                !calibrated[p].HasButton(GamepadButtons.Back) &&
                !calibrated[p].HasButton(GamepadButtons.Start))
            {
                _suppressBackStartUntilRelease.Remove(p);
            }
        }

        HardcoreVoteOutcome? outcome = _deferredUiOutcome;
        _deferredUiOutcome = null;

        int? handoffTo = null;
        string? blockedToast = null;

        // 2. Step Hardcore Voting trigger / state machine (only in StoryHotseat + HardcoreLockIn)
        if (_config.Mode == ControlMode.StoryHotseat && _config.VotingMode == VotingMode.HardcoreLockIn)
        {
            if (outcome is null)
            {
                outcome = StepHardcoreVoting(enabled, calibrated, elapsedMs, connectedPlayers, out var voteBlockedToast);
                if (voteBlockedToast is not null)
                    blockedToast = voteBlockedToast;
            }
        }
        else
        {
            _uiTriggerVoteRequested = false;
            _uiCancelVoteRequested = false;
            _viewHoldMs.Clear();
            _viewHoldLatched.Clear();
        }

        // 3. Baton Pass & Soft Voting only operate when NOT locked by an active Hardcore Vote
        calibrated.TryGetValue(_activePlayerNumber, out var activeCur);
        _prevCalibrated.TryGetValue(_activePlayerNumber, out var activePrev);

        if (!_hardcoreVotingActive && _pendingInjectRemainingMs <= 0)
        {
            bool comboHeldNow = activeCur.HasButton(GamepadButtons.LeftShoulder | GamepadButtons.RightShoulder);
            bool comboHeldPrev = activePrev.HasButton(GamepadButtons.LeftShoulder | GamepadButtons.RightShoulder);

            if (_waitingForComboReleaseAfterHandoff)
            {
                if (!activeCur.HasButton(GamepadButtons.LeftShoulder) && !activeCur.HasButton(GamepadButtons.RightShoulder))
                    _waitingForComboReleaseAfterHandoff = false;
            }
            else if (!_hasValidInputSinceHandoff)
            {
                var nonPassButtons = activeCur.Buttons & ~(GamepadButtons.LeftShoulder | GamepadButtons.RightShoulder);
                if (nonPassButtons != 0 ||
                    activeCur.LeftThumbX != 0 || activeCur.LeftThumbY != 0 ||
                    activeCur.RightThumbX != 0 || activeCur.RightThumbY != 0 ||
                    activeCur.LeftTrigger > 0 || activeCur.RightTrigger > 0)
                {
                    _hasValidInputSinceHandoff = true;
                }
            }

            if (comboHeldNow && !comboHeldPrev && passable.Count > 1)
            {
                if (!_config.AntiConsecutivePass || (_tokenHeldMs >= _config.BatonCooldownMs && _hasValidInputSinceHandoff))
                {
                    handoffTo = AdvanceTokenToNext(passable, bypassProtection: false, insideStep: true);
                    calibrated[_activePlayerNumber] = activeCur.WithButton(GamepadButtons.LeftShoulder | GamepadButtons.RightShoulder, false);
                }
                else if (_totalElapsedMs - _lastBlockedToastMs >= 900)
                {
                    _lastBlockedToastMs = _totalElapsedMs;
                    if (_tokenHeldMs < _config.BatonCooldownMs)
                    {
                        double rem = (_config.BatonCooldownMs - _tokenHeldMs) / 1000.0;
                        blockedToast = $"防连丢保护: {rem:0.0}s 后可交棒";
                    }
                    else
                    {
                        blockedToast = "防连丢保护: 请先操作一下再交棒";
                    }
                }
            }
        }

        calibrated.TryGetValue(_activePlayerNumber, out activeCur);
        _prevCalibrated.TryGetValue(_activePlayerNumber, out activePrev);

        // 4. Soft Spectator Voting (only in StoryHotseat + SoftSuggestion)
        bool votesChanged = StepSoftSpectatorVoting(enabled, calibrated, activeCur, activePrev);

        // 5. Merge virtual output
        bool justStartedPulse = outcome is { WinningButton: not null };
        if (!justStartedPulse && _pendingInjectRemainingMs > 0)
        {
            _pendingInjectRemainingMs -= elapsedMs;
            if (_pendingInjectRemainingMs <= 0)
            {
                _pendingInjectRemainingMs = 0;
                _pendingInjectedButton = null;
            }
        }

        MergedOutputFrame merged;
        if (_hardcoreVotingActive)
        {
            // Strict Input Lockout while Hardcore Voting window is active
            merged = new MergedOutputFrame(
                GamepadState.Neutral,
                new OutputProvenance(null, null, null, null, new Dictionary<GamepadButtons, int>()));
        }
        else if (_pendingInjectRemainingMs > 0 && _pendingInjectedButton is GamepadButtons winBtn)
        {
            // Auto-Execute winning button pulse cleanly before returning control
            merged = new MergedOutputFrame(
                GamepadState.Neutral.WithButton(winBtn, true),
                new OutputProvenance(null, null, null, null, new Dictionary<GamepadButtons, int>
                {
                    [winBtn] = _activePlayerNumber
                }));
        }
        else
        {
            // Strip suppressed vote-trigger keys so View/Start doesn't leak into the game upon release
            var sanitized = new Dictionary<int, GamepadState>(calibrated.Count);
            foreach (var kv in calibrated)
            {
                var st = kv.Value;
                if (_suppressBackStartUntilRelease.Contains(kv.Key))
                    st = st.WithButton(GamepadButtons.Back | GamepadButtons.Start, false);
                sanitized[kv.Key] = st;
            }

            merged = InputMerger.Merge(_config.Mode, _activePlayerNumber, sanitized, enabled);
            if (handoffTo.HasValue)
            {
                merged = merged with
                {
                    Output = merged.Output.WithButton(GamepadButtons.LeftShoulder | GamepadButtons.RightShoulder, false)
                };
            }
        }

        // 6. Step independent per-player haptics (Baton double-pulse + Vote lock-in tick)
        var haptics = StepHaptics(elapsedMs);

        // 7. Save previous calibrated states
        foreach (int p in enabled)
        {
            _prevCalibrated[p] = calibrated[p];
        }

        int cooldownRem = _config.AntiConsecutivePass
            ? Math.Max(0, _config.BatonCooldownMs - _tokenHeldMs)
            : 0;

        HardcoreVoteSnapshot? hardcoreSnap = null;
        if (_hardcoreVotingActive)
        {
            var pendingNums = _currentVoterPool.Where(p => !_lockedVotes.ContainsKey(p)).ToList();
            var pendingNames = pendingNums.Select(GetPlayerDisplayName).ToList();
            string? initiatorName = _voteInitiatorPlayerNumber is int initP && initP > 0
                ? GetPlayerDisplayName(initP)
                : null;

            hardcoreSnap = new HardcoreVoteSnapshot(
                IsVoting: true,
                RemainingMs: _voteDurationMs <= 0 ? 0 : Math.Max(0, _voteDurationMs - _voteElapsedMs),
                TotalMs: _voteDurationMs,
                LockedGroups: BuildHardcoreVoteGroups(),
                LockedCount: _lockedVotes.Count,
                ExpectedVotersCount: _expectedVotersCount,
                InitiatorPlayerNumber: _voteInitiatorPlayerNumber,
                InitiatorName: initiatorName,
                PendingVoterNumbers: pendingNums,
                PendingVoterNames: pendingNames);
        }

        return new CoordinatorStepResult(
            ActivePlayerNumber: _activePlayerNumber,
            OutputFrame: merged,
            HapticOverrides: haptics,
            HandoffToPlayerNumber: handoffTo,
            BlockedPassToast: blockedToast,
            VoteGroups: BuildSoftVoteGroups(),
            VotesChanged: votesChanged,
            AntiConsecutiveRemainingMs: cooldownRem,
            HasValidInputSinceHandoff: _hasValidInputSinceHandoff,
            HardcoreVote: hardcoreSnap,
            HardcoreOutcome: outcome);
    }

    private HardcoreVoteOutcome? StepHardcoreVoting(
        List<int> enabled,
        Dictionary<int, GamepadState> calibrated,
        int elapsedMs,
        IReadOnlySet<int>? connectedPlayers,
        out string? blockedToast)
    {
        blockedToast = null;

        if (_uiCancelVoteRequested)
        {
            _uiCancelVoteRequested = false;
            if (_hardcoreVotingActive)
                return CancelHardcoreVoteInternal(fromUi: true);
        }

        // Determine expected voter pool (if hardware connection info is provided, don't stall on unplugged enabled slots)
        var voters = (connectedPlayers is not null && connectedPlayers.Count > 0)
            ? enabled.Where(p => connectedPlayers.Contains(p)).ToList()
            : enabled;
        if (voters.Count == 0) voters = enabled;
        _currentVoterPool = voters;
        _expectedVotersCount = voters.Count;

        if (!_hardcoreVotingActive)
        {
            if (_pendingInjectRemainingMs > 0)
                return null;

            bool uiTriggered = _uiTriggerVoteRequested;
            _uiTriggerVoteRequested = false;

            int? triggerPlayer = uiTriggered ? 0 : DetectVoteTrigger(enabled, calibrated, elapsedMs);
            if (triggerPlayer.HasValue)
            {
                if (!uiTriggered && triggerPlayer.Value != _activePlayerNumber)
                {
                    if (_config.VoteTriggerPermission == VoteTriggerPermission.ActivePlayerOnly)
                    {
                        if (_totalElapsedMs - _lastVoteDeniedToastMs >= 1500)
                        {
                            _lastVoteDeniedToastMs = _totalElapsedMs;
                            blockedToast = $"仅当前控场 ({GetPlayerDisplayName(_activePlayerNumber)}) 可发起投票";
                        }
                        return null;
                    }

                    int cooldownMs = Math.Max(0, _config.SpectatorVoteCooldownMs);
                    if (cooldownMs > 0 &&
                        _lastSpectatorVoteTriggerMs.TryGetValue(triggerPlayer.Value, out long lastSpecMs) &&
                        (_totalElapsedMs - lastSpecMs) < cooldownMs)
                    {
                        if (_totalElapsedMs - _lastVoteDeniedToastMs >= 1200)
                        {
                            _lastVoteDeniedToastMs = _totalElapsedMs;
                            double remSec = (cooldownMs - (_totalElapsedMs - lastSpecMs)) / 1000.0;
                            blockedToast = $"{GetPlayerDisplayName(triggerPlayer.Value)} 发起投票冷却中 ({remSec:0.0}s)";
                        }
                        return null;
                    }
                }

                if (uiTriggered || (_totalElapsedMs - _lastVoteEndedMs) >= 400)
                {
                    if (!uiTriggered && triggerPlayer.Value != _activePlayerNumber)
                    {
                        _lastSpectatorVoteTriggerMs[triggerPlayer.Value] = _totalElapsedMs;
                    }
                    BeginHardcoreVote(enabled, calibrated, triggerPlayer.Value);
                }
            }
            return null;
        }

        // Already voting: allow manual re-trigger cancel after 350ms safety guard
        // Only the active player or the vote initiator can cancel an ongoing vote.
        _voteElapsedMs += elapsedMs;
        if (_voteElapsedMs >= 350)
        {
            int? cancelPlayer = DetectVoteTrigger(enabled, calibrated, elapsedMs);
            if (cancelPlayer.HasValue)
            {
                bool canCancel = cancelPlayer.Value == _activePlayerNumber ||
                                 (_voteInitiatorPlayerNumber.HasValue && cancelPlayer.Value == _voteInitiatorPlayerNumber.Value);
                if (canCancel)
                {
                    if (cancelPlayer.Value > 0)
                        _suppressBackStartUntilRelease.Add(cancelPlayer.Value);
                    return CancelHardcoreVoteInternal(fromUi: false);
                }
            }
        }

        // Collect strictly first-press Lock-In votes (No Regrets)
        var candidates = _config.AllowDPadVote ? HardcoreFaceAndDPadButtons : HardcoreFaceButtons;
        foreach (int p in enabled)
        {
            calibrated.TryGetValue(p, out var cur);
            _prevCalibrated.TryGetValue(p, out var prev);

            // Clear buttons that were held prior to voting once released
            if (_heldAtVoteStart.TryGetValue(p, out var held))
            {
                _heldAtVoteStart[p] = held & cur.Buttons;
            }

            // Strict First-Press Lock: once recorded, ignore all subsequent inputs from this player
            if (_lockedVotes.ContainsKey(p))
                continue;

            // Opening grace window against trigger-frame residual button noise
            if (_voteElapsedMs < _config.VoteStartGraceMs)
                continue;

            var stillHeldFromStart = _heldAtVoteStart.GetValueOrDefault(p);
            foreach (var btn in candidates)
            {
                bool rising = cur.HasButton(btn) && !prev.HasButton(btn);
                bool wasPreHeld = (stillHeldFromStart & btn) != 0;
                if (rising && !wasPreHeld)
                {
                    _lockedVotes[p] = btn;
                    if (_config.VoteLockHaptic)
                    {
                        EnqueueHaptic(p, HapticKind.LockTick, insideStep: true);
                    }
                    break;
                }
            }
        }

        // Instant Early Resolution when ALL expected players have locked in (or timeout when timed)
        bool allLocked = voters.Count > 0 && voters.All(p => _lockedVotes.ContainsKey(p));
        bool timedOut = _voteDurationMs > 0 && _voteElapsedMs >= _voteDurationMs;
        if (allLocked || timedOut)
        {
            return ResolveHardcoreVote(enabled, calibrated);
        }

        return null;
    }

    private int? DetectVoteTrigger(List<int> enabled, Dictionary<int, GamepadState> calibrated, int elapsedMs)
    {
        foreach (int p in enabled)
        {
            calibrated.TryGetValue(p, out var cur);
            _prevCalibrated.TryGetValue(p, out var prev);

            switch (_config.VoteTrigger)
            {
                case VoteTriggerKind.ViewPlusStart:
                    if (cur.HasButton(GamepadButtons.Back | GamepadButtons.Start) &&
                        !prev.HasButton(GamepadButtons.Back | GamepadButtons.Start))
                    {
                        return p;
                    }
                    break;

                case VoteTriggerKind.ViewSingle:
                    if (cur.HasButton(GamepadButtons.Back) && !prev.HasButton(GamepadButtons.Back))
                    {
                        return p;
                    }
                    break;

                case VoteTriggerKind.ViewHold:
                    if (cur.HasButton(GamepadButtons.Back))
                    {
                        int held = _viewHoldMs.GetValueOrDefault(p) + elapsedMs;
                        _viewHoldMs[p] = held;
                        if (held >= 250 && !_viewHoldLatched.GetValueOrDefault(p))
                        {
                            _viewHoldLatched[p] = true;
                            return p;
                        }
                    }
                    else
                    {
                        _viewHoldMs[p] = 0;
                        _viewHoldLatched[p] = false;
                    }
                    break;
            }
        }
        return null;
    }

    private void BeginHardcoreVote(List<int> enabled, Dictionary<int, GamepadState> calibrated, int triggerPlayer)
    {
        _hardcoreVotingActive = true;
        _voteElapsedMs = 0;
        _voteInitiatorPlayerNumber = triggerPlayer > 0 ? triggerPlayer : null;
        _voteDurationMs = _config.HardcoreVoteDurationMs <= 0
            ? 0
            : Math.Clamp(_config.HardcoreVoteDurationMs, 2000, 5000);
        _lockedVotes.Clear();
        _heldAtVoteStart.Clear();
        _spectatorVotes.Clear();

        foreach (int p in enabled)
        {
            _heldAtVoteStart[p] = calibrated.GetValueOrDefault(p).Buttons;
            if (_config.VoteOpenHaptic)
            {
                EnqueueHaptic(p, HapticKind.VoteOpenPulse, insideStep: true);
            }
        }

        if (triggerPlayer > 0)
        {
            _suppressBackStartUntilRelease.Add(triggerPlayer);
        }
    }

    private HardcoreVoteOutcome ResolveHardcoreVote(List<int> enabled, Dictionary<int, GamepadState> calibrated)
    {
        _hardcoreVotingActive = false;
        _voteInitiatorPlayerNumber = null;
        _lastVoteEndedMs = _totalElapsedMs;
        MarkAnyHeldBackStartSuppressed(enabled, calibrated);

        if (_lockedVotes.Count == 0)
        {
            return new HardcoreVoteOutcome(null, null, WasTieBreaker: false, ZeroVotes: true, Cancelled: false);
        }

        var counts = new Dictionary<GamepadButtons, int>();
        foreach (var btn in _lockedVotes.Values)
        {
            counts[btn] = counts.GetValueOrDefault(btn) + 1;
        }

        int maxVotes = counts.Values.Max();
        var topButtons = counts.Where(kv => kv.Value == maxVotes).Select(kv => kv.Key).ToList();

        GamepadButtons winner;
        bool wasTie = false;

        if (topButtons.Count == 1)
        {
            winner = topButtons[0];
        }
        else if (_config.TieBreakerRule == VoteTieBreakerRule.ActivePlayerWins &&
                 _lockedVotes.TryGetValue(_activePlayerNumber, out var activeChoice) &&
                 topButtons.Contains(activeChoice))
        {
            winner = activeChoice;
            wasTie = false;
        }
        else
        {
            int pick = topButtons.Count > 1 ? Math.Clamp(_tieRandom(topButtons.Count), 0, topButtons.Count - 1) : 0;
            winner = topButtons[pick];
            wasTie = true;
        }

        _pendingInjectedButton = winner;
        _pendingInjectRemainingMs = Math.Clamp(_config.VoteExecutePulseMs, 80, 150);
        _lockedVotes.Clear();
        _heldAtVoteStart.Clear();

        return new HardcoreVoteOutcome(
            winner,
            FormatVoteButton(winner),
            WasTieBreaker: wasTie,
            ZeroVotes: false,
            Cancelled: false);
    }

    private HardcoreVoteOutcome CancelHardcoreVoteInternal(bool fromUi)
    {
        _hardcoreVotingActive = false;
        _voteInitiatorPlayerNumber = null;
        _lastVoteEndedMs = _totalElapsedMs;
        _lockedVotes.Clear();
        _heldAtVoteStart.Clear();
        _pendingInjectedButton = null;
        _pendingInjectRemainingMs = 0;

        var outcome = new HardcoreVoteOutcome(null, null, WasTieBreaker: false, ZeroVotes: false, Cancelled: true);
        if (fromUi)
        {
            // Also keep immediate cancellation clean if triggered outside Step()
            _uiCancelVoteRequested = false;
        }
        return outcome;
    }

    private void MarkAnyHeldBackStartSuppressed(List<int> enabled, Dictionary<int, GamepadState> calibrated)
    {
        foreach (int p in enabled)
        {
            if (calibrated.TryGetValue(p, out var st) &&
                (st.HasButton(GamepadButtons.Back) || st.HasButton(GamepadButtons.Start)))
            {
                _suppressBackStartUntilRelease.Add(p);
            }
        }
    }

    private bool StepSoftSpectatorVoting(
        List<int> enabled,
        Dictionary<int, GamepadState> calibrated,
        GamepadState activeCur,
        GamepadState activePrev)
    {
        if (_config.Mode != ControlMode.StoryHotseat || _config.VotingMode != VotingMode.SoftSuggestion)
        {
            if (_spectatorVotes.Count > 0)
            {
                _spectatorVotes.Clear();
                return true;
            }
            return false;
        }

        bool changed = false;

        // Auto-clear immediately if active player presses any face button (A/B/X/Y) on KeyDown
        bool activePressedFace =
            (activeCur.HasButton(GamepadButtons.A) && !activePrev.HasButton(GamepadButtons.A)) ||
            (activeCur.HasButton(GamepadButtons.B) && !activePrev.HasButton(GamepadButtons.B)) ||
            (activeCur.HasButton(GamepadButtons.X) && !activePrev.HasButton(GamepadButtons.X)) ||
            (activeCur.HasButton(GamepadButtons.Y) && !activePrev.HasButton(GamepadButtons.Y));

        if (activePressedFace && _spectatorVotes.Count > 0)
        {
            _spectatorVotes.Clear();
            return true;
        }

        // Detect spectator vote KeyDown with 200ms debounce
        foreach (int p in enabled)
        {
            if (p == _activePlayerNumber) continue;
            calibrated.TryGetValue(p, out var cur);
            _prevCalibrated.TryGetValue(p, out var prev);

            foreach (var btn in SoftVoteButtons)
            {
                if (cur.HasButton(btn) && !prev.HasButton(btn))
                {
                    if (_spectatorLastVoteMs.TryGetValue(p, out long lastMs) && (_totalElapsedMs - lastMs) < 200)
                        break;

                    _spectatorLastVoteMs[p] = _totalElapsedMs;
                    string label = FormatVoteButton(btn);
                    if (!_spectatorVotes.TryGetValue(p, out var prevLabel) || prevLabel != label)
                    {
                        _spectatorVotes[p] = label;
                        changed = true;
                    }
                    _lastAnyVoteMs = _totalElapsedMs;
                    break;
                }
            }
        }

        // Expire after 5 seconds (5000ms) of inactivity
        if (_spectatorVotes.Count > 0 && (_totalElapsedMs - _lastAnyVoteMs) >= 5000)
        {
            _spectatorVotes.Clear();
            changed = true;
        }

        return changed;
    }

    private void EnqueueHaptic(int playerNumber, HapticKind kind, bool insideStep)
    {
        _activeHaptics[playerNumber] = new ActiveHapticState
        {
            Kind = kind,
            ElapsedMs = 0,
            SkipNextAdvance = insideStep
        };
    }

    private Dictionary<int, RumbleState?> StepHaptics(int elapsedMs)
    {
        var dict = new Dictionary<int, RumbleState?>();
        if (_activeHaptics.Count == 0)
            return dict;

        var finished = new List<int>();
        foreach (var (playerNum, st) in _activeHaptics)
        {
            if (st.SkipNextAdvance)
                st.SkipNextAdvance = false;
            else
                st.ElapsedMs += elapsedMs;

            RumbleState pulse;
            if (st.Kind == HapticKind.BatonDoublePulse)
            {
                // Full-power unmistakable double tap: 200ms ON -> 90ms OFF -> 200ms ON
                if (st.ElapsedMs < 200)
                    pulse = new RumbleState(255, 255);
                else if (st.ElapsedMs < 290)
                    pulse = RumbleState.Zero;
                else if (st.ElapsedMs < 490)
                    pulse = new RumbleState(255, 255);
                else
                {
                    dict[playerNum] = RumbleState.Zero;
                    finished.Add(playerNum);
                    continue;
                }
            }
            else if (st.Kind == HapticKind.VoteOpenPulse)
            {
                // Strong all-voter alert pulse when Hardcore Voting opens: 250ms full torque
                if (st.ElapsedMs < 250)
                    pulse = new RumbleState(255, 255);
                else
                {
                    dict[playerNum] = RumbleState.Zero;
                    finished.Add(playerNum);
                    continue;
                }
            }
            else
            {
                // Crisp Lock-In confirmation pulse: 120ms full torque
                if (st.ElapsedMs < 120)
                    pulse = new RumbleState(255, 255);
                else
                {
                    dict[playerNum] = RumbleState.Zero;
                    finished.Add(playerNum);
                    continue;
                }
            }

            dict[playerNum] = pulse;
        }

        foreach (int p in finished)
            _activeHaptics.Remove(p);

        return dict;
    }

    private int AdvanceTokenToNext(List<int> enabled, bool bypassProtection, bool insideStep)
    {
        int idx = enabled.IndexOf(_activePlayerNumber);
        int nextIdx = idx >= 0 ? (idx + 1) % enabled.Count : 0;
        _activePlayerNumber = enabled[nextIdx];

        _tokenHeldMs = 0;
        _hasValidInputSinceHandoff = false;
        _waitingForComboReleaseAfterHandoff = !bypassProtection;

        if (_config.HapticHandoff)
        {
            EnqueueHaptic(_activePlayerNumber, HapticKind.BatonDoublePulse, insideStep);
        }

        _spectatorVotes.Remove(_activePlayerNumber);
        return _activePlayerNumber;
    }

    private void EnsureValidActivePlayer(IReadOnlyList<int>? passableOverride = null)
    {
        var candidates = passableOverride ?? GetPassablePlayerNumbers(GetEnabledPlayerNumbers(), _lastConnectedPlayers);
        if (candidates.Count == 0)
        {
            _activePlayerNumber = 1;
            return;
        }

        if (!candidates.Contains(_activePlayerNumber))
            _activePlayerNumber = candidates[0];
    }

    private static List<int> GetPassablePlayerNumbers(List<int> enabled, IReadOnlySet<int>? connectedPlayers)
    {
        if (connectedPlayers is null || connectedPlayers.Count == 0)
            return enabled;

        var connectedEnabled = enabled.Where(p => connectedPlayers.Contains(p)).ToList();
        return connectedEnabled.Count > 0 ? connectedEnabled : enabled;
    }

    private List<int> GetEnabledPlayerNumbers()
    {
        return _config.Players
            .Where(p => p.Enabled)
            .Select(p => p.PlayerNumber)
            .OrderBy(n => n)
            .ToList();
    }

    private string GetPlayerDisplayName(int playerNumber)
    {
        var slot = _config.Players.FirstOrDefault(p => p.PlayerNumber == playerNumber);
        return slot?.EffectiveName ?? $"{playerNumber}P";
    }

    private IReadOnlyList<SpectatorVoteGroup> BuildSoftVoteGroups()
    {
        if (_spectatorVotes.Count == 0)
            return [];

        string[] order = ["A", "B", "X", "Y", "↑", "↓", "←", "→"];
        var groups = new List<SpectatorVoteGroup>();

        foreach (string key in order)
        {
            var voters = _spectatorVotes
                .Where(kv => kv.Value == key)
                .Select(kv => kv.Key)
                .OrderBy(n => n)
                .ToList();

            if (voters.Count > 0)
            {
                var names = voters.Select(GetPlayerDisplayName).ToList();
                groups.Add(new SpectatorVoteGroup(key, voters, names));
            }
        }

        return groups;
    }

    private IReadOnlyList<SpectatorVoteGroup> BuildHardcoreVoteGroups()
    {
        if (_lockedVotes.Count == 0)
            return [];

        string[] order = ["A", "B", "X", "Y", "↑", "↓", "←", "→"];
        var groups = new List<SpectatorVoteGroup>();

        foreach (string key in order)
        {
            var voters = _lockedVotes
                .Where(kv => FormatVoteButton(kv.Value) == key)
                .Select(kv => kv.Key)
                .OrderBy(n => n)
                .ToList();

            if (voters.Count > 0)
            {
                var names = voters.Select(GetPlayerDisplayName).ToList();
                groups.Add(new SpectatorVoteGroup(key, voters, names));
            }
        }

        return groups;
    }

    private static string FormatVoteButton(GamepadButtons btn) => btn switch
    {
        GamepadButtons.DPadUp => "↑",
        GamepadButtons.DPadDown => "↓",
        GamepadButtons.DPadLeft => "←",
        GamepadButtons.DPadRight => "→",
        _ => btn.ToString()
    };
}
