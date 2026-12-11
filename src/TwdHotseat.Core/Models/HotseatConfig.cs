namespace TwdHotseat.Core.Models;

public sealed class HotseatConfig
{
    public int P1Slot { get; set; } = 0;
    public int P2Slot { get; set; } = 1;

    public PlayMode InitialMode { get; set; } = PlayMode.TurnBased;
    public bool SwapModeBHalves { get; set; } = false;

    public VoteTriggerMode VoteTrigger { get; set; } = VoteTriggerMode.BackButton;
    public TieBreakerRule TieBreaker { get; set; } = TieBreakerRule.Alternating;

    /// <summary>
    /// When enabled, starting a vote steals window focus briefly so borderless TWD freezes while keeping choices visible.
    /// </summary>
    public bool BorderlessFocusFreeze { get; set; } = true;

    /// <summary>
    /// Milliseconds to wait after restoring game window focus before pulsing the winning vote button.
    /// </summary>
    public int FocusRestoreDelayMs { get; set; } = 130;

    /// <summary>
    /// How long the winning vote button is held down on the virtual controller (ms).
    /// </summary>
    public int VotePulseDurationMs { get; set; } = 140;

    /// <summary>
    /// How long the revealed vote result banner stays visible on the HUD (ms).
    /// </summary>
    public int RevealBannerDurationMs { get; set; } = 2800;

    /// <summary>
    /// Optional vote timeout in milliseconds (0 = no timeout, wait until both players vote).
    /// </summary>
    public int VoteTimeoutMs { get; set; } = 0;

    /// <summary>
    /// Automatically swap active captain / Mode B halves after this many completed votes (0 = disabled).
    /// </summary>
    public int AutoRotateEveryNVotes { get; set; } = 2;

    /// <summary>
    /// Optional timer in seconds to auto-swap captain during TurnBased exploration (0 = disabled).
    /// </summary>
    public int AutoRotateMinutes { get; set; } = 0;

    /// <summary>
    /// Stick deadzone threshold (0-32767) used to prevent minor analog drift when combining sticks.
    /// </summary>
    public int StickDeadzone { get; set; } = 4500;

    /// <summary>
    /// Process name hint for auto-locating the game window.
    /// </summary>
    public string TargetProcessHint { get; set; } = "WDC";
}
