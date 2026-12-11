using TwdHotseat.Core.Engine;
using TwdHotseat.Core.Models;
using Xunit;

namespace TwdHotseat.Tests;

public class HotseatCoordinatorTests
{
    private static MergerConfig CreateThreePlayerConfig() => new()
    {
        Mode = ControlMode.StoryHotseat,
        VotingMode = VotingMode.SoftSuggestion,
        AntiConsecutivePass = true,
        BatonCooldownMs = 3000,
        HapticHandoff = true,
        StickDeadzonePercent = 10,
        TriggerThresholdPercent = 10,
        Players =
        [
            new PlayerSlotConfig { PlayerNumber = 1, Nickname = "1P", Enabled = true, XInputSlot = 0 },
            new PlayerSlotConfig { PlayerNumber = 2, Nickname = "2P", Enabled = true, XInputSlot = 1 },
            new PlayerSlotConfig { PlayerNumber = 3, Nickname = "3P", Enabled = true, XInputSlot = 2 },
            new PlayerSlotConfig { PlayerNumber = 4, Nickname = "4P", Enabled = false, XInputSlot = 3 }
        ]
    };

    [Fact]
    public void BatonPass_RespectsAntiConsecutivePassCooldownAndRequiresValidInput()
    {
        var cfg = CreateThreePlayerConfig();
        var coord = new HotseatCoordinator(cfg);

        var passCombo = GamepadState.Neutral.WithButton(GamepadButtons.LeftShoulder | GamepadButtons.RightShoulder, true);

        // Advance time 3000ms for initial 1P, then press LB+RB -> passes 1P -> 2P
        coord.Step(new Dictionary<int, GamepadState>(), 3000);
        var r1 = coord.Step(new Dictionary<int, GamepadState> { [1] = passCombo }, 4);
        Assert.Equal(2, r1.HandoffToPlayerNumber);
        Assert.Equal(2, r1.ActivePlayerNumber);

        // Release combo
        coord.Step(new Dictionary<int, GamepadState>(), 4);

        // Wait 3000ms WITHOUT any valid input on 2P -> trying LB+RB must be blocked!
        coord.Step(new Dictionary<int, GamepadState>(), 3000);
        var blockedNoInput = coord.Step(new Dictionary<int, GamepadState> { [2] = passCombo }, 4);
        Assert.Null(blockedNoInput.HandoffToPlayerNumber);
        Assert.Equal(2, blockedNoInput.ActivePlayerNumber);
        Assert.NotNull(blockedNoInput.BlockedPassToast);

        // Release, perform a valid input (press A on 2P), then pass -> succeeds 2P -> 3P!
        coord.Step(new Dictionary<int, GamepadState>(), 4);
        coord.Step(new Dictionary<int, GamepadState> { [2] = GamepadState.Neutral.WithButton(GamepadButtons.A, true) }, 4);
        coord.Step(new Dictionary<int, GamepadState>(), 4);

        var r2 = coord.Step(new Dictionary<int, GamepadState> { [2] = passCombo }, 4);
        Assert.Equal(3, r2.HandoffToPlayerNumber);
        Assert.Equal(3, r2.ActivePlayerNumber);
    }

    [Fact]
    public void BatonPass_EmitsDoubleFullPowerHapticPulseExclusivelyToNewActivePlayer()
    {
        var cfg = CreateThreePlayerConfig();
        var coord = new HotseatCoordinator(cfg);
        coord.Step(new Dictionary<int, GamepadState>(), 3000);

        var passCombo = GamepadState.Neutral.WithButton(GamepadButtons.LeftShoulder | GamepadButtons.RightShoulder, true);
        var handoff = coord.Step(new Dictionary<int, GamepadState> { [1] = passCombo }, 4);

        Assert.Equal(2, handoff.ActivePlayerNumber);
        Assert.Equal(new RumbleState(255, 255), handoff.HapticOverrides[2]);
        Assert.False(handoff.HapticOverrides.ContainsKey(1));

        // 200ms later -> enters 90ms OFF gap
        var offGap = coord.Step(new Dictionary<int, GamepadState>(), 200);
        Assert.Equal(RumbleState.Zero, offGap.HapticOverrides[2]);

        // 90ms later -> enters second 200ms ON pulse
        var on2 = coord.Step(new Dictionary<int, GamepadState>(), 90);
        Assert.Equal(new RumbleState(255, 255), on2.HapticOverrides[2]);

        // 205ms later -> haptic finishes cleanly
        var done = coord.Step(new Dictionary<int, GamepadState>(), 205);
        Assert.Equal(RumbleState.Zero, done.HapticOverrides[2]);
    }

