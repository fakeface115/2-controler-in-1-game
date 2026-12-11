namespace TwdHotseat.Core.Models;

public enum OverlayAnchor
{
    BottomRight = 0,
    BottomLeft = 1,
    TopRight = 2,
    TopLeft = 3,
    Custom = 4,
    TopCenter = 5
}

public enum OverlayToastTone
{
    Neutral = 0,
    Success = 1,
    Info = 2,
    Warning = 3
}

public sealed record OverlayKeystrokeEvent(
    int PlayerNumber,
    string PlayerLabel,
    string DedupeKey,
    string DisplayKeycap,
    long TimestampMs);

public sealed record OverlayToastEvent(
    string Message,
    OverlayToastTone Tone,
    int DurationMs);
