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
/// custom remapping, Blind Voting with tie-breaking, and tactile handoff feedback.
/// </summary>
public sealed class HotseatEngine
{
    private readonly Func<int, int> _randomNext;

    private HotseatConfig _config;
    private PlayMode _mode;
    private PlayerId _activeCaptain = PlayerId.P1;
    private bool _modeBHalvesSwapped;
    private PlayerId _nextTieBreaker = PlayerId.P1;

    private VotePhase _votePhase = VotePhase.Idle;
    private VoteChoice? _p1Vote;
    private VoteChoice? _p2Vote;
    private VoteChoice? _winningChoice;
    private bool _wasTie;
    private PlayerId? _tieResolvedBy;
    private bool _focusStolenForVote;
    private int _phaseElapsedMs;

    private int _completedVotes;
    private int _votesSinceRotate;
    private int _explorationElapsedMs;
    private string _statusMessage = "就绪：玩家 1 主控";

    private int _p1HandoffBuzzMs;
    private int _p2HandoffBuzzMs;

    private GamepadState _prevP1;
    private GamepadState _prevP2;
    private bool _p1SingleVoteComboSuppressed;
    private bool _p2SingleVoteComboSuppressed;
    private int _p1SingleVoteHoldMs;
    private int _p2SingleVoteHoldMs;

    public HotseatEngine(HotseatConfig config, Func<int, int>? randomNext = null)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _randomNext = randomNext ?? Random.Shared.Next;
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
        _winningChoice = null;
        _wasTie = false;
        _tieResolvedBy = null;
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
        _phaseElapsedMs = 0;
        RefreshDefaultStatus();

        if (_focusStolenForVote)
        {
            _focusStolenForVote = false;
            return FocusAction.RestoreGameFocus;
        }

