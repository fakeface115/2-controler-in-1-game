using System.Numerics;
using TwdHotseat.Core.Models;

namespace TwdHotseat.Core.Engine;

public sealed record EngineStepResult(
    GamepadState VirtualOutput,
    FocusAction FocusAction,
    RumbleState? P1OverrideRumble,
    RumbleState? P2OverrideRumble,
    bool ForwardGameRumbleToP1,
    bool ForwardGameRumbleToP2,
    HotseatSnapshot Snapshot);

/// <summary>
/// Deterministic state machine managing Turn-Based exploration, QTE Mode B split control,
/// custom remapping, N-player Blind Voting (controllers + web voters), and tactile handoff feedback.
/// </summary>
public sealed class HotseatEngine
{
    private sealed class WebVoterState
    {
        public string VoterId { get; }
        public string DisplayName { get; set; }
        public int JoinOrder { get; }
        public DateTimeOffset LastSeenUtc { get; set; }

        public WebVoterState(string voterId, string displayName, int joinOrder, DateTimeOffset lastSeenUtc)
        {
            VoterId = voterId;
            DisplayName = displayName;
            JoinOrder = joinOrder;
            LastSeenUtc = lastSeenUtc;
        }
    }

    private sealed class ControllerTriggerTracker
    {
        public GamepadState PrevState;
        public int SingleVoteHoldMs;
        public bool SingleVoteSuppressed;
    }

    private readonly Func<int, int> _randomNext;
    private readonly Func<DateTimeOffset> _utcNow;

    private HotseatConfig _config;
    private PlayMode _mode;
    private PlayerId _activeCaptain = PlayerId.P1;
    private bool _modeBHalvesSwapped;
    private int _tieBreakerRotationIndex;

    private VotePhase _votePhase = VotePhase.Idle;
    private VoteChoice? _p1Vote;
    private VoteChoice? _p2Vote;
    private readonly Dictionary<string, VoteChoice> _extraVotes = [];
    private readonly Dictionary<string, VoteChoice> _webVotes = [];
    private readonly Dictionary<string, WebVoterState> _webVoters = [];
    private int _nextWebJoinOrder;

    private VoteChoice? _winningChoice;
    private bool _wasTie;
    private PlayerId? _tieResolvedBy;
    private string? _tieResolvedByName;
    private bool _focusStolenForVote;
    private int _phaseElapsedMs;

    private int _completedVotes;
    private int _votesSinceRotate;
    private int _explorationElapsedMs;
    private string _statusMessage = "就绪：玩家 1 主控";

    private int _p1HandoffBuzzMs;
    private int _p2HandoffBuzzMs;

    private readonly ControllerTriggerTracker _p1Tracker = new();
    private readonly ControllerTriggerTracker _p2Tracker = new();
    private readonly Dictionary<string, ControllerTriggerTracker> _extraTrackers = [];

