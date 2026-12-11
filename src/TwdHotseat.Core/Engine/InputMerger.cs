using TwdHotseat.Core.Models;

namespace TwdHotseat.Core.Engine;

/// <summary>
/// Pure input merger supporting all 4 control modes with calibration (stick deadzone % and trigger threshold %)
/// and per-control source provenance tags (e.g., A [1P], RT [2P]).
/// </summary>
public static class InputMerger
{
    public static readonly GamepadButtons FaceButtonsMask =
        GamepadButtons.A | GamepadButtons.B | GamepadButtons.X | GamepadButtons.Y;

    public static readonly GamepadButtons Split1PButtons =
        GamepadButtons.DPadUp | GamepadButtons.DPadDown | GamepadButtons.DPadLeft | GamepadButtons.DPadRight |
        GamepadButtons.X | GamepadButtons.Y |
        GamepadButtons.LeftShoulder | GamepadButtons.LeftThumb | GamepadButtons.Start | GamepadButtons.Back;

    public static readonly GamepadButtons Split2PButtons =
        GamepadButtons.A | GamepadButtons.B | GamepadButtons.RightShoulder | GamepadButtons.RightThumb;

    public static GamepadState Calibrate(GamepadState raw, int stickDeadzonePercent, int triggerThresholdPercent)
    {
        int deadzone = (int)Math.Round(Math.Clamp(stickDeadzonePercent, 0, 60) / 100.0 * 32767.0);
        byte trigThresh = (byte)Math.Round(Math.Clamp(triggerThresholdPercent, 0, 80) / 100.0 * 255.0);

        var (lx, ly) = ApplyDeadzone(raw.LeftThumbX, raw.LeftThumbY, deadzone);
        var (rx, ry) = ApplyDeadzone(raw.RightThumbX, raw.RightThumbY, deadzone);

        byte lt = raw.LeftTrigger <= trigThresh ? (byte)0 : raw.LeftTrigger;
        byte rt = raw.RightTrigger <= trigThresh ? (byte)0 : raw.RightTrigger;

        return new GamepadState(raw.Buttons, lt, rt, lx, ly, rx, ry);
    }

    public static MergedOutputFrame Merge(
        ControlMode mode,
        int activePlayerNumber,
        IReadOnlyDictionary<int, GamepadState> calibratedByPlayer,
        IReadOnlyList<int> enabledPlayersOrdered)
    {
        return mode switch
        {
            ControlMode.QteRescue => MergeQteRescue(activePlayerNumber, calibratedByPlayer, enabledPlayersOrdered),
            ControlMode.SplitKey => MergeSplitKey(activePlayerNumber, calibratedByPlayer, enabledPlayersOrdered),
            ControlMode.FreeMerge => MergeFree(calibratedByPlayer, enabledPlayersOrdered),
            _ => MergeStoryHotseat(activePlayerNumber, calibratedByPlayer)
        };
    }

    private static MergedOutputFrame MergeStoryHotseat(
        int activePlayerNumber,
        IReadOnlyDictionary<int, GamepadState> states)
    {
        states.TryGetValue(activePlayerNumber, out var activeState);
        var btnSources = new Dictionary<GamepadButtons, int>();

        foreach (var btn in GamepadRemapConfig.StandardButtons)
        {
            if (activeState.HasButton(btn))
                btnSources[btn] = activePlayerNumber;
        }

        var prov = new OutputProvenance(
            LeftStickSource: IsStickActive(activeState.LeftThumbX, activeState.LeftThumbY) ? activePlayerNumber : null,
            RightStickSource: IsStickActive(activeState.RightThumbX, activeState.RightThumbY) ? activePlayerNumber : null,
            LeftTriggerSource: activeState.LeftTrigger > 0 ? activePlayerNumber : null,
            RightTriggerSource: activeState.RightTrigger > 0 ? activePlayerNumber : null,
            ButtonSources: btnSources);

        return new MergedOutputFrame(activeState, prov);
    }