        return FocusAction.None;
    }

    public EngineStepResult Step(GamepadState rawP1, GamepadState rawP2, int elapsedMs)
    {
        if (elapsedMs < 0) elapsedMs = 0;

        // 0. Apply per-player physical->virtual remapping
        var p1 = InputCombiner.ApplyRemap(rawP1, _config.P1Remap);
        var p2 = InputCombiner.ApplyRemap(rawP2, _config.P2Remap);

        var pendingFocus = FocusAction.None;

        // 1. Handle controller combos / triggers (edge-detected)
        pendingFocus = CombineFocus(pendingFocus, ProcessControllerTriggers(p1, p2, elapsedMs));

        // 2. Update handoff tactile buzz timers
        _p1HandoffBuzzMs = Math.Max(0, _p1HandoffBuzzMs - elapsedMs);
        _p2HandoffBuzzMs = Math.Max(0, _p2HandoffBuzzMs - elapsedMs);

        // 3. Process vote state machine or normal gameplay
        GamepadState output;
        switch (_votePhase)
        {
            case VotePhase.Voting:
                output = GamepadState.Neutral;
                pendingFocus = CombineFocus(pendingFocus, StepVoting(p1, p2, elapsedMs));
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

        _prevP1 = p1;
        _prevP2 = p2;

        RumbleState? p1Override = _p1HandoffBuzzMs > 0 ? new RumbleState(145, 95) : null;
        RumbleState? p2Override = _p2HandoffBuzzMs > 0 ? new RumbleState(145, 95) : null;

        bool fwdP1 = _votePhase is VotePhase.Idle or VotePhase.Revealing &&
                     (_mode != PlayMode.TurnBased || _activeCaptain == PlayerId.P1);
        bool fwdP2 = _votePhase is VotePhase.Idle or VotePhase.Revealing &&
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

    private FocusAction ProcessControllerTriggers(GamepadState p1, GamepadState p2, int elapsedMs)
    {
        var focus = FocusAction.None;
        var switchCombo = _config.SwitchTurnCombo;
        var modeCombo = _config.ModeToggleCombo;
        var voteCombo = GetEffectiveVoteTriggerCombo();

        bool switchTriggered = IsComboRising(p1, _prevP1, switchCombo) || IsComboRising(p2, _prevP2, switchCombo);
        bool modeTriggered = IsComboRising(p1, _prevP1, modeCombo) || IsComboRising(p2, _prevP2, modeCombo);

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
            // Trigger on quick release if not part of another held combo (e.g. Start+Back)
            if (StepSingleButtonTrigger(p1, _prevP1, voteCombo, switchCombo, modeCombo, elapsedMs, ref _p1SingleVoteHoldMs, ref _p1SingleVoteComboSuppressed) ||
                StepSingleButtonTrigger(p2, _prevP2, voteCombo, switchCombo, modeCombo, elapsedMs, ref _p2SingleVoteHoldMs, ref _p2SingleVoteComboSuppressed))
            {
                focus = CombineFocus(focus, ToggleBlindVote());
            }
        }
        else
        {
            if (IsComboRising(p1, _prevP1, voteCombo) || IsComboRising(p2, _prevP2, voteCombo))
            {
                focus = CombineFocus(focus, ToggleBlindVote());
            }
        }

        return focus;
    }

    private static bool StepSingleButtonTrigger(
        GamepadState current,
        GamepadState prev,
        GamepadButtons triggerBtn,
        GamepadButtons switchCombo,
        GamepadButtons modeCombo,
        int elapsedMs,
        ref int holdMs,
        ref bool suppressed)
    {
        bool heldNow = current.HasButton(triggerBtn);
        bool heldPrev = prev.HasButton(triggerBtn);

        bool otherComboHeld =
            (switchCombo != GamepadButtons.None && switchCombo != triggerBtn && (switchCombo & triggerBtn) != 0 && current.HasButton(switchCombo)) ||
            (modeCombo != GamepadButtons.None && modeCombo != triggerBtn && (modeCombo & triggerBtn) != 0 && current.HasButton(modeCombo)) ||
            (current.Buttons & ~triggerBtn) != GamepadButtons.None;

        if (heldNow)
        {
            holdMs += elapsedMs;
            if (otherComboHeld) suppressed = true;
            return false;
        }

        if (heldPrev)
        {
            bool fire = !suppressed && holdMs <= 650;
            holdMs = 0;
            suppressed = false;
            return fire;
        }

        holdMs = 0;
        suppressed = false;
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

    private FocusAction StepVoting(GamepadState p1, GamepadState p2, int elapsedMs)
    {
        _phaseElapsedMs += elapsedMs;

        if (!_p1Vote.HasValue)
        {
            var c1 = DetectRisingVoteChoice(p1, _prevP1);
            if (c1.HasValue)
            {
                _p1Vote = c1;
                TriggerBuzz(PlayerId.P1, 90);
            }
        }

        if (!_p2Vote.HasValue)
        {
            var c2 = DetectRisingVoteChoice(p2, _prevP2);
            if (c2.HasValue)
            {
                _p2Vote = c2;
                TriggerBuzz(PlayerId.P2, 90);
            }
        }

        bool timedOut = _config.VoteTimeoutMs > 0 && _phaseElapsedMs >= _config.VoteTimeoutMs;
        bool bothVoted = _p1Vote.HasValue && _p2Vote.HasValue;

        if (!bothVoted && !timedOut)
            return FocusAction.None;

        if (!_p1Vote.HasValue && !_p2Vote.HasValue)
            return CancelBlindVote();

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

    private void ResolveVoteWinner()
    {
        if (_p1Vote.HasValue && !_p2Vote.HasValue)
        {
            _winningChoice = _p1Vote.Value;
            _wasTie = false;
            _tieResolvedBy = null;
            _statusMessage = $"仅 P1 投票 -> 执行 [{FormatSlotOutput(_winningChoice.Value)}]";
            return;
        }

        if (_p2Vote.HasValue && !_p1Vote.HasValue)
        {
            _winningChoice = _p2Vote.Value;
            _wasTie = false;
            _tieResolvedBy = null;
            _statusMessage = $"仅 P2 投票 -> 执行 [{FormatSlotOutput(_winningChoice.Value)}]";
            return;
        }

        var v1 = _p1Vote!.Value;
        var v2 = _p2Vote!.Value;

        if (v1 == v2)
        {
            _winningChoice = v1;
            _wasTie = false;
            _tieResolvedBy = null;
            _statusMessage = $"一致选择 [{FormatSlotOutput(v1)}]!";
            return;
        }

        _wasTie = true;
        PlayerId winner = _config.TieBreaker switch
        {
            TieBreakerRule.ActiveCaptain => _activeCaptain,
            TieBreakerRule.Random => _randomNext(2) == 0 ? PlayerId.P1 : PlayerId.P2,
            _ => FlipNextTieBreaker()
        };

        _tieResolvedBy = winner;
        _winningChoice = winner == PlayerId.P1 ? v1 : v2;
        _statusMessage = $"平票 (P1:{FormatSlotOutput(v1)} vs P2:{FormatSlotOutput(v2)}) -> {winner} 拍板 [{FormatSlotOutput(_winningChoice.Value)}]!";
    }

    private PlayerId FlipNextTieBreaker()
    {
        var winner = _nextTieBreaker;
        _nextTieBreaker = _nextTieBreaker == PlayerId.P1 ? PlayerId.P2 : PlayerId.P1;
        return winner;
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
        int untilRotate = _config.AutoRotateEveryNVotes > 0
            ? Math.Max(0, _config.AutoRotateEveryNVotes - _votesSinceRotate)
            : 0;

        return new HotseatSnapshot(
            Mode: _mode,
            ActiveCaptain: _activeCaptain,
            ModeBHalvesSwapped: _modeBHalvesSwapped,
            NextTieBreaker: _nextTieBreaker,
            VotePhase: _votePhase,
            P1Vote: _p1Vote,
            P2Vote: _p2Vote,
            WinningChoice: _winningChoice,
            WasTie: _wasTie,
            TieResolvedBy: _tieResolvedBy,
            CompletedVotes: _completedVotes,
            VotesUntilRotate: untilRotate,
            StatusMessage: _statusMessage,
            FocusFrozen: _focusStolenForVote);
    }
}
