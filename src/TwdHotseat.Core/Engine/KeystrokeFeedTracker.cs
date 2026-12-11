using TwdHotseat.Core.Models;

namespace TwdHotseat.Core.Engine;

/// <summary>
/// Extracts discrete, noise-filtered keystroke events from raw controller states:
/// digital button rising edges, >40% analog stick cardinal deflections, and >40% trigger pulls.
/// </summary>
public sealed class KeystrokeFeedTracker
{
    private const double StickEngageThreshold = 0.40 * 32767.0;  // 40%
    private const double StickReleaseThreshold = 0.25 * 32767.0; // 25% hysteresis
    private const byte TriggerEngageThreshold = 102;             // >40% of 255
    private const byte TriggerReleaseThreshold = 64;             // <25% hysteresis

    private sealed class PlayerTrackerState
    {
        public GamepadState PrevState;
        public string? ActiveLeftDir;
        public string? ActiveRightDir;
        public bool LeftTriggerActive;
        public bool RightTriggerActive;
    }

    private static readonly GamepadButtons[] TrackedButtons =
    [
        GamepadButtons.A,
        GamepadButtons.B,
        GamepadButtons.X,
        GamepadButtons.Y,
        GamepadButtons.LeftShoulder,
        GamepadButtons.RightShoulder,
        GamepadButtons.DPadUp,
        GamepadButtons.DPadDown,
        GamepadButtons.DPadLeft,
        GamepadButtons.DPadRight,
        GamepadButtons.Start,
        GamepadButtons.Back,
        GamepadButtons.LeftThumb,
        GamepadButtons.RightThumb
    ];

    private readonly Dictionary<int, PlayerTrackerState> _trackers = [];

    public List<OverlayKeystrokeEvent> Sample(
        int playerNumber,
        GamepadState current,
        ControllerLabelStyle labelStyle,
        long timestampMs,
        string? playerDisplayName = null)
    {
        if (!_trackers.TryGetValue(playerNumber, out var st))
        {
            st = new PlayerTrackerState();
            _trackers[playerNumber] = st;
        }

        var events = new List<OverlayKeystrokeEvent>();
        string playerLabel = string.IsNullOrWhiteSpace(playerDisplayName) ? $"{playerNumber}P" : playerDisplayName.Trim();

        // 1. Digital buttons (rising edge only)
        foreach (var btn in TrackedButtons)
        {
            if (current.HasButton(btn) && !st.PrevState.HasButton(btn))
            {
                string keycap = FormatKeycap(btn, labelStyle);
                events.Add(new OverlayKeystrokeEvent(
                    playerNumber,
                    playerLabel,
                    DedupeKey: $"BTN:{btn}",
                    DisplayKeycap: keycap,
                    TimestampMs: timestampMs));
            }
        }

        // 2. Left Stick (>40% deflection)
        var lsDir = UpdateStickDirection(current.LeftThumbX, current.LeftThumbY, ref st.ActiveLeftDir);
        if (lsDir is not null)
        {
            events.Add(new OverlayKeystrokeEvent(
                playerNumber,
                playerLabel,
                DedupeKey: $"LS:{lsDir}",
                DisplayKeycap: $"LS {lsDir}",
                TimestampMs: timestampMs));
        }

        // 3. Right Stick (>40% deflection)
        var rsDir = UpdateStickDirection(current.RightThumbX, current.RightThumbY, ref st.ActiveRightDir);
        if (rsDir is not null)
        {
            events.Add(new OverlayKeystrokeEvent(
                playerNumber,
                playerLabel,
                DedupeKey: $"RS:{rsDir}",
                DisplayKeycap: $"RS {rsDir}",
                TimestampMs: timestampMs));
        }

        // 4. Left & Right Triggers (>40%)
        if (UpdateTrigger(current.LeftTrigger, ref st.LeftTriggerActive, out int ltPct))
        {
            events.Add(new OverlayKeystrokeEvent(
                playerNumber,
                playerLabel,
                DedupeKey: "TRG:LT",
                DisplayKeycap: $"LT {ltPct}%",
                TimestampMs: timestampMs));
        }

        if (UpdateTrigger(current.RightTrigger, ref st.RightTriggerActive, out int rtPct))
        {
            events.Add(new OverlayKeystrokeEvent(
                playerNumber,
                playerLabel,
                DedupeKey: "TRG:RT",
                DisplayKeycap: $"RT {rtPct}%",
                TimestampMs: timestampMs));
        }

        st.PrevState = current;
        return events;
    }

    public void Reset() => _trackers.Clear();

    private static string? UpdateStickDirection(short x, short y, ref string? activeDir)
    {
        double mag = Math.Sqrt((double)x * x + (double)y * y);

        if (activeDir is not null)
        {
            if (mag < StickReleaseThreshold)
            {
                activeDir = null;
                return null;
            }
        }

        if (mag <= StickEngageThreshold)
            return null;

        string dir = Math.Abs((int)x) >= Math.Abs((int)y)
            ? (x >= 0 ? "→" : "←")
            : (y >= 0 ? "↑" : "↓");

        if (dir == activeDir)
            return null;

        activeDir = dir;
        return dir;
    }

    private static bool UpdateTrigger(byte value, ref bool active, out int percent)
    {
        if (active && value < TriggerReleaseThreshold)
        {
            active = false;
            percent = 0;
            return false;
        }

        if (!active && value > TriggerEngageThreshold)
        {
            active = true;
            percent = (int)Math.Round(value / 255.0 * 100.0);
            return true;
        }

        percent = 0;
        return false;
    }

    public static string FormatKeycap(GamepadButtons btn, ControllerLabelStyle style)
    {
        if (style == ControllerLabelStyle.PlayStation)
        {
            return btn switch
            {
                GamepadButtons.Y => "△",
                GamepadButtons.X => "□",
                GamepadButtons.A => "×",
                GamepadButtons.B => "○",
                GamepadButtons.LeftShoulder => "L1",
                GamepadButtons.RightShoulder => "R1",
                GamepadButtons.Back => "Share",
                GamepadButtons.Start => "Options",
                GamepadButtons.LeftThumb => "L3",
                GamepadButtons.RightThumb => "R3",
                GamepadButtons.DPadUp => "↑",
                GamepadButtons.DPadDown => "↓",
                GamepadButtons.DPadLeft => "←",
                GamepadButtons.DPadRight => "→",
                _ => btn.ToString()
            };
        }

        if (style == ControllerLabelStyle.Nintendo)
        {
            return btn switch
            {
                GamepadButtons.Y => "X",
                GamepadButtons.X => "Y",
                GamepadButtons.A => "B",
                GamepadButtons.B => "A",
                GamepadButtons.LeftShoulder => "L",
                GamepadButtons.RightShoulder => "R",
                GamepadButtons.Back => "-",
                GamepadButtons.Start => "+",
                GamepadButtons.LeftThumb => "LS",
                GamepadButtons.RightThumb => "RS",
                GamepadButtons.DPadUp => "↑",
                GamepadButtons.DPadDown => "↓",
                GamepadButtons.DPadLeft => "←",
                GamepadButtons.DPadRight => "→",
                _ => btn.ToString()
            };
        }

        return btn switch
        {
            GamepadButtons.LeftShoulder => "LB",
            GamepadButtons.RightShoulder => "RB",
            GamepadButtons.LeftThumb => "L3",
            GamepadButtons.RightThumb => "R3",
            GamepadButtons.DPadUp => "↑",
            GamepadButtons.DPadDown => "↓",
            GamepadButtons.DPadLeft => "←",
            GamepadButtons.DPadRight => "→",
            _ => btn.ToString()
        };
    }
}
