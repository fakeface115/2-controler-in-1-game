using TwdHotseat.Core.Engine;
using TwdHotseat.Core.Models;
using Xunit;

namespace TwdHotseat.Tests;

public class HotseatCoordinatorTests
{
    private static MergerConfig CreateThreePlayerConfig() => new()
    {
        Mode = ControlMode.StoryHotseat,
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
    public void BatonPass_EmitsDoubleShortHapticPulse80_60_80ExclusivelyToNewActivePlayer()
    {
        var cfg = CreateThreePlayerConfig();
        var coord = new HotseatCoordinator(cfg);
        coord.Step(new Dictionary<int, GamepadState>(), 3000);

        var passCombo = GamepadState.Neutral.WithButton(GamepadButtons.LeftShoulder | GamepadButtons.RightShoulder, true);
        var handoff = coord.Step(new Dictionary<int, GamepadState> { [1] = passCombo }, 4);

        Assert.Equal(2, handoff.ActivePlayerNumber);
        Assert.True(handoff.HapticOverrides.TryGetValue(2, out var p2Pulse1) && p2Pulse1!.Value.LargeMotor > 0);
        Assert.False(handoff.HapticOverrides.ContainsKey(1));

        // 80ms later -> enters 60ms OFF gap
        var offGap = coord.Step(new Dictionary<int, GamepadState>(), 80);
        Assert.Equal(RumbleState.Zero, offGap.HapticOverrides[2]);

        // 60ms later -> enters second 80ms ON pulse
        var on2 = coord.Step(new Dictionary<int, GamepadState>(), 60);
        Assert.True(on2.HapticOverrides[2]!.Value.LargeMotor > 0);

        // 85ms later -> haptic finishes cleanly
        var done = coord.Step(new Dictionary<int, GamepadState>(), 85);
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
}
