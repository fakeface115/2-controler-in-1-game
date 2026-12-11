using TwdHotseat.Core.Models;

namespace TwdHotseat.Core.Engine;

public sealed class TransientBadgeItem
{
    public long Id { get; init; }
    public int PlayerNumber { get; init; }
    public string PlayerLabel { get; set; } = string.Empty;
    public string DedupeKey { get; init; } = string.Empty;
    public string KeycapText { get; set; } = string.Empty;
    public int RepeatCount { get; set; } = 1;
    public long LastHitTimestampMs { get; set; }
    public long ExpiresAtMs { get; set; }
}

public sealed record FeedPushResult(
    TransientBadgeItem Item,
    bool IsUpdate,
    IReadOnlyList<long> EvictedIds);

/// <summary>
/// Pure model governing the transient keystroke feed:
/// max 5 visible items, bottom-to-top order (newest at bottom),
/// 300ms deduplication counter (x2, x3), and 1500ms auto-fade lifetime.
/// </summary>
public sealed class TransientFeedBuffer
{
    public const int MaxVisibleItems = 5;
    public const int DedupeWindowMs = 300;
    public const int DefaultLifetimeMs = 1500;

    private readonly List<TransientBadgeItem> _items = [];
    private long _nextId = 1;

    public IReadOnlyList<TransientBadgeItem> Items => _items;

    public FeedPushResult Push(OverlayKeystrokeEvent ev)
    {
        var evicted = new List<long>();

        // 1. Check for rapid repeat within 300ms by the same player and same key
        for (int i = _items.Count - 1; i >= 0; i--)
        {
            var existing = _items[i];
            if (existing.PlayerNumber == ev.PlayerNumber &&
                existing.DedupeKey == ev.DedupeKey &&
                (ev.TimestampMs - existing.LastHitTimestampMs) <= DedupeWindowMs)
            {
                existing.RepeatCount++;
                existing.PlayerLabel = ev.PlayerLabel;
                existing.KeycapText = ev.DisplayKeycap;
                existing.LastHitTimestampMs = ev.TimestampMs;
                existing.ExpiresAtMs = ev.TimestampMs + DefaultLifetimeMs;
                return new FeedPushResult(existing, IsUpdate: true, evicted);
            }
        }

        // 2. Append newest item at bottom (end of list)
        var created = new TransientBadgeItem
        {
            Id = _nextId++,
            PlayerNumber = ev.PlayerNumber,
            PlayerLabel = ev.PlayerLabel,
            DedupeKey = ev.DedupeKey,
            KeycapText = ev.DisplayKeycap,
            RepeatCount = 1,
            LastHitTimestampMs = ev.TimestampMs,
            ExpiresAtMs = ev.TimestampMs + DefaultLifetimeMs
        };
        _items.Add(created);

        // 3. Evict oldest items at index 0 if exceeding max 5
        while (_items.Count > MaxVisibleItems)
        {
            evicted.Add(_items[0].Id);
            _items.RemoveAt(0);
        }

        return new FeedPushResult(created, IsUpdate: false, evicted);
    }

    public List<long> PruneExpired(long nowMs)
    {
        var removed = new List<long>();
        for (int i = _items.Count - 1; i >= 0; i--)
        {
            if (nowMs >= _items[i].ExpiresAtMs)
            {
                removed.Add(_items[i].Id);
                _items.RemoveAt(i);
            }
        }
        return removed;
    }

    public void Clear() => _items.Clear();
}
