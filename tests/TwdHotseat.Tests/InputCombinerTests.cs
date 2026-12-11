using TwdHotseat.Core.Engine;
using TwdHotseat.Core.Models;
using Xunit;

namespace TwdHotseat.Tests;

public class InputCombinerTests
{
    [Fact]
    public void TurnBased_ForwardsOnlyActiveCaptain_MutesOtherPlayer()
    {
        var p1 = new GamepadState(GamepadButtons.A | GamepadButtons.LeftShoulder, 120, 0, 15000, -10000, 0, 0);
        var p2 = new GamepadState(GamepadButtons.B | GamepadButtons.Y, 0, 255, -20000, 20000, 12000, 12000);

        var outP1 = InputCombiner.CombineTurnBased(p1, p2, PlayerId.P1, deadzone: 4000);
        Assert.True(outP1.HasButton(GamepadButtons.A));
        Assert.False(outP1.HasButton(GamepadButtons.B));
        Assert.Equal(15000, outP1.LeftThumbX);
        Assert.Equal(0, outP1.RightTrigger);

        var outP2 = InputCombiner.CombineTurnBased(p1, p2, PlayerId.P2, deadzone: 4000);
        Assert.True(outP2.HasButton(GamepadButtons.B));
        Assert.False(outP2.HasButton(GamepadButtons.A));
        Assert.Equal(-20000, outP2.LeftThumbX);
        Assert.Equal(255, outP2.RightTrigger);
    }

    [Fact]
    public void QteSplitModeB_Normal_P1ControlsLeftHalf_P2ControlsRightHalf()
    {
        // P1 tries to press A (right half - should be blocked) + LeftStick + LB + LT
        var p1 = new GamepadState(
            GamepadButtons.A | GamepadButtons.LeftShoulder | GamepadButtons.DPadUp,
            LeftTrigger: 200, RightTrigger: 250,
            LeftThumbX: 18000, LeftThumbY: -9000,
            RightThumbX: 30000, RightThumbY: 30000);

        // P2 tries to press LB (left half - should be blocked) + X + RB + RT + RightStick
        var p2 = new GamepadState(
            GamepadButtons.LeftShoulder | GamepadButtons.X | GamepadButtons.RightShoulder,
            LeftTrigger: 111, RightTrigger: 222,
            LeftThumbX: -30000, LeftThumbY: -30000,
            RightThumbX: -12000, RightThumbY: 14000);

        var combined = InputCombiner.CombineQteSplitModeB(p1, p2, swapHalves: false, deadzone: 4000);

        // Left half from P1
        Assert.Equal(18000, combined.LeftThumbX);
        Assert.Equal(-9000, combined.LeftThumbY);
        Assert.Equal(200, combined.LeftTrigger);
        Assert.True(combined.HasButton(GamepadButtons.LeftShoulder));
        Assert.True(combined.HasButton(GamepadButtons.DPadUp));
        Assert.False(combined.HasButton(GamepadButtons.A)); // P1's A must be blocked

        // Right half from P2
        Assert.Equal(-12000, combined.RightThumbX);
        Assert.Equal(14000, combined.RightThumbY);
        Assert.Equal(222, combined.RightTrigger);
        Assert.True(combined.HasButton(GamepadButtons.X));
        Assert.True(combined.HasButton(GamepadButtons.RightShoulder));
    }

    [Fact]
    public void QteSplitModeB_Swapped_P2ControlsLeftHalf_P1ControlsRightHalf()
    {
        var p1 = new GamepadState(GamepadButtons.Y | GamepadButtons.LeftShoulder, 50, 180, 10000, 0, 22000, 0);
        var p2 = new GamepadState(GamepadButtons.DPadLeft | GamepadButtons.A, 190, 20, -25000, 0, -5000, 0);

        var combined = InputCombiner.CombineQteSplitModeB(p1, p2, swapHalves: true, deadzone: 4000);

        Assert.Equal(-25000, combined.LeftThumbX);
        Assert.Equal(190, combined.LeftTrigger);
        Assert.True(combined.HasButton(GamepadButtons.DPadLeft));
        Assert.False(combined.HasButton(GamepadButtons.LeftShoulder));

        Assert.Equal(22000, combined.RightThumbX);
        Assert.Equal(180, combined.RightTrigger);
        Assert.True(combined.HasButton(GamepadButtons.Y));
        Assert.False(combined.HasButton(GamepadButtons.A));
    }

    [Fact]
    public void Deadzone_ZeroesSmallAnalogDrift()
    {
        var drifted = new GamepadState(GamepadButtons.None, 0, 0, 2500, -3000, 4600, 0);
        var clean = InputCombiner.ApplyStickDeadzone(drifted, deadzone: 4500);

        Assert.Equal(0, clean.LeftThumbX);
        Assert.Equal(0, clean.LeftThumbY);
        Assert.Equal(4600, clean.RightThumbX);
    }
}