    [Fact]
    public void SpectatorVoting_GroupsByButton_OverwritesAndAutoClearsOnActiveFaceButton()
    {
        var cfg = CreateThreePlayerConfig();
        var coord = new HotseatCoordinator(cfg);

        // 2P votes A, 3P votes A (grouped: [A] 2P 3P)
        var s1 = coord.Step(new Dictionary<int, GamepadState>
        {
            [2] = GamepadState.Neutral.WithButton(GamepadButtons.A, true),
            [3] = GamepadState.Neutral.WithButton(GamepadButtons.A, true)
        }, 4);

        Assert.Single(s1.VoteGroups);
        Assert.Equal("A", s1.VoteGroups[0].ButtonLabel);
        Assert.Equal([2, 3], s1.VoteGroups[0].PlayerNumbers);
        // Spectators must NOT leak A into virtual output
        Assert.False(s1.OutputFrame.Output.HasButton(GamepadButtons.A));

        // Release, wait >200ms debounce, 3P changes vote to DPadUp (↑)
        coord.Step(new Dictionary<int, GamepadState>(), 250);
        var s2 = coord.Step(new Dictionary<int, GamepadState>
        {
            [3] = GamepadState.Neutral.WithButton(GamepadButtons.DPadUp, true)
        }, 4);

        Assert.Equal(2, s2.VoteGroups.Count);
        Assert.Equal("A", s2.VoteGroups[0].ButtonLabel);
        Assert.Equal([2], s2.VoteGroups[0].PlayerNumbers);
        Assert.Equal("↑", s2.VoteGroups[1].ButtonLabel);
        Assert.Equal([3], s2.VoteGroups[1].PlayerNumbers);

        // Active player 1P presses B -> immediately clears all spectator votes!
        var s3 = coord.Step(new Dictionary<int, GamepadState>
        {
            [1] = GamepadState.Neutral.WithButton(GamepadButtons.B, true)
        }, 4);
        Assert.Empty(s3.VoteGroups);
        Assert.True(s3.OutputFrame.Output.HasButton(GamepadButtons.B));
    }

    [Fact]
    public void ControlModes_QteRescueSplitKeyAndFreeMerge_ProduceExpectedOutputsAndProvenance()
    {
        var states = new Dictionary<int, GamepadState>
        {
            [1] = new GamepadState(GamepadButtons.Y | GamepadButtons.LeftShoulder, 180, 0, 15000, 0, 0, 0),
            [2] = new GamepadState(GamepadButtons.A | GamepadButtons.RightShoulder, 0, 220, 0, 0, 16000, -16000)
        };
        int[] enabled = [1, 2];

        // QTE Rescue: sticks/triggers locked to active 1P, but 2P's A passes through with provenance [2P]
        var qte = InputMerger.Merge(ControlMode.QteRescue, 1, states, enabled);
        Assert.True(qte.Output.HasButton(GamepadButtons.Y));
        Assert.True(qte.Output.HasButton(GamepadButtons.A));
        Assert.Equal(0, qte.Output.RightTrigger); // 2P's RT locked out
        Assert.Equal(2, qte.Provenance.ButtonSources[GamepadButtons.A]);

        // Split-Key: 1P (LS + Y + LB + LT), 2P (RS + A + RB + RT)
        var split = InputMerger.Merge(ControlMode.SplitKey, 1, states, enabled);
        Assert.Equal(15000, split.Output.LeftThumbX);
        Assert.Equal(16000, split.Output.RightThumbX);
        Assert.Equal(180, split.Output.LeftTrigger);
        Assert.Equal(220, split.Output.RightTrigger);
        Assert.Equal(1, split.Provenance.LeftStickSource);
        Assert.Equal(2, split.Provenance.RightStickSource);

        // Free Merge: all inputs summed/unioned
        var free = InputMerger.Merge(ControlMode.FreeMerge, 1, states, enabled);
        Assert.True(free.Output.HasButton(GamepadButtons.Y | GamepadButtons.A | GamepadButtons.LeftShoulder | GamepadButtons.RightShoulder));
        Assert.Equal(180, free.Output.LeftTrigger);
        Assert.Equal(220, free.Output.RightTrigger);
    }