    private static MergedOutputFrame MergeQteRescue(
        int activePlayerNumber,
        IReadOnlyDictionary<int, GamepadState> states,
        IReadOnlyList<int> enabledPlayers)
    {
        states.TryGetValue(activePlayerNumber, out var activeState);
        var btnSources = new Dictionary<GamepadButtons, int>();

        GamepadButtons outputButtons = activeState.Buttons & ~FaceButtonsMask;
        foreach (var btn in GamepadRemapConfig.StandardButtons)
        {
            if ((btn & FaceButtonsMask) != 0) continue;
            if (activeState.HasButton(btn))
                btnSources[btn] = activePlayerNumber;
        }

        // Face buttons A/B/X/Y pass through from all enabled players (active player preferred for provenance)
        var checkOrder = BuildPriorityOrder(activePlayerNumber, enabledPlayers);
        foreach (var btn in new[] { GamepadButtons.A, GamepadButtons.B, GamepadButtons.X, GamepadButtons.Y })
        {
            foreach (int p in checkOrder)
            {
                if (states.TryGetValue(p, out var st) && st.HasButton(btn))
                {
                    outputButtons |= btn;
                    btnSources[btn] = p;
                    break;
                }
            }
        }

        var outState = activeState with { Buttons = outputButtons };
        var prov = new OutputProvenance(
            LeftStickSource: IsStickActive(outState.LeftThumbX, outState.LeftThumbY) ? activePlayerNumber : null,
            RightStickSource: IsStickActive(outState.RightThumbX, outState.RightThumbY) ? activePlayerNumber : null,
            LeftTriggerSource: outState.LeftTrigger > 0 ? activePlayerNumber : null,
            RightTriggerSource: outState.RightTrigger > 0 ? activePlayerNumber : null,
            ButtonSources: btnSources);

        return new MergedOutputFrame(outState, prov);
    }

    private static MergedOutputFrame MergeSplitKey(
        int activePlayerNumber,
        IReadOnlyDictionary<int, GamepadState> states,
        IReadOnlyList<int> enabledPlayers)
    {
        int pLeft = enabledPlayers.Count > 0 ? enabledPlayers[0] : activePlayerNumber;
        int pRight = enabledPlayers.Count > 1 ? enabledPlayers[1] : pLeft;

        states.TryGetValue(pLeft, out var sLeft);
        states.TryGetValue(pRight, out var sRight);

        GamepadButtons buttons = (sLeft.Buttons & Split1PButtons) | (sRight.Buttons & Split2PButtons);
        var btnSources = new Dictionary<GamepadButtons, int>();
        foreach (var btn in GamepadRemapConfig.StandardButtons)
        {
            if ((btn & Split1PButtons) != 0 && sLeft.HasButton(btn))
                btnSources[btn] = pLeft;
            else if ((btn & Split2PButtons) != 0 && sRight.HasButton(btn))
                btnSources[btn] = pRight;
        }

        // Extra 3P/4P players can still chime in with face buttons if 3+ players enabled
        for (int i = 2; i < enabledPlayers.Count; i++)
        {
            int extraP = enabledPlayers[i];
            if (!states.TryGetValue(extraP, out var sExtra)) continue;
            var face = sExtra.Buttons & FaceButtonsMask;
            if (face != 0)
            {
                buttons |= face;
                foreach (var fb in new[] { GamepadButtons.A, GamepadButtons.B, GamepadButtons.X, GamepadButtons.Y })
                {
                    if (sExtra.HasButton(fb) && !btnSources.ContainsKey(fb))
                        btnSources[fb] = extraP;
                }
            }
        }

        var outState = new GamepadState(
            Buttons: buttons,
            LeftTrigger: sLeft.LeftTrigger,
            RightTrigger: sRight.RightTrigger,
            LeftThumbX: sLeft.LeftThumbX,
            LeftThumbY: sLeft.LeftThumbY,
            RightThumbX: sRight.RightThumbX,
            RightThumbY: sRight.RightThumbY);

        var prov = new OutputProvenance(
            LeftStickSource: IsStickActive(outState.LeftThumbX, outState.LeftThumbY) ? pLeft : null,
            RightStickSource: IsStickActive(outState.RightThumbX, outState.RightThumbY) ? pRight : null,
            LeftTriggerSource: outState.LeftTrigger > 0 ? pLeft : null,
            RightTriggerSource: outState.RightTrigger > 0 ? pRight : null,
            ButtonSources: btnSources);

        return new MergedOutputFrame(outState, prov);
    }

