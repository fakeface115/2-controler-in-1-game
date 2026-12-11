using TwdHotseat.Core.Engine;
using TwdHotseat.Core.Models;
using Xunit;

namespace TwdHotseat.Tests;

public class HotseatEngineTests
{
    private static HotseatConfig CreateTestConfig() => new()
    {
        InitialMode = PlayMode.TurnBased,
        VoteTrigger = VoteTriggerMode.BackButton,
        TieBreaker = TieBreakerRule.Alternating,
        BorderlessFocusFreeze = true,
        FocusRestoreDelayMs = 100,
        VotePulseDurationMs = 120,
        RevealBannerDurationMs = 500,
        AutoRotateEveryNVotes = 2
    };

    [Fact]
    public void BlindVote_InterceptsButtonsUntilBothVote_ThenRestoresFocusAndPulsesWinner()
    {
        var engine = new HotseatEngine(CreateTestConfig());

        // Tap Back on P1 to trigger blind vote
        var r1 = engine.Step(GamepadState.Neutral.WithButton(GamepadButtons.Back, true), GamepadState.Neutral, 20);
        Assert.Equal(FocusAction.None, r1.FocusAction);

        var r2 = engine.Step(GamepadState.Neutral, GamepadState.Neutral, 20);
        Assert.Equal(FocusAction.StealFocusForVote, r2.FocusAction);
        Assert.Equal(VotePhase.Voting, r2.Snapshot.VotePhase);

        // P1 votes Y -> must NOT leak Y to virtual controller yet
        var r3 = engine.Step(GamepadState.Neutral.WithButton(GamepadButtons.Y, true), GamepadState.Neutral, 20);
        Assert.False(r3.VirtualOutput.HasButton(GamepadButtons.Y));
        Assert.Equal(VoteChoice.Y, r3.Snapshot.P1Vote);
        Assert.Null(r3.Snapshot.P2Vote);

        // P2 also votes Y -> unanimous -> restores game focus first
        var r4 = engine.Step(GamepadState.Neutral, GamepadState.Neutral.WithButton(GamepadButtons.Y, true), 20);
        Assert.Equal(FocusAction.RestoreGameFocus, r4.FocusAction);
        Assert.Equal(VotePhase.RestoringFocus, r4.Snapshot.VotePhase);
        Assert.False(r4.VirtualOutput.HasButton(GamepadButtons.Y));

        // Wait less than FocusRestoreDelayMs -> still neutral
        var r5 = engine.Step(GamepadState.Neutral, GamepadState.Neutral, 60);
        Assert.False(r5.VirtualOutput.HasButton(GamepadButtons.Y));

        // Cross FocusRestoreDelayMs -> enters PulsingChoice and presses Y
        var r6 = engine.Step(GamepadState.Neutral, GamepadState.Neutral, 50);
        Assert.Equal(VotePhase.PulsingChoice, r6.Snapshot.VotePhase);

        var r7 = engine.Step(GamepadState.Neutral, GamepadState.Neutral, 20);
        Assert.True(r7.VirtualOutput.HasButton(GamepadButtons.Y));

        // Complete pulse -> enters Revealing
        var r8 = engine.Step(GamepadState.Neutral, GamepadState.Neutral, 120);
        Assert.Equal(VotePhase.Revealing, r8.Snapshot.VotePhase);
        Assert.False(r8.VirtualOutput.HasButton(GamepadButtons.Y));
        Assert.Equal(1, r8.Snapshot.CompletedVotes);
    }