    [Fact]
    public void HardcoreVoting_LockInNoRegrets_InputLockout_EarlyResolutionAndAutoExecute()
    {
        var cfg = CreateThreePlayerConfig();
        cfg.VotingMode = VotingMode.HardcoreLockIn;
        cfg.VoteTrigger = VoteTriggerKind.ViewPlusStart;
        cfg.VoteStartGraceMs = 120;
        cfg.VoteExecutePulseMs = 120;
        cfg.Players[0].Nickname = "小明";
        cfg.Players[1].Nickname = "小红";
        cfg.Players[2].Nickname = "阿强";

        var coord = new HotseatCoordinator(cfg);

        // 1P holds A BEFORE voting opens (must not lock in prematurely!)
        // AND all enabled voters (1, 2, 3) receive the 250ms Vote-Open alert vibration
        var preHeld = GamepadState.Neutral.WithButton(GamepadButtons.A | GamepadButtons.Back | GamepadButtons.Start, true);
        var openStep = coord.Step(new Dictionary<int, GamepadState> { [1] = preHeld }, 10);
        Assert.NotNull(openStep.HardcoreVote);
        Assert.True(openStep.HardcoreVote!.IsVoting);
        Assert.Equal(GamepadState.Neutral, openStep.OutputFrame.Output); // Input Lockout
        Assert.Equal(new RumbleState(255, 255), openStep.HapticOverrides[1]);
        Assert.Equal(new RumbleState(255, 255), openStep.HapticOverrides[2]);
        Assert.Equal(new RumbleState(255, 255), openStep.HapticOverrides[3]);

        // Release keys and let 250ms vote-open buzz finish + opening grace window pass; movement must STILL be locked out
        var afterBuzz = coord.Step(new Dictionary<int, GamepadState>(), 255);
        Assert.Equal(RumbleState.Zero, afterBuzz.HapticOverrides[1]);
        var moveAttempt = coord.Step(new Dictionary<int, GamepadState>
        {
            [1] = new GamepadState(GamepadButtons.None, 0, 0, 28000, 0, 0, 0)
        }, 10);
        Assert.Equal(GamepadState.Neutral, moveAttempt.OutputFrame.Output);
        Assert.Empty(moveAttempt.HardcoreVote!.LockedGroups);

        // 1P locks B (receives 120ms lock-in confirm pulse), 2P locks X, then 1P tries to cheat & change to A (must be ignored!)
        var v1 = coord.Step(new Dictionary<int, GamepadState>
        {
            [1] = GamepadState.Neutral.WithButton(GamepadButtons.B, true),
            [2] = GamepadState.Neutral.WithButton(GamepadButtons.X, true)
        }, 10);
        Assert.Equal(new RumbleState(255, 255), v1.HapticOverrides[1]);
        Assert.Equal(new RumbleState(255, 255), v1.HapticOverrides[2]);
        Assert.Equal(2, v1.HardcoreVote!.LockedCount);
        Assert.Contains("小明", v1.HardcoreVote.LockedGroups.SelectMany(g => g.PlayerNames!));

        coord.Step(new Dictionary<int, GamepadState>(), 10);
        var regretAttempt = coord.Step(new Dictionary<int, GamepadState>
        {
            [1] = GamepadState.Neutral.WithButton(GamepadButtons.A, true)
        }, 10);
        Assert.Equal(2, regretAttempt.HardcoreVote!.LockedCount); // Still B for 1P!

        // 3P votes B -> ALL 3 enabled players locked -> Instant Early Resolution & Auto-Execute B!
        var resolved = coord.Step(new Dictionary<int, GamepadState>
        {
            [3] = GamepadState.Neutral.WithButton(GamepadButtons.B, true)
        }, 10);
        Assert.Null(resolved.HardcoreVote);
        Assert.NotNull(resolved.HardcoreOutcome);
        Assert.Equal(GamepadButtons.B, resolved.HardcoreOutcome!.WinningButton);
        Assert.False(resolved.HardcoreOutcome.WasTieBreaker);
        Assert.True(resolved.OutputFrame.Output.HasButton(GamepadButtons.B));

        // After 120ms pulse completes, winning button releases cleanly (KeyUp)
        var afterPulse = coord.Step(new Dictionary<int, GamepadState>(), 130);
        Assert.False(afterPulse.OutputFrame.Output.HasButton(GamepadButtons.B));
    }

