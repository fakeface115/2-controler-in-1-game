using TwdHotseat.Core.Engine;
using TwdHotseat.Core.Models;
using Xunit;

namespace TwdHotseat.Tests;

public class CustomMappingAndProfileTests
{
    [Fact]
    public void BindVirtualToPhysical_SwapsExistingBindingsCleanly()
    {
        var remap = new GamepadRemapConfig();
        remap.BindVirtualToPhysical(GamepadButtons.A, GamepadButtons.B);

        Assert.Equal(GamepadButtons.B, remap.GetPhysicalSourceForVirtual(GamepadButtons.A));
        Assert.Equal(GamepadButtons.A, remap.GetPhysicalSourceForVirtual(GamepadButtons.B));

        var raw = GamepadState.Neutral.WithButton(GamepadButtons.B, true);
        var mapped = InputCombiner.ApplyRemap(raw, remap);

        Assert.True(mapped.HasButton(GamepadButtons.A));
        Assert.False(mapped.HasButton(GamepadButtons.B));
    }

    [Fact]
    public void ApplyRemap_SwapsSticksAndInvertsYSafelyIncludingMinShort()
    {
        var remap = new GamepadRemapConfig
        {
            SwapLeftRightSticks = true,
            InvertLeftStickY = true,
            InvertRightStickY = true
        };

        var raw = new GamepadState(
            GamepadButtons.None,
            0, 0,
            LeftThumbX: 12000, LeftThumbY: short.MinValue,
            RightThumbX: -8000, RightThumbY: 15000);

        var mapped = InputCombiner.ApplyRemap(raw, remap);

        Assert.Equal(-8000, mapped.LeftThumbX);
        Assert.Equal(-15000, mapped.LeftThumbY);
        Assert.Equal(12000, mapped.RightThumbX);
        Assert.Equal(short.MaxValue, mapped.RightThumbY);
    }

    [Fact]
    public void CustomSplitLayout_AllowsBothPlayersToShareSpecificButtonInModeB()
    {
        var layout = new SplitLayoutConfig();
        layout.ButtonOwners[GamepadButtons.A] = SplitOwner.Both;
        layout.RightTriggerOwner = SplitOwner.LeftHalf;

        var p1 = new GamepadState(GamepadButtons.A | GamepadButtons.LeftShoulder, 0, 200, 10000, 0, 0, 0);
        var p2 = new GamepadState(GamepadButtons.X, 0, 50, 0, 0, 12000, 0);

        var combined = InputCombiner.CombineQteSplitModeB(p1, p2, swapHalves: false, deadzone: 4000, layout);

        Assert.True(combined.HasButton(GamepadButtons.A));
        Assert.True(combined.HasButton(GamepadButtons.X));
        Assert.True(combined.HasButton(GamepadButtons.LeftShoulder));
        Assert.Equal(200, combined.RightTrigger);
    }

    [Fact]
    public void CustomVoteSlotsAndComboTrigger_WorkEndToEnd()
    {
        var cfg = new HotseatConfig
        {
            BorderlessFocusFreeze = false,
            VoteTrigger = VoteTriggerMode.CustomCombo,
            VoteTriggerCombo = GamepadButtons.LeftShoulder | GamepadButtons.RightShoulder,
            VotePulseDurationMs = 100
        };
        cfg.VoteSlots[0] = new VoteSlotBinding
        {
            Label = "上选项",
            InputButton = GamepadButtons.DPadUp,
            OutputButton = GamepadButtons.Y
        };

        var engine = new HotseatEngine(cfg);

        // Trigger vote via custom combo LB+RB
        var trigger = GamepadState.Neutral
            .WithButton(GamepadButtons.LeftShoulder, true)
            .WithButton(GamepadButtons.RightShoulder, true);

        var r1 = engine.Step(trigger, GamepadState.Neutral, 16);
        Assert.Equal(VotePhase.Voting, r1.Snapshot.VotePhase);

        // Both vote DPadUp -> slot 0 -> outputs Y
        engine.Step(
            GamepadState.Neutral.WithButton(GamepadButtons.DPadUp, true),
            GamepadState.Neutral.WithButton(GamepadButtons.DPadUp, true),
            16);

        var pulsing = engine.Step(GamepadState.Neutral, GamepadState.Neutral, 20);
        Assert.Equal(VotePhase.PulsingChoice, pulsing.Snapshot.VotePhase);
        Assert.True(pulsing.VirtualOutput.HasButton(GamepadButtons.Y));
    }

    [Fact]
    public void ProfileStore_SavesLoadsAndDeletesCustomProfile()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "TwdHotseatTests_" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new ProfileStore(tempDir);
            var presets = store.LoadAll();
            Assert.True(presets.Count >= 3);

            var custom = new HotseatConfig
            {
                ProfileName = "CustomTestGame",
                TargetProcessHint = "MyGame"
            };
            custom.P2Remap.BindVirtualToPhysical(GamepadButtons.A, GamepadButtons.X);
            custom.SplitLayout.ButtonOwners[GamepadButtons.B] = SplitOwner.Both;

            store.Save(custom);
            var reloaded = store.LoadAll().Single(p => p.ProfileName == "CustomTestGame");

            Assert.Equal("MyGame", reloaded.TargetProcessHint);
            Assert.Equal(GamepadButtons.X, reloaded.P2Remap.GetPhysicalSourceForVirtual(GamepadButtons.A));
            Assert.Equal(SplitOwner.Both, reloaded.SplitLayout.ButtonOwners[GamepadButtons.B]);

            Assert.True(store.Delete("CustomTestGame"));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }
}
