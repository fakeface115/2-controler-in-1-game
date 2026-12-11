using TwdHotseat.Core.Engine;
using TwdHotseat.Core.Models;
using Xunit;

namespace TwdHotseat.Tests;

public class TransientFeedTests
{
    [Fact]
    public void KeystrokeFeedTracker_IgnoresStickAndTriggerNoiseBelow40Percent_EmitsAboveThreshold()
    {
        var tracker = new KeystrokeFeedTracker();

        // Micro movement (<40%) should emit zero events
        var micro = new GamepadState(GamepadButtons.None, 80, 95, 11000, 0, 0, -10000);
        var e1 = tracker.Sample(1, micro, ControllerLabelStyle.Xbox, 100);
        Assert.Empty(e1);

        // Deflect LS upward >40% and pull RT to ~80% -> emits LS ↑ and RT 80%
        var active = new GamepadState(GamepadButtons.None, 0, 204, 0, 22000, 0, 0);
        var e2 = tracker.Sample(1, active, ControllerLabelStyle.Xbox, 120);
        Assert.Equal(2, e2.Count);
        Assert.Equal("LS ↑", e2[0].DisplayKeycap);
        Assert.Equal("RT 80%", e2[1].DisplayKeycap);

        // Holding steady does not spam duplicates
        var e3 = tracker.Sample(1, active, ControllerLabelStyle.Xbox, 140);
        Assert.Empty(e3);
    }

    [Fact]
    public void TransientFeedBuffer_CapsAtFiveItems_AndStacksBottomToTop()
    {
        var buffer = new TransientFeedBuffer();
        string[] keys = ["A", "B", "X", "Y", "LB", "RB", "Start"];

        for (int i = 0; i < keys.Length; i++)
        {
            buffer.Push(new OverlayKeystrokeEvent(1, "1P", $"BTN:{keys[i]}", keys[i], i * 400L));
        }

        Assert.Equal(5, buffer.Items.Count);
        Assert.Equal("X", buffer.Items[0].KeycapText);       // Oldest remaining at top
        Assert.Equal("Start", buffer.Items[^1].KeycapText);  // Newest at bottom
    }

    [Fact]
    public void TransientFeedBuffer_DeduplicatesRapidRepeatWithin300Ms_AndResets1500MsTimer()
    {
        var buffer = new TransientFeedBuffer();

        var r1 = buffer.Push(new OverlayKeystrokeEvent(2, "2P", "BTN:A", "A", 1000));
        Assert.False(r1.IsUpdate);
        Assert.Equal(1, r1.Item.RepeatCount);
        Assert.Equal(2500, r1.Item.ExpiresAtMs);

        // Repeat 200ms later -> increments counter and resets expiration to 1200 + 1500 = 2700
        var r2 = buffer.Push(new OverlayKeystrokeEvent(2, "2P", "BTN:A", "A", 1200));
        Assert.True(r2.IsUpdate);
        Assert.Single(buffer.Items);
        Assert.Equal(2, r2.Item.RepeatCount);
        Assert.Equal(2700, r2.Item.ExpiresAtMs);

        // Not expired at 2600ms, expires at 2700ms
        Assert.Empty(buffer.PruneExpired(2600));
        var pruned = buffer.PruneExpired(2700);
        Assert.Single(pruned);
        Assert.Empty(buffer.Items);
    }

    [Fact]
    public void TransientFeedBuffer_SimultaneousMultiPlayerInputs_StaySeparate()
    {
        var buffer = new TransientFeedBuffer();
        buffer.Push(new OverlayKeystrokeEvent(1, "1P", "BTN:X", "X", 500));
        buffer.Push(new OverlayKeystrokeEvent(2, "2P", "BTN:X", "X", 520));

        Assert.Equal(2, buffer.Items.Count);
        Assert.Equal("1P", buffer.Items[0].PlayerLabel);
        Assert.Equal("2P", buffer.Items[1].PlayerLabel);
    }
}