    [Fact]
    public void HardcoreVoting_TieBreakerAndZeroVotes_WorkDeterministically()
    {
        var cfg = new MergerConfig
        {
            Mode = ControlMode.StoryHotseat,
            VotingMode = VotingMode.HardcoreLockIn,
            VoteTrigger = VoteTriggerKind.ViewSingle,
            HardcoreVoteDurationMs = 3000,
            VoteStartGraceMs = 0,
            TieBreakerRule = VoteTieBreakerRule.Random,
            Players =
            [
                new PlayerSlotConfig { PlayerNumber = 1, Nickname = "甲", Enabled = true, XInputSlot = 0 },
                new PlayerSlotConfig { PlayerNumber = 2, Nickname = "乙", Enabled = true, XInputSlot = 1 }
            ]
        };

        // Tie-breaker always picks index 1 ([A, Y] -> Y)
        var coord = new HotseatCoordinator(cfg, tieBreakerNext: _ => 1);

        coord.Step(new Dictionary<int, GamepadState> { [1] = GamepadState.Neutral.WithButton(GamepadButtons.Back, true) }, 4);
        coord.Step(new Dictionary<int, GamepadState>(), 10);

        var tie = coord.Step(new Dictionary<int, GamepadState>
        {
            [1] = GamepadState.Neutral.WithButton(GamepadButtons.A, true),
            [2] = GamepadState.Neutral.WithButton(GamepadButtons.Y, true)
        }, 10);

        Assert.NotNull(tie.HardcoreOutcome);
        Assert.True(tie.HardcoreOutcome!.WasTieBreaker);
        Assert.Equal(GamepadButtons.Y, tie.HardcoreOutcome.WinningButton);
        Assert.True(tie.OutputFrame.Output.HasButton(GamepadButtons.Y));

        // Let pulse finish & cooldown expire, open a vote and cast ZERO votes -> resumes safely
        coord.Step(new Dictionary<int, GamepadState>(), 500);
        coord.TriggerHardcoreVoteFromUi();
        var opened = coord.Step(new Dictionary<int, GamepadState>(), 10);
        Assert.NotNull(opened.HardcoreVote);

        var expired = coord.Step(new Dictionary<int, GamepadState>(), 3000);
        Assert.NotNull(expired.HardcoreOutcome);
        Assert.True(expired.HardcoreOutcome!.ZeroVotes);
        Assert.Null(expired.HardcoreOutcome.WinningButton);
        Assert.Equal(GamepadState.Neutral, expired.OutputFrame.Output);
    }

