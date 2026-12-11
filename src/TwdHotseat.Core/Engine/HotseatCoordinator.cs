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
    bool HasValidInputSinceHandoff);

/// <summary>
/// Deterministic state machine for 1P-4P Baton Pass (LB+RB), Anti-Consecutive-Pass protection,
/// double-pulse haptic handoff (80ms/60ms/80ms), and Story Hotseat Spectator Voting.
/// </summary>
public sealed class HotseatCoordinator
{
    private static readonly GamepadButtons[] VoteButtons =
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

    private MergerConfig _config;
    private int _activePlayerNumber = 1;
    private int _tokenHeldMs;
    private bool _hasValidInputSinceHandoff = true; // First player at boot can pass after cooldown or input
    private bool _waitingForComboReleaseAfterHandoff;

    private int? _hapticTargetPlayer;
    private int _hapticElapsedMs;

    private readonly Dictionary<int, GamepadState> _prevCalibrated = [];
    private readonly Dictionary<int, string> _spectatorVotes = [];
    private readonly Dictionary<int, long> _spectatorLastVoteMs = [];
    private long _lastAnyVoteMs;
    private long _totalElapsedMs;
    private long _lastBlockedToastMs = -10000;

    public HotseatCoordinator(MergerConfig config)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        EnsureValidActivePlayer();
    }

    public int ActivePlayerNumber => _activePlayerNumber;

    public void UpdateConfig(MergerConfig config)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        EnsureValidActivePlayer();
        if (_config.Mode != ControlMode.StoryHotseat)
        {
            _spectatorVotes.Clear();
        }
    }

    public int? TriggerManualBatonPassFromUi()
    {
        var enabled = GetEnabledPlayerNumbers();
        if (enabled.Count <= 1) return null;
        return AdvanceTokenToNext(enabled, bypassProtection: true);
    }

    public CoordinatorStepResult Step(IReadOnlyDictionary<int, GamepadState> rawStatesByPlayer, int elapsedMs)
    {
        if (elapsedMs < 0) elapsedMs = 0;
        _totalElapsedMs += elapsedMs;
        _tokenHeldMs += elapsedMs;

        EnsureValidActivePlayer();
        var enabled = GetEnabledPlayerNumbers();

        // 1. Calibrate all enabled players
        var calibrated = new Dictionary<int, GamepadState>(4);
        foreach (int p in enabled)
        {
            rawStatesByPlayer.TryGetValue(p, out var raw);
            calibrated[p] = InputMerger.Calibrate(raw, _config.StickDeadzonePercent, _config.TriggerThresholdPercent);
        }

        // 2. Track valid input & LB+RB Baton Pass on active player
        calibrated.TryGetValue(_activePlayerNumber, out var activeCur);
        _prevCalibrated.TryGetValue(_activePlayerNumber, out var activePrev);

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

        int? handoffTo = null;
        string? blockedToast = null;

        if (comboHeldNow && !comboHeldPrev && enabled.Count > 1)
        {
            if (!_config.AntiConsecutivePass || (_tokenHeldMs >= _config.BatonCooldownMs && _hasValidInputSinceHandoff))
            {
                handoffTo = AdvanceTokenToNext(enabled, bypassProtection: false);
                // Strip LB+RB on the handoff frame so game doesn't see accidental shoulder input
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

        // Refresh active state reference if token changed
        calibrated.TryGetValue(_activePlayerNumber, out activeCur);
        _prevCalibrated.TryGetValue(_activePlayerNumber, out activePrev);

        // 3. Spectator Voting (only in StoryHotseat mode)
        bool votesChanged = StepSpectatorVoting(enabled, calibrated, activeCur, activePrev);

        // 4. Merge output according to active ControlMode
        var merged = InputMerger.Merge(_config.Mode, _activePlayerNumber, calibrated, enabled);
        if (handoffTo.HasValue)
        {
            merged = merged with
            {
                Output = merged.Output.WithButton(GamepadButtons.LeftShoulder | GamepadButtons.RightShoulder, false)
            };
        }

        // 5. Step double-pulse haptic feedback (80ms ON -> 60ms OFF -> 80ms ON)
        var haptics = StepHaptics(elapsedMs, justTriggered: handoffTo.HasValue);

        // 6. Save previous calibrated states
        foreach (int p in enabled)
        {
            _prevCalibrated[p] = calibrated[p];
        }

        int cooldownRem = _config.AntiConsecutivePass
            ? Math.Max(0, _config.BatonCooldownMs - _tokenHeldMs)
            : 0;

        return new CoordinatorStepResult(
            ActivePlayerNumber: _activePlayerNumber,
            OutputFrame: merged,
            HapticOverrides: haptics,
            HandoffToPlayerNumber: handoffTo,
            BlockedPassToast: blockedToast,
            VoteGroups: BuildVoteGroups(),
            VotesChanged: votesChanged,
            AntiConsecutiveRemainingMs: cooldownRem,
            HasValidInputSinceHandoff: _hasValidInputSinceHandoff);
    }

    private bool StepSpectatorVoting(
        List<int> enabled,
        Dictionary<int, GamepadState> calibrated,
        GamepadState activeCur,
        GamepadState activePrev)
    {
        if (_config.Mode != ControlMode.StoryHotseat)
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

            foreach (var btn in VoteButtons)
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

    private Dictionary<int, RumbleState?> StepHaptics(int elapsedMs, bool justTriggered)
    {
        var dict = new Dictionary<int, RumbleState?>();
        if (!_hapticTargetPlayer.HasValue || !_config.HapticHandoff)
        {
            _hapticTargetPlayer = null;
            return dict;
        }

        if (!justTriggered)
            _hapticElapsedMs += elapsedMs;

        // Schedule: 0..80ms ON, 80..140ms OFF, 140..220ms ON, >=220ms DONE
        RumbleState pulse;
        if (_hapticElapsedMs < 80)
            pulse = new RumbleState(95, 55);
        else if (_hapticElapsedMs < 140)
            pulse = RumbleState.Zero;
        else if (_hapticElapsedMs < 220)
            pulse = new RumbleState(95, 55);
        else
        {
            dict[_hapticTargetPlayer.Value] = RumbleState.Zero;
            _hapticTargetPlayer = null;
            _hapticElapsedMs = 0;
            return dict;
        }

        dict[_hapticTargetPlayer.Value] = pulse;
        return dict;
    }

    private int AdvanceTokenToNext(List<int> enabled, bool bypassProtection)
    {
        int idx = enabled.IndexOf(_activePlayerNumber);
        int nextIdx = idx >= 0 ? (idx + 1) % enabled.Count : 0;
        _activePlayerNumber = enabled[nextIdx];

        _tokenHeldMs = 0;
        _hasValidInputSinceHandoff = false;
        _waitingForComboReleaseAfterHandoff = !bypassProtection;

        if (_config.HapticHandoff)
        {
            _hapticTargetPlayer = _activePlayerNumber;
            _hapticElapsedMs = 0;
        }

        // Clear any vote previously cast by the player who just became active
        _spectatorVotes.Remove(_activePlayerNumber);
        return _activePlayerNumber;
    }

    private void EnsureValidActivePlayer()
    {
        var enabled = GetEnabledPlayerNumbers();
        if (enabled.Count == 0)
        {
            _activePlayerNumber = 1;
            return;
        }

        if (!enabled.Contains(_activePlayerNumber))
            _activePlayerNumber = enabled[0];
    }

    private List<int> GetEnabledPlayerNumbers()
    {
        return _config.Players
            .Where(p => p.Enabled)
            .Select(p => p.PlayerNumber)
            .OrderBy(n => n)
            .ToList();
    }

    private IReadOnlyList<SpectatorVoteGroup> BuildVoteGroups()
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
                groups.Add(new SpectatorVoteGroup(key, voters));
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
