using TwdHotseat.Core.Native;

namespace TwdHotseat.Core.Models;

public enum ControlMode
{
    StoryHotseat = 0,
    QteRescue = 1,
    SplitKey = 2,
    FreeMerge = 3
}

public enum VotingMode
{
    Disabled = 0,
    SoftSuggestion = 1,
    HardcoreLockIn = 2
}

public enum VoteTriggerKind
{
    ViewPlusStart = 0,
    ViewHold = 1,
    ViewSingle = 2
}

public enum VoteTriggerPermission
{
    ActivePlayerOnly = 0,
    AllPlayers = 1
}

public enum VoteTieBreakerRule
{
    Random = 0,
    ActivePlayerWins = 1
}

public sealed class PlayerSlotConfig
{
    public int PlayerNumber { get; set; } // 1..3 (Windows XInput max 3 physical + 1 ViGEm virtual)
    public string Nickname { get; set; } = "玩家";
    public bool Enabled { get; set; }
    public int XInputSlot { get; set; } = -1;

    public string EffectiveName => string.IsNullOrWhiteSpace(Nickname) ? $"{PlayerNumber}P" : Nickname.Trim();
}

public sealed class MergerConfig
{
    public const int MaxPhysicalPlayers = 3;

    public ControlMode Mode { get; set; } = ControlMode.StoryHotseat;
    public VotingMode VotingMode { get; set; } = VotingMode.HardcoreLockIn;
    public VoteTriggerKind VoteTrigger { get; set; } = VoteTriggerKind.ViewPlusStart;
    public VoteTriggerPermission VoteTriggerPermission { get; set; } = VoteTriggerPermission.ActivePlayerOnly;
    public int SpectatorVoteCooldownMs { get; set; } = 8000;
    public int HardcoreVoteDurationMs { get; set; } = 3000;
    public int VoteStartGraceMs { get; set; } = 120;
    public int VoteExecutePulseMs { get; set; } = 120;
    public VoteTieBreakerRule TieBreakerRule { get; set; } = VoteTieBreakerRule.Random;
    public bool AllowDPadVote { get; set; } = false;
    public bool VoteOpenHaptic { get; set; } = true;
    public bool VoteLockHaptic { get; set; } = true;

    public bool AntiConsecutivePass { get; set; } = true;
    public int BatonCooldownMs { get; set; } = 3000;
    public bool HapticHandoff { get; set; } = true;
    public bool ForwardGameRumble { get; set; } = true;

    public int StickDeadzonePercent { get; set; } = 12;
    public int TriggerThresholdPercent { get; set; } = 10;

    public bool OverlayEnabled { get; set; } = true;
    public bool OverlayAlwaysShowActiveBadge { get; set; } = true;
    public bool ShowKeystrokeFeed { get; set; } = false;
    public OverlayAnchor OverlayAnchor { get; set; } = OverlayAnchor.TopCenter;
    public double OverlayCustomLeft { get; set; } = -1;
    public double OverlayCustomTop { get; set; } = -1;
    public double OverlayScale { get; set; } = 1.0;
    public double OverlayOpacity { get; set; } = 0.95;
    public double OverlayEdgeMargin { get; set; } = 18.0;
    public bool OverlayShowModeTag { get; set; } = true;
    public bool OverlayShowHandoffBanner { get; set; } = true;
    public int OverlayBannerDurationMs { get; set; } = 2800;

    public List<PlayerSlotConfig> Players { get; set; } = CreateDefaultPlayers();

    public static List<PlayerSlotConfig> CreateDefaultPlayers() =>
    [
        new PlayerSlotConfig { PlayerNumber = 1, Nickname = "1P", Enabled = true, XInputSlot = 0 },
        new PlayerSlotConfig { PlayerNumber = 2, Nickname = "2P", Enabled = true, XInputSlot = 1 },
        new PlayerSlotConfig { PlayerNumber = 3, Nickname = "3P", Enabled = false, XInputSlot = 2 }
    ];
}

public sealed record PlayerTelemetry(
    int PlayerNumber,
    string Nickname,
    bool Enabled,
    int XInputSlot,
    bool IsConnected,
    string ModelName,
    ControllerBrandKind Brand,
    ControllerLabelStyle LabelStyle,
    double LatencyMs,
    ControllerBatteryInfo Battery,
    bool HasControlToken,
    GamepadState CalibratedState);

public sealed record OutputProvenance(
    int? LeftStickSource,
    int? RightStickSource,
    int? LeftTriggerSource,
    int? RightTriggerSource,
    IReadOnlyDictionary<GamepadButtons, int> ButtonSources);

public sealed record MergedOutputFrame(
    GamepadState Output,
    OutputProvenance Provenance);

public sealed record SpectatorVoteGroup(
    string ButtonLabel,
    IReadOnlyList<int> PlayerNumbers,
    IReadOnlyList<string>? PlayerNames = null);

public sealed record HardcoreVoteSnapshot(
    bool IsVoting,
    int RemainingMs,
    int TotalMs,
    IReadOnlyList<SpectatorVoteGroup> LockedGroups,
    int LockedCount,
    int ExpectedVotersCount,
    int? InitiatorPlayerNumber = null,
    string? InitiatorName = null,
    IReadOnlyList<int>? PendingVoterNumbers = null,
    IReadOnlyList<string>? PendingVoterNames = null);

public sealed record HardcoreVoteOutcome(
    GamepadButtons? WinningButton,
    string? WinningLabel,
    bool WasTieBreaker,
    bool ZeroVotes,
    bool Cancelled);

public sealed record TimelinePulseItem(
    int PlayerNumber,
    string Label,
    long TimestampMs);