    [Fact]
    public void KeystrokeFeedTracker_PropagatesCustomPlayerNickname()
    {
        var tracker = new KeystrokeFeedTracker();
        var events = tracker.Sample(1, GamepadState.Neutral.WithButton(GamepadButtons.X, true), ControllerLabelStyle.Xbox, 100, "小明");
        Assert.Single(events);
        Assert.Equal("小明", events[0].PlayerLabel);
        Assert.Equal("X", events[0].DisplayKeycap);
    }

    [Fact]
    public void HardcoreVoting_ActivePlayerOnlyPermission_BlocksSpectatorTrigger()
    {
        var cfg = CreateThreePlayerConfig();
        cfg.VotingMode = VotingMode.HardcoreLockIn;
        cfg.VoteTrigger = VoteTriggerKind.ViewPlusStart;
        cfg.VoteTriggerPermission = VoteTriggerPermission.ActivePlayerOnly;
        cfg.Players[0].Nickname = "小明";
        cfg.Players[1].Nickname = "小红";
        cfg.Players[2].Nickname = "阿强";

        var coord = new HotseatCoordinator(cfg);
        var triggerCombo = GamepadState.Neutral.WithButton(GamepadButtons.Back | GamepadButtons.Start, true);

        // 2P (spectator) tries to open vote while 1P is active -> MUST be blocked without freezing 1P's A press!
        var blocked = coord.Step(new Dictionary<int, GamepadState>
        {
            [1] = GamepadState.Neutral.WithButton(GamepadButtons.A, true),
            [2] = triggerCombo
        }, 10);

        Assert.Null(blocked.HardcoreVote);
        Assert.True(blocked.OutputFrame.Output.HasButton(GamepadButtons.A));
        Assert.NotNull(blocked.BlockedPassToast);
        Assert.Contains("小明", blocked.BlockedPassToast);

        // Release and have active 1P trigger -> opens cleanly with initiator & pending voters populated
        coord.Step(new Dictionary<int, GamepadState>(), 10);
        var opened = coord.Step(new Dictionary<int, GamepadState> { [1] = triggerCombo }, 10);

        Assert.NotNull(opened.HardcoreVote);
        Assert.Equal(1, opened.HardcoreVote!.InitiatorPlayerNumber);
        Assert.Equal("小明", opened.HardcoreVote.InitiatorName);
        Assert.Equal(["小明", "小红", "阿强"], opened.HardcoreVote.PendingVoterNames);
    }

    [Fact]
    public void HardcoreVoting_AllPlayersPermission_AllowsSpectatorWithCooldownAndTracksPendingVoters()
    {
        var cfg = CreateThreePlayerConfig();
        cfg.VotingMode = VotingMode.HardcoreLockIn;
        cfg.VoteTrigger = VoteTriggerKind.ViewPlusStart;
        cfg.VoteTriggerPermission = VoteTriggerPermission.AllPlayers;
        cfg.SpectatorVoteCooldownMs = 8000;
        cfg.VoteStartGraceMs = 0;
        cfg.Players[0].Nickname = "小明";
        cfg.Players[1].Nickname = "小红";
        cfg.Players[2].Enabled = false;

        var coord = new HotseatCoordinator(cfg);
        var triggerCombo = GamepadState.Neutral.WithButton(GamepadButtons.Back | GamepadButtons.Start, true);

        // 2P (spectator) opens vote -> succeeds!
        var opened = coord.Step(new Dictionary<int, GamepadState> { [2] = triggerCombo }, 10);
        Assert.NotNull(opened.HardcoreVote);
        Assert.Equal(2, opened.HardcoreVote!.InitiatorPlayerNumber);
        Assert.Equal("小红", opened.HardcoreVote.InitiatorName);
        Assert.Equal(["小明", "小红"], opened.HardcoreVote.PendingVoterNames);

        // Release, then 1P locks A -> pending list narrows to only 小红
        coord.Step(new Dictionary<int, GamepadState>(), 10);
        var afterP1 = coord.Step(new Dictionary<int, GamepadState>
        {
            [1] = GamepadState.Neutral.WithButton(GamepadButtons.A, true)
        }, 10);
        Assert.Equal(["小红"], afterP1.HardcoreVote!.PendingVoterNames);

        // 2P locks A -> resolves early
        var resolved = coord.Step(new Dictionary<int, GamepadState>
        {
            [2] = GamepadState.Neutral.WithButton(GamepadButtons.A, true)
        }, 10);
        Assert.NotNull(resolved.HardcoreOutcome);

        // Let execute pulse and 400ms global guard pass (1000ms < 8000ms spectator cooldown)
        coord.Step(new Dictionary<int, GamepadState>(), 1000);

        // 2P tries to spam another vote immediately -> blocked by spectator cooldown!
        var spamBlocked = coord.Step(new Dictionary<int, GamepadState> { [2] = triggerCombo }, 10);
        Assert.Null(spamBlocked.HardcoreVote);
        Assert.NotNull(spamBlocked.BlockedPassToast);
        Assert.Contains("冷却", spamBlocked.BlockedPassToast);

        // Release and wait out the remaining cooldown -> 2P can trigger again
        coord.Step(new Dictionary<int, GamepadState>(), 7500);
        var allowedAgain = coord.Step(new Dictionary<int, GamepadState> { [2] = triggerCombo }, 10);
        Assert.NotNull(allowedAgain.HardcoreVote);
    }