    private static MergedOutputFrame MergeFree(
        IReadOnlyDictionary<int, GamepadState> states,
        IReadOnlyList<int> enabledPlayers)
    {
        GamepadButtons buttons = GamepadButtons.None;
        byte lt = 0, rt = 0;
        int? ltSrc = null, rtSrc = null;
        int sumLx = 0, sumLy = 0, sumRx = 0, sumRy = 0;
        int? lsSrc = null, rsSrc = null;
        double maxLsMag = 0, maxRsMag = 0;
        var btnSources = new Dictionary<GamepadButtons, int>();

        foreach (int p in enabledPlayers)
        {
            if (!states.TryGetValue(p, out var st)) continue;

            buttons |= st.Buttons;
            foreach (var btn in GamepadRemapConfig.StandardButtons)
            {
                if (st.HasButton(btn) && !btnSources.ContainsKey(btn))
                    btnSources[btn] = p;
            }

            if (st.LeftTrigger > lt) { lt = st.LeftTrigger; ltSrc = p; }
            if (st.RightTrigger > rt) { rt = st.RightTrigger; rtSrc = p; }

            sumLx += st.LeftThumbX;
            sumLy += st.LeftThumbY;
            sumRx += st.RightThumbX;
            sumRy += st.RightThumbY;

            double lMag = (double)st.LeftThumbX * st.LeftThumbX + (double)st.LeftThumbY * st.LeftThumbY;
            if (lMag > maxLsMag && IsStickActive(st.LeftThumbX, st.LeftThumbY))
            {
                maxLsMag = lMag;
                lsSrc = p;
            }

            double rMag = (double)st.RightThumbX * st.RightThumbX + (double)st.RightThumbY * st.RightThumbY;
            if (rMag > maxRsMag && IsStickActive(st.RightThumbX, st.RightThumbY))
            {
                maxRsMag = rMag;
                rsSrc = p;
            }
        }

        var outState = new GamepadState(
            Buttons: buttons,
            LeftTrigger: lt,
            RightTrigger: rt,
            LeftThumbX: ClampAxis(sumLx),
            LeftThumbY: ClampAxis(sumLy),
            RightThumbX: ClampAxis(sumRx),
            RightThumbY: ClampAxis(sumRy));

        var prov = new OutputProvenance(lsSrc, rsSrc, ltSrc, rtSrc, btnSources);
        return new MergedOutputFrame(outState, prov);
    }

    private static List<int> BuildPriorityOrder(int first, IReadOnlyList<int> all)
    {
        var list = new List<int>(all.Count + 1) { first };
        foreach (int p in all)
        {
            if (p != first) list.Add(p);
        }
        return list;
    }

    private static (short X, short Y) ApplyDeadzone(short x, short y, int deadzone)
    {
        if (deadzone <= 0) return (x, y);
        double magSq = (double)x * x + (double)y * y;
        return magSq <= (double)deadzone * deadzone ? ((short)0, (short)0) : (x, y);
    }

    private static bool IsStickActive(short x, short y) => x != 0 || y != 0;

    private static short ClampAxis(int v) => (short)Math.Clamp(v, short.MinValue, short.MaxValue);
}
