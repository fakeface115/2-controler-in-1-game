using TwdHotseat.Core.Models;

namespace TwdHotseat.Core.Engine;

/// <summary>
/// Pure functions for remapping physical XInput states and combining two players
/// into a single virtual 1P Xbox 360 state.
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

    public static GamepadState ApplyRemap(GamepadState raw, GamepadRemapConfig? remap)
    {
        if (remap is null)
            return raw;

        GamepadButtons mappedButtons = GamepadButtons.None;
        foreach (var srcBtn in GamepadRemapConfig.StandardButtons)
        {
            if (!raw.HasButton(srcBtn))
                continue;

            var target = remap.PhysicalToVirtual.TryGetValue(srcBtn, out var t) ? t : srcBtn;
            mappedButtons |= target;
        }

        short lx = raw.LeftThumbX;
        short ly = raw.LeftThumbY;
        short rx = raw.RightThumbX;
        short ry = raw.RightThumbY;

        if (remap.SwapLeftRightSticks)
        {
            (lx, rx) = (rx, lx);
            (ly, ry) = (ry, ly);
        }

        if (remap.InvertLeftStickY) ly = NegateAxis(ly);
        if (remap.InvertRightStickY) ry = NegateAxis(ry);

        return new GamepadState(
            Buttons: mappedButtons,
            LeftTrigger: raw.LeftTrigger,
            RightTrigger: raw.RightTrigger,
            LeftThumbX: lx,
            LeftThumbY: ly,
            RightThumbX: rx,
            RightThumbY: ry);
    }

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
        int deadzone,
        SplitLayoutConfig? splitLayout = null)
    {
        var leftPlayer = ApplyStickDeadzone(swapHalves ? p2 : p1, deadzone);
        var rightPlayer = ApplyStickDeadzone(swapHalves ? p1 : p2, deadzone);

        if (splitLayout is null)
        {
            var defaultButtons = (leftPlayer.Buttons & LeftHalfButtons) | (rightPlayer.Buttons & RightHalfButtons);
            return new GamepadState(
                Buttons: defaultButtons,
                LeftTrigger: leftPlayer.LeftTrigger,
                RightTrigger: rightPlayer.RightTrigger,
                LeftThumbX: leftPlayer.LeftThumbX,
                LeftThumbY: leftPlayer.LeftThumbY,
                RightThumbX: rightPlayer.RightThumbX,
                RightThumbY: rightPlayer.RightThumbY);
        }

        GamepadButtons buttons = GamepadButtons.None;
        foreach (var btn in GamepadRemapConfig.StandardButtons)
        {
            var defaultOwner = (LeftHalfButtons & btn) != 0 ? SplitOwner.LeftHalf : SplitOwner.RightHalf;
            var owner = splitLayout.ButtonOwners.GetValueOrDefault(btn, defaultOwner);

            bool pressed = owner switch
            {
                SplitOwner.LeftHalf => leftPlayer.HasButton(btn),
                SplitOwner.RightHalf => rightPlayer.HasButton(btn),
                SplitOwner.Both => leftPlayer.HasButton(btn) || rightPlayer.HasButton(btn),
                _ => false
            };

            if (pressed)
                buttons |= btn;
        }

        var (lx, ly) = ResolveStick(leftPlayer.LeftThumbX, leftPlayer.LeftThumbY, rightPlayer.LeftThumbX, rightPlayer.LeftThumbY, splitLayout.LeftStickOwner);
        var (rx, ry) = ResolveStick(leftPlayer.RightThumbX, leftPlayer.RightThumbY, rightPlayer.RightThumbX, rightPlayer.RightThumbY, splitLayout.RightStickOwner);

        byte lt = ResolveTrigger(leftPlayer.LeftTrigger, rightPlayer.LeftTrigger, splitLayout.LeftTriggerOwner);
        byte rt = ResolveTrigger(leftPlayer.RightTrigger, rightPlayer.RightTrigger, splitLayout.RightTriggerOwner);

        return new GamepadState(
            Buttons: buttons,
            LeftTrigger: lt,
            RightTrigger: rt,
            LeftThumbX: lx,
            LeftThumbY: ly,
            RightThumbX: rx,
            RightThumbY: ry);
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

    private static (short X, short Y) ResolveStick(short lx, short ly, short rx, short ry, SplitOwner owner) => owner switch
    {
        SplitOwner.LeftHalf => (lx, ly),
        SplitOwner.RightHalf => (rx, ry),
        SplitOwner.Both => (PickLargerAxis(lx, rx), PickLargerAxis(ly, ry)),
        _ => (0, 0)
    };

    private static byte ResolveTrigger(byte leftVal, byte rightVal, SplitOwner owner) => owner switch
    {
        SplitOwner.LeftHalf => leftVal,
        SplitOwner.RightHalf => rightVal,
        SplitOwner.Both => Math.Max(leftVal, rightVal),
        _ => 0
    };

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

    private static short NegateAxis(short v)
    {
        return v == short.MinValue ? short.MaxValue : (short)-v;
    }

    public static GamepadButtons VoteChoiceToButton(VoteChoice choice, IReadOnlyList<VoteSlotBinding>? voteSlots = null)
    {
        int idx = (int)choice;
        if (voteSlots is not null && idx >= 0 && idx < voteSlots.Count)
            return voteSlots[idx].OutputButton;

        return choice switch
        {
            VoteChoice.Y => GamepadButtons.Y,
            VoteChoice.X => GamepadButtons.X,
            VoteChoice.A => GamepadButtons.A,
            VoteChoice.B => GamepadButtons.B,
            _ => GamepadButtons.A
        };
    }
}