    [Fact]
    public void TieBreaker_Alternating_SwitchesAuthorityBetweenP1AndP2()
    {
        var cfg = CreateTestConfig();
        cfg.BorderlessFocusFreeze = false;
        cfg.FocusRestoreDelayMs = 0;
        var engine = new HotseatEngine(cfg);

        // Vote #1: P1 chooses X, P2 chooses B -> P1 holds initial tie-breaker -> X wins, next tie-breaker becomes P2
        engine.StartBlindVote();
        var s1 = engine.Step(
            GamepadState.Neutral.WithButton(GamepadButtons.X, true),
            GamepadState.Neutral.WithButton(GamepadButtons.B, true),
            16);

        Assert.Equal(VoteChoice.X, s1.Snapshot.WinningChoice);
        Assert.True(s1.Snapshot.WasTie);
        Assert.Equal(PlayerId.P1, s1.Snapshot.TieResolvedBy);
        Assert.Equal(PlayerId.P2, s1.Snapshot.NextTieBreaker);

        // Finish pulsing
        engine.Step(GamepadState.Neutral, GamepadState.Neutral, 150);

        // Vote #2: P1 chooses A, P2 chooses Y -> P2 holds tie-breaker -> Y wins, next tie-breaker returns to P1
        engine.StartBlindVote();
        var s2 = engine.Step(
            GamepadState.Neutral.WithButton(GamepadButtons.A, true),
            GamepadState.Neutral.WithButton(GamepadButtons.Y, true),
            16);

        Assert.Equal(VoteChoice.Y, s2.Snapshot.WinningChoice);
        Assert.True(s2.Snapshot.WasTie);
        Assert.Equal(PlayerId.P2, s2.Snapshot.TieResolvedBy);
        Assert.Equal(PlayerId.P1, s2.Snapshot.NextTieBreaker);
    }

    [Fact]
    public void AutoRotateAfterNVotes_SwitchesActiveCaptainAndPulsesRumble()
    {
        var cfg = CreateTestConfig();
        cfg.BorderlessFocusFreeze = false;
        cfg.AutoRotateEveryNVotes = 2;
        var engine = new HotseatEngine(cfg);

        Assert.Equal(PlayerId.P1, engine.CreateSnapshot().ActiveCaptain);

        // Vote 1
        engine.StartBlindVote();
        engine.Step(GamepadState.Neutral.WithButton(GamepadButtons.A, true), GamepadState.Neutral.WithButton(GamepadButtons.A, true), 16);
        engine.Step(GamepadState.Neutral, GamepadState.Neutral, 130); // finish pulse
        Assert.Equal(PlayerId.P1, engine.CreateSnapshot().ActiveCaptain);

        // Vote 2 -> triggers auto rotate to P2
        engine.StartBlindVote();
        engine.Step(GamepadState.Neutral.WithButton(GamepadButtons.B, true), GamepadState.Neutral.WithButton(GamepadButtons.B, true), 16);
        var afterRotate = engine.Step(GamepadState.Neutral, GamepadState.Neutral, 130);

        Assert.Equal(PlayerId.P2, afterRotate.Snapshot.ActiveCaptain);
        Assert.NotNull(afterRotate.P2OverrideRumble);
    }

    [Fact]
    public void StartPlusBackCombo_SwitchesTurnWithoutTriggeringVote()
    {
        var engine = new HotseatEngine(CreateTestConfig());
        Assert.Equal(PlayerId.P1, engine.CreateSnapshot().ActiveCaptain);

        var combo = GamepadState.Neutral
            .WithButton(GamepadButtons.Start, true)
            .WithButton(GamepadButtons.Back, true);

        var r1 = engine.Step(combo, GamepadState.Neutral, 20);
        Assert.Equal(PlayerId.P2, r1.Snapshot.ActiveCaptain);
        Assert.Equal(VotePhase.Idle, r1.Snapshot.VotePhase);

        // Release both -> should remain Idle (must not trigger blind vote)
        var r2 = engine.Step(GamepadState.Neutral, GamepadState.Neutral, 20);
        Assert.Equal(VotePhase.Idle, r2.Snapshot.VotePhase);
        Assert.Equal(FocusAction.None, r2.FocusAction);
    }

    [Fact]
    public void L3PlusR3Combo_TogglesQteSplitModeB()
    {
        var engine = new HotseatEngine(CreateTestConfig());
        Assert.Equal(PlayMode.TurnBased, engine.CreateSnapshot().Mode);

        var thumbs = GamepadState.Neutral
            .WithButton(GamepadButtons.LeftThumb, true)
            .WithButton(GamepadButtons.RightThumb, true);

        var r1 = engine.Step(GamepadState.Neutral, thumbs, 20);
        Assert.Equal(PlayMode.QteSplitModeB, r1.Snapshot.Mode);

        // Release and press again to toggle back
        engine.Step(GamepadState.Neutral, GamepadState.Neutral, 20);
        var r2 = engine.Step(thumbs, GamepadState.Neutral, 20);
        Assert.Equal(PlayMode.TurnBased, r2.Snapshot.Mode);
    }
}
