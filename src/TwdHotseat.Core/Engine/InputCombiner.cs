using TwdHotseat.Core.Models;

namespace TwdHotseat.Core.Engine;

/// <summary>
/// Pure functions for combining two physical XInput states into a single virtual 1P Xbox 360 state.
/// </summary>
public static class InputCombiner
{
    public const GamepadButtons LeftHalfButtons =
        GamepadButtons.DPadUp |
        GamepadButtons.DPadDown |
        GamepadButtons.DPadLeft |
        GamepadButtons.DPadRight |
        GamepadButtons.LeftShoulder |
        GamepadButtons.LeftThumb |
        GamepadButtons.Start;

    public const GamepadButtons RightHalfButtons =
        GamepadButtons.A |
        GamepadButtons.B |
        GamepadButtons.X |
        GamepadButtons.Y |
        GamepadButtons.RightShoulder |
        GamepadButtons.RightThumb;

    public static GamepadState CombineTurnBased(
        GamepadState p1,
        GamepadState p2,
        PlayerId activeCaptain,
        int deadzone)
    {
        var chosen = activeCaptain == PlayerId.P1 ? p1 : p2;
        return ApplyStickDeadzone(chosen, deadzone);
    }

    public static GamepadState CombineQteSplitModeB(
        GamepadState p1,
        GamepadState p2,
        bool swapHalves,
        int deadzone)
    {
        var leftPlayer = ApplyStickDeadzone(swapHalves ? p2 : p1, deadzone);
        var rightPlayer = ApplyStickDeadzone(swapHalves ? p1 : p2, deadzone);

        var buttons = (leftPlayer.Buttons & LeftHalfButtons) | (rightPlayer.Buttons & RightHalfButtons);

        return new GamepadState(
            Buttons: buttons,
            LeftTrigger: leftPlayer.LeftTrigger,
            RightTrigger: rightPlayer.RightTrigger,
            LeftThumbX: leftPlayer.LeftThumbX,
            LeftThumbY: leftPlayer.LeftThumbY,
            RightThumbX: rightPlayer.RightThumbX,
            RightThumbY: rightPlayer.RightThumbY);
    }

    public static GamepadState CombineCoopMerge(GamepadState p1, GamepadState p2, int deadzone)
    {
        var s1 = ApplyStickDeadzone(p1, deadzone);
        var s2 = ApplyStickDeadzone(p2, deadzone);

        var buttons = (s1.Buttons | s2.Buttons) & ~GamepadButtons.Back;

        return new GamepadState(
            Buttons: buttons,
            LeftTrigger: Math.Max(s1.LeftTrigger, s2.LeftTrigger),
            RightTrigger: Math.Max(s1.RightTrigger, s2.RightTrigger),
            LeftThumbX: PickLargerAxis(s1.LeftThumbX, s2.LeftThumbX),
            LeftThumbY: PickLargerAxis(s1.LeftThumbY, s2.LeftThumbY),
            RightThumbX: PickLargerAxis(s1.RightThumbX, s2.RightThumbX),
            RightThumbY: PickLargerAxis(s1.RightThumbY, s2.RightThumbY));
    }

    public static GamepadState ApplyStickDeadzone(GamepadState state, int deadzone)
    {
        if (deadzone <= 0)
            return state;

        var (lx, ly) = ApplyCircularDeadzone(state.LeftThumbX, state.LeftThumbY, deadzone);
        var (rx, ry) = ApplyCircularDeadzone(state.RightThumbX, state.RightThumbY, deadzone);

        return state with
        {
            LeftThumbX = lx,
            LeftThumbY = ly,
            RightThumbX = rx,
            RightThumbY = ry
        };
    }

    private static (short X, short Y) ApplyCircularDeadzone(short x, short y, int deadzone)
    {
        double magSq = (double)x * x + (double)y * y;
        if (magSq <= (double)deadzone * deadzone)
            return (0, 0);
        return (x, y);
    }

    private static short PickLargerAxis(short a, short b)
    {
        return Math.Abs((int)a) >= Math.Abs((int)b) ? a : b;
    }

    public static GamepadButtons VoteChoiceToButton(VoteChoice choice) => choice switch
    {
        VoteChoice.Y => GamepadButtons.Y,
        VoteChoice.X => GamepadButtons.X,
        VoteChoice.A => GamepadButtons.A,
        VoteChoice.B => GamepadButtons.B,
        _ => GamepadButtons.A
    };
}