    public HotseatEngine(
        HotseatConfig config,
        Func<int, int>? randomNext = null,
        Func<DateTimeOffset>? utcNow = null)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _randomNext = randomNext ?? Random.Shared.Next;
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        _mode = config.InitialMode;
        _modeBHalvesSwapped = config.SwapModeBHalves;
        RefreshDefaultStatus();
    }

    public HotseatConfig Config => _config;

    public void UpdateConfig(HotseatConfig newConfig)
    {
        _config = newConfig ?? throw new ArgumentNullException(nameof(newConfig));
        RefreshDefaultStatus();
    }

    public void SetMode(PlayMode mode)
    {
        if (_mode == mode) return;
        _mode = mode;
        _explorationElapsedMs = 0;
        TriggerBuzz(PlayerId.P1, 130);
        TriggerBuzz(PlayerId.P2, 130);
        RefreshDefaultStatus();
    }

    public void ToggleQteModeB()
    {
        SetMode(_mode == PlayMode.QteSplitModeB ? PlayMode.TurnBased : PlayMode.QteSplitModeB);
    }

    public void SwitchTurnOrSwapHalves()
    {
        if (_mode == PlayMode.QteSplitModeB)
        {
            _modeBHalvesSwapped = !_modeBHalvesSwapped;
            TriggerBuzz(PlayerId.P1, 160);
            TriggerBuzz(PlayerId.P2, 160);
            RefreshDefaultStatus();
            return;
        }

        _activeCaptain = _activeCaptain == PlayerId.P1 ? PlayerId.P2 : PlayerId.P1;
        _explorationElapsedMs = 0;
        _votesSinceRotate = 0;
        TriggerBuzz(_activeCaptain, 200);
        RefreshDefaultStatus();
    }

    public void RegisterWebVoter(string voterId, string displayName)
    {
        if (string.IsNullOrWhiteSpace(voterId)) return;
        string cleanName = string.IsNullOrWhiteSpace(displayName) ? "手机玩家" : displayName.Trim();
        var now = _utcNow();

        if (_webVoters.TryGetValue(voterId, out var existing))
        {
            existing.DisplayName = cleanName;
            existing.LastSeenUtc = now;
        }
        else
        {
            _webVoters[voterId] = new WebVoterState(voterId, cleanName, _nextWebJoinOrder++, now);
        }
    }

    public void ClearWebVoters()
    {
        _webVoters.Clear();
        _webVotes.Clear();
    }

    public FocusAction SubmitExternalVote(string voterId, string displayName, VoteChoice choice)
    {
        RegisterWebVoter(voterId, displayName);
        if (_votePhase != VotePhase.Voting)
            return FocusAction.None;

        if (!_webVotes.ContainsKey(voterId))
        {
            _webVotes[voterId] = choice;
        }

        if (AllExpectedVotersVoted())
        {
            return FinalizeVoteRound();
        }

        return FocusAction.None;
    }

    public FocusAction ForceResolveCurrentVote()
    {
        if (_votePhase != VotePhase.Voting)
            return FocusAction.None;

        if (GetTotalCastVotes() == 0)
            return CancelBlindVote();

        return FinalizeVoteRound();
    }

    public FocusAction ToggleBlindVote()
    {
        if (_votePhase == VotePhase.Voting)
            return CancelBlindVote();

        if (_votePhase is VotePhase.Idle or VotePhase.Revealing)
            return StartBlindVote();

        return FocusAction.None;
    }

    public FocusAction StartBlindVote()
    {
        _votePhase = VotePhase.Voting;
        _p1Vote = null;
        _p2Vote = null;
        _extraVotes.Clear();
        _webVotes.Clear();
        _winningChoice = null;
        _wasTie = false;
        _tieResolvedBy = null;
        _tieResolvedByName = null;
        _phaseElapsedMs = 0;
        _statusMessage = $"盲投进行中：请按 {FormatVotePrompt()}";

        if (_config.BorderlessFocusFreeze)
        {
            _focusStolenForVote = true;
            return FocusAction.StealFocusForVote;
        }

        _focusStolenForVote = false;
        return FocusAction.None;
    }

    public FocusAction CancelBlindVote()
    {
        if (_votePhase != VotePhase.Voting)
            return FocusAction.None;

        _votePhase = VotePhase.Idle;
        _p1Vote = null;
        _p2Vote = null;
        _extraVotes.Clear();
        _webVotes.Clear();
        _phaseElapsedMs = 0;
        RefreshDefaultStatus();

        if (_focusStolenForVote)
        {
            _focusStolenForVote = false;
            return FocusAction.RestoreGameFocus;
        }

        return FocusAction.None;
    }

    public EngineStepResult Step(
        GamepadState rawP1,
        GamepadState rawP2,
        int elapsedMs,
        IReadOnlyDictionary<string, GamepadState>? extraRawStates = null)
    {
        if (elapsedMs < 0) elapsedMs = 0;

        // 0. Apply per-player physical->virtual remapping
        var p1 = InputCombiner.ApplyRemap(rawP1, _config.P1Remap);
        var p2 = InputCombiner.ApplyRemap(rawP2, _config.P2Remap);

        var mappedExtras = new Dictionary<string, GamepadState>();
        foreach (var extra in _config.ExtraControllers)
        {
            if (!extra.Enabled) continue;
            GamepadState rawExtra = GamepadState.Neutral;
            extraRawStates?.TryGetValue(extra.Id, out rawExtra);
            mappedExtras[extra.Id] = InputCombiner.ApplyRemap(rawExtra, extra.Remap);
        }

        var pendingFocus = FocusAction.None;

        // 1. Handle controller combos / triggers (edge-detected) across all connected players
        pendingFocus = CombineFocus(pendingFocus, ProcessControllerTriggers(p1, p2, mappedExtras, elapsedMs));

        // 2. Update handoff tactile buzz timers
        _p1HandoffBuzzMs = Math.Max(0, _p1HandoffBuzzMs - elapsedMs);
        _p2HandoffBuzzMs = Math.Max(0, _p2HandoffBuzzMs - elapsedMs);

        // 3. Process vote state machine or normal gameplay
        GamepadState output;
        switch (_votePhase)
        {
            case VotePhase.Voting:
                output = GamepadState.Neutral;
                pendingFocus = CombineFocus(pendingFocus, StepVoting(p1, p2, mappedExtras, elapsedMs));
                break;

            case VotePhase.RestoringFocus:
                output = GamepadState.Neutral;
                _phaseElapsedMs += elapsedMs;
                if (_phaseElapsedMs >= _config.FocusRestoreDelayMs)
                {
                    _votePhase = VotePhase.PulsingChoice;
                    _phaseElapsedMs = 0;
                }
                break;

            case VotePhase.PulsingChoice:
                _phaseElapsedMs += elapsedMs;
                if (_phaseElapsedMs >= _config.VotePulseDurationMs)
                {
                    _votePhase = VotePhase.Revealing;
                    _phaseElapsedMs = 0;
                    MaybeAutoRotateAfterVote();
                    output = CombineNormalOutput(p1, p2);
                }
                else
                {
                    var btn = _winningChoice.HasValue
                        ? InputCombiner.VoteChoiceToButton(_winningChoice.Value, _config.VoteSlots)
                        : GamepadButtons.None;
                    output = GamepadState.Neutral.WithButton(btn, true);
                }
                break;

            case VotePhase.Revealing:
                _phaseElapsedMs += elapsedMs;
                output = CombineNormalOutput(p1, p2);
                if (_phaseElapsedMs >= _config.RevealBannerDurationMs)
                {
                    _votePhase = VotePhase.Idle;
                    _phaseElapsedMs = 0;
                    RefreshDefaultStatus();
                }
                break;

            default:
                output = CombineNormalOutput(p1, p2);
                StepExplorationAutoRotate(elapsedMs);
                break;
        }

        // Strip single-button vote trigger (e.g. Back) so it doesn't leak into the game
        var voteCombo = GetEffectiveVoteTriggerCombo();
        if (IsSingleButton(voteCombo))
        {
            output = output.WithButton(voteCombo, false);
        }

        _p1Tracker.PrevState = p1;
        _p2Tracker.PrevState = p2;
        foreach (var (id, st) in mappedExtras)
        {
            GetExtraTracker(id).PrevState = st;
        }

        RumbleState? p1Override = (_config.EnableHandoffBuzz && _p1HandoffBuzzMs > 0) ? new RumbleState(100, 65) : null;
        RumbleState? p2Override = (_config.EnableHandoffBuzz && _p2HandoffBuzzMs > 0) ? new RumbleState(100, 65) : null;

        bool fwdP1 = _config.ForwardGameRumble &&
                     _votePhase is VotePhase.Idle or VotePhase.Revealing &&
                     (_mode != PlayMode.TurnBased || _activeCaptain == PlayerId.P1);
        bool fwdP2 = _config.ForwardGameRumble &&
                     _votePhase is VotePhase.Idle or VotePhase.Revealing &&
                     (_mode != PlayMode.TurnBased || _activeCaptain == PlayerId.P2);

        return new EngineStepResult(
            VirtualOutput: output,
            FocusAction: pendingFocus,
            P1OverrideRumble: p1Override,
            P2OverrideRumble: p2Override,
            ForwardGameRumbleToP1: fwdP1,
            ForwardGameRumbleToP2: fwdP2,
            Snapshot: CreateSnapshot());
    }

    private FocusAction ProcessControllerTriggers(
        GamepadState p1,
        GamepadState p2,
        Dictionary<string, GamepadState> mappedExtras,
        int elapsedMs)
    {
        var focus = FocusAction.None;
        var switchCombo = _config.SwitchTurnCombo;
        var modeCombo = _config.ModeToggleCombo;
        var voteCombo = GetEffectiveVoteTriggerCombo();

        bool switchTriggered =
            IsComboRising(p1, _p1Tracker.PrevState, switchCombo) ||
            IsComboRising(p2, _p2Tracker.PrevState, switchCombo) ||
            mappedExtras.Any(kv => IsComboRising(kv.Value, GetExtraTracker(kv.Key).PrevState, switchCombo));

        bool modeTriggered =
            IsComboRising(p1, _p1Tracker.PrevState, modeCombo) ||
            IsComboRising(p2, _p2Tracker.PrevState, modeCombo) ||
            mappedExtras.Any(kv => IsComboRising(kv.Value, GetExtraTracker(kv.Key).PrevState, modeCombo));

        if (switchTriggered && _votePhase is VotePhase.Idle or VotePhase.Revealing)
        {
            SwitchTurnOrSwapHalves();
        }

        if (modeTriggered && _votePhase is VotePhase.Idle or VotePhase.Revealing)
        {
            ToggleQteModeB();
        }

        if (voteCombo == GamepadButtons.None)
            return focus;

        if (IsSingleButton(voteCombo))
        {
            bool fired =
                StepSingleButtonTrigger(p1, _p1Tracker, voteCombo, switchCombo, modeCombo, elapsedMs) ||
                StepSingleButtonTrigger(p2, _p2Tracker, voteCombo, switchCombo, modeCombo, elapsedMs);

            foreach (var (id, st) in mappedExtras)
            {
                if (StepSingleButtonTrigger(st, GetExtraTracker(id), voteCombo, switchCombo, modeCombo, elapsedMs))
                    fired = true;
            }

            if (fired)
                focus = CombineFocus(focus, ToggleBlindVote());
        }
        else
        {
            bool comboFired =
                IsComboRising(p1, _p1Tracker.PrevState, voteCombo) ||
                IsComboRising(p2, _p2Tracker.PrevState, voteCombo) ||
                mappedExtras.Any(kv => IsComboRising(kv.Value, GetExtraTracker(kv.Key).PrevState, voteCombo));

            if (comboFired)
                focus = CombineFocus(focus, ToggleBlindVote());
        }

        return focus;
    }

    private ControllerTriggerTracker GetExtraTracker(string id)
    {
        if (!_extraTrackers.TryGetValue(id, out var tracker))
        {
            tracker = new ControllerTriggerTracker();
            _extraTrackers[id] = tracker;
        }
        return tracker;
    }

    private static bool StepSingleButtonTrigger(
        GamepadState current,
        ControllerTriggerTracker tracker,
        GamepadButtons triggerBtn,
        GamepadButtons switchCombo,
        GamepadButtons modeCombo,
        int elapsedMs)
    {
        bool heldNow = current.HasButton(triggerBtn);
        bool heldPrev = tracker.PrevState.HasButton(triggerBtn);

        bool otherComboHeld =
            (switchCombo != GamepadButtons.None && switchCombo != triggerBtn && (switchCombo & triggerBtn) != 0 && current.HasButton(switchCombo)) ||
            (modeCombo != GamepadButtons.None && modeCombo != triggerBtn && (modeCombo & triggerBtn) != 0 && current.HasButton(modeCombo)) ||
            (current.Buttons & ~triggerBtn) != GamepadButtons.None;

        if (heldNow)
        {
            tracker.SingleVoteHoldMs += elapsedMs;
            if (otherComboHeld) tracker.SingleVoteSuppressed = true;
            return false;
        }

        if (heldPrev)
        {
            bool fire = !tracker.SingleVoteSuppressed && tracker.SingleVoteHoldMs <= 650;
            tracker.SingleVoteHoldMs = 0;
            tracker.SingleVoteSuppressed = false;
            return fire;
        }

        tracker.SingleVoteHoldMs = 0;
        tracker.SingleVoteSuppressed = false;
        return false;
    }

    private GamepadButtons GetEffectiveVoteTriggerCombo() => _config.VoteTrigger switch
    {
        VoteTriggerMode.BackButton => GamepadButtons.Back,
        VoteTriggerMode.LbPlusRb => GamepadButtons.LeftShoulder | GamepadButtons.RightShoulder,
        VoteTriggerMode.KeyboardOnly => GamepadButtons.None,
        VoteTriggerMode.CustomCombo => _config.VoteTriggerCombo,
        _ => GamepadButtons.Back
    };

    private static bool IsComboRising(GamepadState current, GamepadState prev, GamepadButtons combo)
    {
        return combo != GamepadButtons.None && current.HasButton(combo) && !prev.HasButton(combo);
    }

    private static bool IsSingleButton(GamepadButtons mask)
    {
        return mask != GamepadButtons.None && BitOperations.PopCount((uint)mask) == 1;
    }

    private FocusAction StepVoting(
        GamepadState p1,
        GamepadState p2,
        Dictionary<string, GamepadState> mappedExtras,
        int elapsedMs)
    {
        _phaseElapsedMs += elapsedMs;

        if (!_p1Vote.HasValue)
        {
            var c1 = DetectRisingVoteChoice(p1, _p1Tracker.PrevState);
            if (c1.HasValue)
            {
                _p1Vote = c1;
                TriggerBuzz(PlayerId.P1, 90);
            }
        }

        if (!_p2Vote.HasValue)
        {
            var c2 = DetectRisingVoteChoice(p2, _p2Tracker.PrevState);
            if (c2.HasValue)
            {
                _p2Vote = c2;
                TriggerBuzz(PlayerId.P2, 90);
            }
        }

        foreach (var (id, st) in mappedExtras)
        {
            if (_extraVotes.ContainsKey(id)) continue;
            var ce = DetectRisingVoteChoice(st, GetExtraTracker(id).PrevState);
            if (ce.HasValue)
            {
                _extraVotes[id] = ce.Value;
            }
        }

        bool timedOut = _config.VoteTimeoutMs > 0 && _phaseElapsedMs >= _config.VoteTimeoutMs;
        if (!AllExpectedVotersVoted() && !timedOut)
            return FocusAction.None;

        if (GetTotalCastVotes() == 0)
            return CancelBlindVote();

        return FinalizeVoteRound();
    }

    private FocusAction FinalizeVoteRound()
    {
        ResolveVoteWinner();
        _completedVotes++;
        _votesSinceRotate++;

        if (_focusStolenForVote)
        {
            _focusStolenForVote = false;
            _votePhase = VotePhase.RestoringFocus;
            _phaseElapsedMs = 0;
            return FocusAction.RestoreGameFocus;
        }

        _votePhase = VotePhase.PulsingChoice;
        _phaseElapsedMs = 0;
        return FocusAction.None;
    }

    private int GetTotalCastVotes()
    {
        int count = (_p1Vote.HasValue ? 1 : 0) + (_p2Vote.HasValue ? 1 : 0);
        count += _extraVotes.Count + _webVotes.Count;
        return count;
    }

    private bool AllExpectedVotersVoted()
    {
        if (!_p1Vote.HasValue || !_p2Vote.HasValue)
            return false;

        foreach (var extra in _config.ExtraControllers)
        {
            if (extra.Enabled && !_extraVotes.ContainsKey(extra.Id))
                return false;
        }

        foreach (var webId in _webVoters.Keys)
        {
            if (!_webVotes.ContainsKey(webId))
                return false;
        }

        return true;
    }

    private void ResolveVoteWinner()
    {
        var participants = BuildVoterStatusList();
        var castVoters = participants.Where(v => v.HasVoted && v.Choice.HasValue).ToList();

        if (castVoters.Count == 1)
        {
            var only = castVoters[0];
            _winningChoice = only.Choice!.Value;
            _wasTie = false;
            _tieResolvedBy = null;
            _tieResolvedByName = null;
            _statusMessage = $"仅 {only.DisplayName} 投票 -> 执行 [{FormatSlotOutput(_winningChoice.Value)}]";
            return;
        }

        var counts = new Dictionary<VoteChoice, int>();
        foreach (var v in castVoters)
        {
            var c = v.Choice!.Value;
            counts[c] = counts.GetValueOrDefault(c) + 1;
        }

        int maxVotes = counts.Values.Max();
        var topChoices = counts.Where(kv => kv.Value == maxVotes).Select(kv => kv.Key).ToList();

        if (topChoices.Count == 1)
        {
            _winningChoice = topChoices[0];
            _wasTie = false;
            _tieResolvedBy = null;
            _tieResolvedByName = null;

            bool unanimous = counts.Count == 1;
            _statusMessage = unanimous
                ? $"一致选择 [{FormatSlotOutput(_winningChoice.Value)}]!"
                : $"多数胜出 [{FormatSlotOutput(_winningChoice.Value)}] ({maxVotes}/{castVoters.Count} 票)!";
            return;
        }

        // Tie between 2+ choices
        _wasTie = true;
        var topSet = topChoices.ToHashSet();

        if (_config.TieBreaker == TieBreakerRule.Random)
        {
            int idx = _randomNext(topChoices.Count);
            _winningChoice = topChoices[idx];
            var matchingVoter = castVoters.FirstOrDefault(v => v.Choice == _winningChoice);
            _tieResolvedBy = ToPlayerIdOrNull(matchingVoter?.VoterId);
            _tieResolvedByName = "随机抽取";
            _statusMessage = $"平票 ({FormatVoteSummary(castVoters)}) -> 随机选中 [{FormatSlotOutput(_winningChoice.Value)}]!";
            return;
        }

        if (_config.TieBreaker == TieBreakerRule.ActiveCaptain)
        {
            string captainId = _activeCaptain == PlayerId.P1 ? "P1" : "P2";
            var captainVote = castVoters.FirstOrDefault(v => v.VoterId == captainId && topSet.Contains(v.Choice!.Value));
            if (captainVote is not null)
            {
                _winningChoice = captainVote.Choice!.Value;
                _tieResolvedBy = _activeCaptain;
                _tieResolvedByName = captainVote.DisplayName;
                _statusMessage = $"平票 -> 主控 {captainVote.DisplayName} 拍板 [{FormatSlotOutput(_winningChoice.Value)}]!";
                return;
            }
        }

        // Alternating rotation across participants who voted for one of the tied choices
        int n = participants.Count;
        int start = n > 0 ? (_tieBreakerRotationIndex % n) : 0;
        VoterStatus? resolver = null;
        int resolverIndex = start;

        for (int offset = 0; offset < n; offset++)
        {
            int idx = (start + offset) % n;
            var candidate = participants[idx];
            if (candidate.HasVoted && candidate.Choice.HasValue && topSet.Contains(candidate.Choice.Value))
            {
                resolver = candidate;
                resolverIndex = idx;
                break;
            }
        }

        resolver ??= castVoters[0];
        _winningChoice = resolver.Choice!.Value;
        _tieResolvedBy = ToPlayerIdOrNull(resolver.VoterId);
        _tieResolvedByName = resolver.DisplayName;
        _tieBreakerRotationIndex = n > 0 ? (resolverIndex + 1) % n : 0;

        _statusMessage = $"平票 ({FormatVoteSummary(castVoters)}) -> {resolver.DisplayName} 拍板 [{FormatSlotOutput(_winningChoice.Value)}]!";
    }

    private static string FormatVoteSummary(List<VoterStatus> castVoters)
    {
        return string.Join(" vs ", castVoters.Take(4).Select(v => $"{v.VoterId}:{v.Choice}"));
    }

    private static PlayerId? ToPlayerIdOrNull(string? voterId) => voterId switch
    {
        "P1" => PlayerId.P1,
        "P2" => PlayerId.P2,
        _ => null
    };

    private List<VoterStatus> BuildVoterStatusList()
    {
        var list = new List<VoterStatus>
        {
            new("P1", string.IsNullOrWhiteSpace(_config.P1Name) ? "P1" : _config.P1Name, false, _p1Vote.HasValue, _p1Vote, true),
            new("P2", string.IsNullOrWhiteSpace(_config.P2Name) ? "P2" : _config.P2Name, false, _p2Vote.HasValue, _p2Vote, true)
        };

        foreach (var extra in _config.ExtraControllers)
        {
            if (!extra.Enabled) continue;
            bool voted = _extraVotes.TryGetValue(extra.Id, out var c);
            list.Add(new VoterStatus(
                extra.Id,
                string.IsNullOrWhiteSpace(extra.DisplayName) ? extra.Id : extra.DisplayName,
                IsWebVoter: false,
                HasVoted: voted,
                Choice: voted ? c : null,
                IsConnected: true));
        }

        var now = _utcNow();
        foreach (var web in _webVoters.Values.OrderBy(w => w.JoinOrder))
        {
            bool voted = _webVotes.TryGetValue(web.VoterId, out var c);
            bool recent = (now - web.LastSeenUtc).TotalSeconds <= 120;
            list.Add(new VoterStatus(
                web.VoterId,
                web.DisplayName,
                IsWebVoter: true,
                HasVoted: voted,
                Choice: voted ? c : null,
                IsConnected: recent));
        }

        return list;
    }

    private VoteChoice? DetectRisingVoteChoice(GamepadState current, GamepadState previous)
    {
        var slots = _config.VoteSlots;
        for (int i = 0; i < Math.Min(4, slots.Count); i++)
        {
            var btn = slots[i].InputButton;
            if (btn != GamepadButtons.None && current.HasButton(btn) && !previous.HasButton(btn))
                return (VoteChoice)i;
        }
        return null;
    }

    private void MaybeAutoRotateAfterVote()
    {
        if (_config.AutoRotateEveryNVotes <= 0 || _votesSinceRotate < _config.AutoRotateEveryNVotes)
            return;

        _votesSinceRotate = 0;
        if (_mode == PlayMode.QteSplitModeB)
        {
            _modeBHalvesSwapped = !_modeBHalvesSwapped;
            TriggerBuzz(PlayerId.P1, 140);
            TriggerBuzz(PlayerId.P2, 140);
        }
        else if (_mode == PlayMode.TurnBased)
        {
            _activeCaptain = _activeCaptain == PlayerId.P1 ? PlayerId.P2 : PlayerId.P1;
            TriggerBuzz(_activeCaptain, 180);
        }
    }

    private void StepExplorationAutoRotate(int elapsedMs)
    {
        if (_mode != PlayMode.TurnBased || _config.AutoRotateMinutes <= 0)
            return;

        _explorationElapsedMs += elapsedMs;
        if (_explorationElapsedMs >= _config.AutoRotateMinutes * 60_000)
        {
            _explorationElapsedMs = 0;
            _activeCaptain = _activeCaptain == PlayerId.P1 ? PlayerId.P2 : PlayerId.P1;
            TriggerBuzz(_activeCaptain, 200);
            RefreshDefaultStatus();
        }
    }

    private GamepadState CombineNormalOutput(GamepadState p1, GamepadState p2)
    {
        return _mode switch
        {
            PlayMode.QteSplitModeB => InputCombiner.CombineQteSplitModeB(p1, p2, _modeBHalvesSwapped, _config.StickDeadzone, _config.SplitLayout),
            PlayMode.CoopMerge => InputCombiner.CombineCoopMerge(p1, p2, _config.StickDeadzone),
            _ => InputCombiner.CombineTurnBased(p1, p2, _activeCaptain, _config.StickDeadzone)
        };
    }

    private string FormatVotePrompt()
    {
        if (_config.VoteSlots.Count == 4)
        {
            return string.Join(" / ", _config.VoteSlots.Select(s => s.InputButton));
        }
        return "Y / X / A / B";
    }

    private string FormatSlotOutput(VoteChoice choice)
    {
        return InputCombiner.VoteChoiceToButton(choice, _config.VoteSlots).ToString();
    }

    private void TriggerBuzz(PlayerId player, int durationMs)
    {
        if (player == PlayerId.P1)
            _p1HandoffBuzzMs = Math.Max(_p1HandoffBuzzMs, durationMs);
        else
            _p2HandoffBuzzMs = Math.Max(_p2HandoffBuzzMs, durationMs);
    }

    private static FocusAction CombineFocus(FocusAction first, FocusAction second)
    {
        return second != FocusAction.None ? second : first;
    }

    private void RefreshDefaultStatus()
    {
        _statusMessage = _mode switch
        {
            PlayMode.QteSplitModeB => _modeBHalvesSwapped
                ? "QTE 模式 B：P2 控左半 / P1 控右半"
                : "QTE 模式 B：P1 控左半 / P2 控右半",
            PlayMode.CoopMerge => "双人联合直通模式",
            _ => $"探索轮换：当前主控 {(_activeCaptain == PlayerId.P1 ? "玩家 1" : "玩家 2")}"
        };
    }

    public HotseatSnapshot CreateSnapshot()
    {
        var voters = BuildVoterStatusList();
        int nextIdx = voters.Count > 0 ? (_tieBreakerRotationIndex % voters.Count) : 0;
        var nextVoter = voters.Count > 0 ? voters[nextIdx] : null;
        var nextTieBreakerEnum = nextVoter?.VoterId == "P2" ? PlayerId.P2 : PlayerId.P1;
        string nextTieBreakerName = nextVoter?.DisplayName ?? nextTieBreakerEnum.ToString();

        int untilRotate = _config.AutoRotateEveryNVotes > 0
            ? Math.Max(0, _config.AutoRotateEveryNVotes - _votesSinceRotate)
            : 0;

        return new HotseatSnapshot(
            Mode: _mode,
            ActiveCaptain: _activeCaptain,
            ModeBHalvesSwapped: _modeBHalvesSwapped,
            NextTieBreaker: nextTieBreakerEnum,
            VotePhase: _votePhase,
            P1Vote: _p1Vote,
            P2Vote: _p2Vote,
            WinningChoice: _winningChoice,
            WasTie: _wasTie,
            TieResolvedBy: _tieResolvedBy,
            CompletedVotes: _completedVotes,
            VotesUntilRotate: untilRotate,
            StatusMessage: _statusMessage,
            FocusFrozen: _focusStolenForVote,
            Voters: voters,
            NextTieBreakerName: nextTieBreakerName,
            TieResolvedByName: _tieResolvedByName);
    }
}
