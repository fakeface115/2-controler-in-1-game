namespace TwdHotseat.Core.Models;

public sealed class HotseatConfig
{
    public string ProfileName { get; set; } = "行尸走肉：终极版 (默认)";

    public int P1Slot { get; set; } = 0;
    public int P2Slot { get; set; } = 1;
    public string P1Name { get; set; } = "玩家 1";
    public string P2Name { get; set; } = "玩家 2";
    public ControllerLabelStyle P1LabelStyle { get; set; } = ControllerLabelStyle.Auto;
    public ControllerLabelStyle P2LabelStyle { get; set; } = ControllerLabelStyle.Auto;

    /// <summary>
    /// Additional XInput controllers (e.g. P3 on slot 2) for 3+ player voting.
    /// </summary>
    public List<ExtraControllerConfig> ExtraControllers { get; set; } = [];

    /// <summary>
    /// Enables local LAN web server so extra players can vote from their phone browsers.
    /// </summary>
    public bool EnableWebVoting { get; set; } = true;
    public int WebVotePort { get; set; } = 17890;

    public PlayMode InitialMode { get; set; } = PlayMode.TurnBased;
    public bool SwapModeBHalves { get; set; } = false;

    public VoteTriggerMode VoteTrigger { get; set; } = VoteTriggerMode.BackButton;
    public TieBreakerRule TieBreaker { get; set; } = TieBreakerRule.Alternating;

    /// <summary>
    /// Custom button / combo bindings (editable via GUI by pressing controller buttons).
    /// </summary>
    public GamepadButtons VoteTriggerCombo { get; set; } = GamepadButtons.Back;
    public GamepadButtons ModeToggleCombo { get; set; } = GamepadButtons.LeftThumb | GamepadButtons.RightThumb;
    public GamepadButtons SwitchTurnCombo { get; set; } = GamepadButtons.Start | GamepadButtons.Back;

    /// <summary>
    /// Per-player physical->virtual button & stick remapping.
    /// </summary>
    public GamepadRemapConfig P1Remap { get; set; } = new();
    public GamepadRemapConfig P2Remap { get; set; } = new();

    /// <summary>
    /// Custom QTE Mode B left/right/both ownership rules.
    /// </summary>
    public SplitLayoutConfig SplitLayout { get; set; } = new();

    /// <summary>
    /// Four blind-vote slots (what button players press to vote -> what button virtual 1P outputs).
    /// </summary>
    public List<VoteSlotBinding> VoteSlots { get; set; } = CreateDefaultVoteSlots();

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
    /// Enables tactile short vibration buzz when switching captain or mode, and game rumble forwarding.
    /// </summary>
    public bool EnableHandoffBuzz { get; set; } = true;
    public bool ForwardGameRumble { get; set; } = true;

    /// <summary>
    /// Transient in-game overlay HUD settings.
    /// </summary>
    public bool OverlayEnabled { get; set; } = true;
    public OverlayAnchor OverlayAnchor { get; set; } = OverlayAnchor.BottomRight;
    public double OverlayCustomLeft { get; set; } = -1;
    public double OverlayCustomTop { get; set; } = -1;
    public double OverlayScale { get; set; } = 1.0;
    public double OverlayOpacity { get; set; } = 0.95;
    public double OverlayEdgeMargin { get; set; } = 18.0;
    public bool OverlayShowModeTag { get; set; } = true;
    public bool OverlayShowHandoffBanner { get; set; } = true;
    public int OverlayBannerDurationMs { get; set; } = 2800;

    /// <summary>
    /// Stick deadzone threshold (0-32767) used to prevent minor analog drift when combining sticks.
    /// </summary>
    public int StickDeadzone { get; set; } = 4500;

    /// <summary>
    /// Process name hint for auto-locating the game window.
    /// </summary>
    public string TargetProcessHint { get; set; } = "WDC";

    public static List<VoteSlotBinding> CreateDefaultVoteSlots() =>
    [
        new VoteSlotBinding { Label = "选项 1 (上)", InputButton = GamepadButtons.Y, OutputButton = GamepadButtons.Y },
        new VoteSlotBinding { Label = "选项 2 (左)", InputButton = GamepadButtons.X, OutputButton = GamepadButtons.X },
        new VoteSlotBinding { Label = "选项 3 (下)", InputButton = GamepadButtons.A, OutputButton = GamepadButtons.A },
        new VoteSlotBinding { Label = "选项 4 (右)", InputButton = GamepadButtons.B, OutputButton = GamepadButtons.B }
    ];
}