    [Fact]
    public void BatonPass_SkipsDisconnectedEnabledPlayer3P_CyclesOnlyConnectedPlayers()
    {
        var cfg = CreateThreePlayerConfig(); // 1P, 2P, 3P all Enabled = true
        cfg.AntiConsecutivePass = false;
        var coord = new HotseatCoordinator(cfg);

        var connected = new HashSet<int> { 1, 2 }; // Only 2 physical controllers plugged in!
        var passCombo = GamepadState.Neutral.WithButton(GamepadButtons.LeftShoulder | GamepadButtons.RightShoulder, true);

        var r1 = coord.Step(new Dictionary<int, GamepadState> { [1] = passCombo }, 10, connected);
        Assert.Equal(2, r1.ActivePlayerNumber);

        coord.Step(new Dictionary<int, GamepadState>(), 10, connected);

        // 2P passes baton -> MUST skip disconnected 3P and return to 1P!
        var r2 = coord.Step(new Dictionary<int, GamepadState> { [2] = passCombo }, 10, connected);
        Assert.Equal(1, r2.ActivePlayerNumber);
    }

    [Fact]
    public void HardcoreVoting_UnlimitedDuration_DoesNotExpireOverTime_ResolvesWhenAllLockIn()
    {
        var cfg = CreateThreePlayerConfig();
        cfg.VotingMode = VotingMode.HardcoreLockIn;
        cfg.HardcoreVoteDurationMs = 0; // Unlimited
        cfg.VoteStartGraceMs = 0;
        cfg.Players[2].Enabled = false;

        var coord = new HotseatCoordinator(cfg);
        coord.TriggerHardcoreVoteFromUi();
        var opened = coord.Step(new Dictionary<int, GamepadState>(), 10);
        Assert.NotNull(opened.HardcoreVote);
        Assert.Equal(0, opened.HardcoreVote!.TotalMs);

        // Even after 30 seconds of discussion, voting stays open without timing out
        var after30s = coord.Step(new Dictionary<int, GamepadState>(), 30000);
        Assert.NotNull(after30s.HardcoreVote);
        Assert.True(after30s.HardcoreVote!.IsVoting);

        // Once 1P and 2P lock in, immediately resolves and executes
        var resolved = coord.Step(new Dictionary<int, GamepadState>
        {
            [1] = GamepadState.Neutral.WithButton(GamepadButtons.X, true),
            [2] = GamepadState.Neutral.WithButton(GamepadButtons.X, true)
        }, 10);
        Assert.Null(resolved.HardcoreVote);
        Assert.NotNull(resolved.HardcoreOutcome);
        Assert.Equal(GamepadButtons.X, resolved.HardcoreOutcome!.WinningButton);
    }
}
