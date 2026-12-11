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
/// Blind Voting with tie-breaking, and tactile handoff feedback.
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
    private bool _p1BackUsedInCombo;
    private bool _p2BackUsedInCombo;
    private int _p1BackHoldMs;
    private int _p2BackHoldMs;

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
        {
            return CancelBlindVote();
        }

        if (_votePhase is VotePhase.Idle or VotePhase.Revealing)
        {
            return StartBlindVote();
        }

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
        _statusMessage = "盲投进行中：请各自按 Y / X / A / B";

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

    public EngineStepResult Step(GamepadState p1, GamepadState p2, int elapsedMs)
    {
        if (elapsedMs < 0) elapsedMs = 0;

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
                        ? InputCombiner.VoteChoiceToButton(_winningChoice.Value)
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

        // Strip trigger buttons if configured so they don't leak into the game
        if (_config.VoteTrigger == VoteTriggerMode.BackButton)
        {
            output = output.WithButton(GamepadButtons.Back, false);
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

        // Combo 1: Start + Back on either controller => Switch Turn / Swap Mode B Halves
        bool p1StartBack = p1.HasButton(GamepadButtons.Start) && p1.HasButton(GamepadButtons.Back);
        bool p1PrevStartBack = _prevP1.HasButton(GamepadButtons.Start) && _prevP1.HasButton(GamepadButtons.Back);
        bool p2StartBack = p2.HasButton(GamepadButtons.Start) && p2.HasButton(GamepadButtons.Back);
        bool p2PrevStartBack = _prevP2.HasButton(GamepadButtons.Start) && _prevP2.HasButton(GamepadButtons.Back);

        if (p1StartBack) _p1BackUsedInCombo = true;
        if (p2StartBack) _p2BackUsedInCombo = true;

        if ((p1StartBack && !p1PrevStartBack) || (p2StartBack && !p2PrevStartBack))
        {
            if (_votePhase is VotePhase.Idle or VotePhase.Revealing)
            {
                SwitchTurnOrSwapHalves();
            }
        }

        // Combo 2: L3 + R3 (LeftThumb + RightThumb) on either controller => Toggle TurnBased <-> QteSplitModeB
        bool p1Thumbs = p1.HasButton(GamepadButtons.LeftThumb) && p1.HasButton(GamepadButtons.RightThumb);
        bool p1PrevThumbs = _prevP1.HasButton(GamepadButtons.LeftThumb) && _prevP1.HasButton(GamepadButtons.RightThumb);
        bool p2Thumbs = p2.HasButton(GamepadButtons.LeftThumb) && p2.HasButton(GamepadButtons.RightThumb);
        bool p2PrevThumbs = _prevP2.HasButton(GamepadButtons.LeftThumb) && _prevP2.HasButton(GamepadButtons.RightThumb);

        if ((p1Thumbs && !p1PrevThumbs) || (p2Thumbs && !p2PrevThumbs))
        {
            if (_votePhase is VotePhase.Idle or VotePhase.Revealing)
            {
                ToggleQteModeB();
            }
        }

        // Voting Trigger
        if (_config.VoteTrigger == VoteTriggerMode.BackButton)
        {
            bool p1Back = p1.HasButton(GamepadButtons.Back);
            bool p1PrevBack = _prevP1.HasButton(GamepadButtons.Back);
            if (p1Back)
            {
                _p1BackHoldMs += elapsedMs;
                if (p1.HasButton(GamepadButtons.Start)) _p1BackUsedInCombo = true;
            }
            else if (p1PrevBack)
            {
                if (!_p1BackUsedInCombo && _p1BackHoldMs <= 650)
                {
                    focus = CombineFocus(focus, ToggleBlindVote());
                }
                _p1BackHoldMs = 0;
                _p1BackUsedInCombo = false;
            }
            else
            {
                _p1BackHoldMs = 0;
                _p1BackUsedInCombo = false;
            }

            bool p2Back = p2.HasButton(GamepadButtons.Back);
            bool p2PrevBack = _prevP2.HasButton(GamepadButtons.Back);
            if (p2Back)
            {
                _p2BackHoldMs += elapsedMs;
                if (p2.HasButton(GamepadButtons.Start)) _p2BackUsedInCombo = true;
            }
            else if (p2PrevBack)
            {
                if (!_p2BackUsedInCombo && _p2BackHoldMs <= 650)
                {
                    focus = CombineFocus(focus, ToggleBlindVote());
                }
                _p2BackHoldMs = 0;
                _p2BackUsedInCombo = false;
            }
            else
            {
                _p2BackHoldMs = 0;
                _p2BackUsedInCombo = false;
            }
        }
        else if (_config.VoteTrigger == VoteTriggerMode.LbPlusRb)
        {
            bool p1LbRb = p1.HasButton(GamepadButtons.LeftShoulder) && p1.HasButton(GamepadButtons.RightShoulder);
            bool p1PrevLbRb = _prevP1.HasButton(GamepadButtons.LeftShoulder) && _prevP1.HasButton(GamepadButtons.RightShoulder);
            bool p2LbRb = p2.HasButton(GamepadButtons.LeftShoulder) && p2.HasButton(GamepadButtons.RightShoulder);
            bool p2PrevLbRb = _prevP2.HasButton(GamepadButtons.LeftShoulder) && _prevP2.HasButton(GamepadButtons.RightShoulder);

            if ((p1LbRb && !p1PrevLbRb) || (p2LbRb && !p2PrevLbRb))
            {
                focus = CombineFocus(focus, ToggleBlindVote());
            }
        }

        return focus;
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
        {
            // Timed out with zero votes -> cancel cleanly
            return CancelBlindVote();
        }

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
            _statusMessage = $"仅 P1 投票 -> 执行 [{_winningChoice}]";
            return;
        }

        if (_p2Vote.HasValue && !_p1Vote.HasValue)
        {
            _winningChoice = _p2Vote.Value;
            _wasTie = false;
            _tieResolvedBy = null;
            _statusMessage = $"仅 P2 投票 -> 执行 [{_winningChoice}]";
            return;
        }

        var v1 = _p1Vote!.Value;
        var v2 = _p2Vote!.Value;

        if (v1 == v2)
        {
            _winningChoice = v1;
            _wasTie = false;
            _tieResolvedBy = null;
            _statusMessage = $"一致选择 [{v1}]!";
            return;
        }

        _wasTie = true;
        PlayerId winner;
        switch (_config.TieBreaker)
        {
            case TieBreakerRule.ActiveCaptain:
                winner = _activeCaptain;
                break;

            case TieBreakerRule.Random:
                winner = _randomNext(2) == 0 ? PlayerId.P1 : PlayerId.P2;
                break;

            case TieBreakerRule.Alternating:
            default:
                winner = _nextTieBreaker;
                _nextTieBreaker = _nextTieBreaker == PlayerId.P1 ? PlayerId.P2 : PlayerId.P1;
                break;
        }

        _tieResolvedBy = winner;
        _winningChoice = winner == PlayerId.P1 ? v1 : v2;
        _statusMessage = $"平票 (P1:{v1} vs P2:{v2}) -> {winner} 拍板执行 [{_winningChoice}]!";
    }

    private void MaybeAutoRotateAfterVote()
    {
        if (_config.AutoRotateEveryNVotes <= 0)
            return;

        if (_votesSinceRotate < _config.AutoRotateEveryNVotes)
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
        int limitMs = _config.AutoRotateMinutes * 60_000;
        if (_explorationElapsedMs >= limitMs)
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
            PlayMode.QteSplitModeB => InputCombiner.CombineQteSplitModeB(p1, p2, _modeBHalvesSwapped, _config.StickDeadzone),
            PlayMode.CoopMerge => InputCombiner.CombineCoopMerge(p1, p2, _config.StickDeadzone),
            _ => InputCombiner.CombineTurnBased(p1, p2, _activeCaptain, _config.StickDeadzone)
        };
    }

    private static VoteChoice? DetectRisingVoteChoice(GamepadState current, GamepadState previous)
    {
        if (current.HasButton(GamepadButtons.Y) && !previous.HasButton(GamepadButtons.Y)) return VoteChoice.Y;
        if (current.HasButton(GamepadButtons.X) && !previous.HasButton(GamepadButtons.X)) return VoteChoice.X;
        if (current.HasButton(GamepadButtons.A) && !previous.HasButton(GamepadButtons.A)) return VoteChoice.A;
        if (current.HasButton(GamepadButtons.B) && !previous.HasButton(GamepadButtons.B)) return VoteChoice.B;
        return null;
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
