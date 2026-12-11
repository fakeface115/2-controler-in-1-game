namespace TwdHotseat.Core.Models;

public enum PlayerId
{
    P1 = 0,
    P2 = 1
}

public enum PlayMode
{
    /// <summary>
    /// Only the active captain's full controller is forwarded; the other player is muted.
    /// </summary>
    TurnBased = 0,

    /// <summary>
    /// QTE Mode B: One player handles the left half (Left Stick, D-Pad, LB, LT, L3),
    /// and the other handles the right half (Right Stick, A/B/X/Y, RB, RT, R3).
    /// </summary>
    QteSplitModeB = 1,

    /// <summary>
    /// Optional emergency merge: buttons from both players are OR-merged, sticks take larger magnitude.
    /// </summary>
    CoopMerge = 2
}

public enum VoteChoice
{
    Y = 0,
    X = 1,
    A = 2,
    B = 3
}

public enum TieBreakerRule
{
    /// <summary>
    /// Alternating authority: if P1 breaks this tie, P2 breaks the next tie.
    /// </summary>
    Alternating = 0,

    /// <summary>
    /// Random choice between the two tied votes.
    /// </summary>
    Random = 1,

    /// <summary>
    /// Always follow the current active captain's choice.
    /// </summary>
    ActiveCaptain = 2
}

public enum VoteTriggerMode
{
    /// <summary>
    /// Pressing Back/View on either controller triggers/cancels blind vote.
    /// </summary>
    BackButton = 0,

    /// <summary>
    /// Pressing LB + RB simultaneously on either controller triggers/cancels blind vote.
    /// </summary>
    LbPlusRb = 1,

    /// <summary>
    /// Keyboard hotkey only (F8).
    /// </summary>
    KeyboardOnly = 2,

    /// <summary>
    /// User-captured custom button or combo on either controller.
    /// </summary>
    CustomCombo = 3
}

public enum ControllerBrandKind
{
    Unknown = 0,
    Xbox = 1,
    PlayStation = 2,
    Nintendo = 3,
    EightBitDo = 4,
    Logitech = 5,
    GenericXInput = 6
}

public enum ControllerLabelStyle
{
    Auto = 0,
    Xbox = 1,
    PlayStation = 2,
    Nintendo = 3
}

public enum VotePhase
{
    Idle = 0,
    Voting = 1,
    RestoringFocus = 2,
    PulsingChoice = 3,
    Revealing = 4
}

public enum FocusAction
{
    None = 0,
    StealFocusForVote = 1,
    RestoreGameFocus = 2
}
