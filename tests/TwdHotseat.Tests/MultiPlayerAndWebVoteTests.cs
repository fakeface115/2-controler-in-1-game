using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using TwdHotseat.Core.Engine;
using TwdHotseat.Core.Models;
using TwdHotseat.Core.Native;
using TwdHotseat.Core.Web;
using Xunit;

namespace TwdHotseat.Tests;

public class MultiPlayerAndWebVoteTests
{
    [Fact]
    public void ThreeControllers_MajorityVoteWinsWithoutTieBreaker()
    {
        var cfg = new HotseatConfig
        {
            BorderlessFocusFreeze = false,
            VotePulseDurationMs = 100
        };
        cfg.ExtraControllers.Add(new ExtraControllerConfig
        {
            Id = "P3",
            DisplayName = "玩家3",
            Enabled = true,
            XInputSlot = 2
        });

        var engine = new HotseatEngine(cfg);
        engine.StartBlindVote();

        // P1 votes Y, P2 votes X, P3 votes X -> X wins 2:1!
        var extraStates = new Dictionary<string, GamepadState>
        {
            ["P3"] = GamepadState.Neutral.WithButton(GamepadButtons.X, true)
        };

        engine.Step(
            GamepadState.Neutral.WithButton(GamepadButtons.Y, true),
            GamepadState.Neutral.WithButton(GamepadButtons.X, true),
            16,
            extraStates);

        var pulsing = engine.Step(GamepadState.Neutral, GamepadState.Neutral, 20, new Dictionary<string, GamepadState>());
        Assert.Equal(VotePhase.PulsingChoice, pulsing.Snapshot.VotePhase);
        Assert.Equal(VoteChoice.X, pulsing.Snapshot.WinningChoice);
        Assert.False(pulsing.Snapshot.WasTie);
        Assert.True(pulsing.VirtualOutput.HasButton(GamepadButtons.X));
    }

    [Fact]
    public void ThreeWayTie_RotatesTieBreakerAcrossAllThreePlayers()
    {
        var cfg = new HotseatConfig
        {
            BorderlessFocusFreeze = false,
            TieBreaker = TieBreakerRule.Alternating,
            VotePulseDurationMs = 80
        };
        cfg.ExtraControllers.Add(new ExtraControllerConfig
        {
            Id = "P3",
            DisplayName = "玩家3",
            Enabled = true,
            XInputSlot = 2
        });

        var engine = new HotseatEngine(cfg);

        // Round 1 tie (Y vs X vs A): P1 breaks tie -> Y wins, next tie-breaker -> P2
        engine.StartBlindVote();
        var r1 = engine.Step(
            GamepadState.Neutral.WithButton(GamepadButtons.Y, true),
            GamepadState.Neutral.WithButton(GamepadButtons.X, true),
            16,
            new Dictionary<string, GamepadState> { ["P3"] = GamepadState.Neutral.WithButton(GamepadButtons.A, true) });
        Assert.True(r1.Snapshot.WasTie);
        Assert.Equal(VoteChoice.Y, r1.Snapshot.WinningChoice);
        Assert.Equal("玩家 2", r1.Snapshot.NextTieBreakerName);

        engine.Step(GamepadState.Neutral, GamepadState.Neutral, 100);

        // Round 2 tie: P2 breaks tie -> X wins, next tie-breaker -> 玩家3
        engine.StartBlindVote();
        var r2 = engine.Step(
            GamepadState.Neutral.WithButton(GamepadButtons.Y, true),
            GamepadState.Neutral.WithButton(GamepadButtons.X, true),
            16,
            new Dictionary<string, GamepadState> { ["P3"] = GamepadState.Neutral.WithButton(GamepadButtons.A, true) });
        Assert.Equal(VoteChoice.X, r2.Snapshot.WinningChoice);
        Assert.Equal("玩家3", r2.Snapshot.NextTieBreakerName);

        engine.Step(GamepadState.Neutral, GamepadState.Neutral, 100);

        // Round 3 tie: P3 breaks tie -> A wins, next tie-breaker -> P1
        engine.StartBlindVote();
        var r3 = engine.Step(
            GamepadState.Neutral.WithButton(GamepadButtons.Y, true),
            GamepadState.Neutral.WithButton(GamepadButtons.X, true),
            16,
            new Dictionary<string, GamepadState> { ["P3"] = GamepadState.Neutral.WithButton(GamepadButtons.A, true) });
        Assert.Equal(VoteChoice.A, r3.Snapshot.WinningChoice);
        Assert.Equal("玩家3", r3.Snapshot.TieResolvedByName);
        Assert.Equal("玩家 1", r3.Snapshot.NextTieBreakerName);
    }

    [Fact]
    public void HybridControllersAndWebVoters_CompleteVoteAndSupportForceResolve()
    {
        var cfg = new HotseatConfig { BorderlessFocusFreeze = false };
        var engine = new HotseatEngine(cfg);

        engine.RegisterWebVoter("web-1", "小明");
        engine.RegisterWebVoter("web-2", "小红");
        engine.StartBlindVote();

        // P1 and P2 vote Y; web-1 votes B; web-2 hasn't voted yet -> stays Voting
        var s1 = engine.Step(
            GamepadState.Neutral.WithButton(GamepadButtons.Y, true),
            GamepadState.Neutral.WithButton(GamepadButtons.Y, true),
            16);
        Assert.Equal(VotePhase.Voting, s1.Snapshot.VotePhase);

        var focusAfterWeb1 = engine.SubmitExternalVote("web-1", "小明", VoteChoice.B);
        Assert.Equal(FocusAction.None, focusAfterWeb1);
        Assert.Equal(VotePhase.Voting, engine.CreateSnapshot().VotePhase);

        // Force resolve early even though web-2 didn't vote -> Y wins 2:1!
        engine.ForceResolveCurrentVote();
        var snap = engine.CreateSnapshot();
        Assert.Equal(VotePhase.PulsingChoice, snap.VotePhase);
        Assert.Equal(VoteChoice.Y, snap.WinningChoice);
        Assert.Equal(4, snap.Voters.Count);
    }

    [Fact]
    public async Task WebVoteServer_ServesHtmlStateAndAcceptsPostVote()
    {
        var cfg = new HotseatConfig { BorderlessFocusFreeze = false };
        var engine = new HotseatEngine(cfg);
        engine.StartBlindVote();

        using var server = new WebVoteServer(
            getState: () =>
            {
                var snap = engine.CreateSnapshot();
                return new WebVoteStatePayload(
                    snap.VotePhase.ToString(),
                    snap.StatusMessage,
                    snap.NextTieBreakerName,
                    null,
                    ["选项1", "选项2", "选项3", "选项4"],
                    snap.Voters.Select(v => new WebVoterDto(v.VoterId, v.DisplayName, v.IsWebVoter, v.HasVoted, null)).ToList());
            },
            onRegisterVoter: (id, name) => engine.RegisterWebVoter(id, name),
            onVoteSubmitted: (id, name, choice) => engine.SubmitExternalVote(id, name, choice));

        server.Start(0); // Ephemeral port
        Assert.True(server.BoundPort > 0);

        using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{server.BoundPort}") };

        var html = await http.GetStringAsync("/");
        Assert.Contains("热座多人盲投", html);

        var stateJson = await http.GetStringAsync("/api/state?voterId=web-test&name=Tester");
        using var doc = JsonDocument.Parse(stateJson);
        Assert.Equal("Voting", doc.RootElement.GetProperty("votePhase").GetString());

        var postResp = await http.PostAsJsonAsync("/api/vote", new { voterId = "web-test", voterName = "Tester", choice = 2 });
        Assert.Equal(HttpStatusCode.OK, postResp.StatusCode);

        var voters = engine.CreateSnapshot().Voters;
        var tester = voters.Single(v => v.VoterId == "web-test");
        Assert.True(tester.HasVoted);
        Assert.Equal(VoteChoice.A, tester.Choice);
    }

    [Fact]
    public void ControllerDetector_ClassifiesBrandsWithoutAssumptionsAndResolvesStyles()
    {
        Assert.Equal(ControllerBrandKind.Xbox, ControllerDetector.ClassifyController(0x045E, 0x0B12, "Xbox Wireless Controller"));
        Assert.Equal(ControllerBrandKind.PlayStation, ControllerDetector.ClassifyController(0x054C, 0x0CE6, "DualSense Wireless Controller"));
        Assert.Equal(ControllerBrandKind.Nintendo, ControllerDetector.ClassifyController(0x057E, 0x2009, "Pro Controller"));
        Assert.Equal(ControllerBrandKind.EightBitDo, ControllerDetector.ClassifyController(0x2DC8, 0x3106, "8BitDo Ultimate"));
        Assert.Equal(ControllerBrandKind.GenericXInput, ControllerDetector.ClassifyController(0x2563, 0x0575, "Generic Gamepad"));

        Assert.Equal(ControllerLabelStyle.PlayStation, ControllerDetector.ResolveLabelStyle(ControllerLabelStyle.Auto, ControllerBrandKind.PlayStation));
        Assert.Equal(ControllerLabelStyle.Nintendo, ControllerDetector.ResolveLabelStyle(ControllerLabelStyle.Auto, ControllerBrandKind.Nintendo));
        Assert.Equal(ControllerLabelStyle.Xbox, ControllerDetector.ResolveLabelStyle(ControllerLabelStyle.Xbox, ControllerBrandKind.PlayStation));

        // Flydigi VADER3 spoofs Xbox 360 VID_045E&PID_028E -> must NOT be treated as Xbox or ViGEm virtual
        Assert.Equal(ControllerBrandKind.GenericXInput, ControllerDetector.ClassifyController(0x045E, 0x028E, "Controller (Flydigi VADER3)"));
        Assert.False(HidHideService.IsVirtualViGEmDevice(@"USB\VID_045E&PID_028E\FLYDIGI_VADER3", "Controller (Flydigi VADER3)"));
        Assert.True(HidHideService.IsVirtualViGEmDevice(@"ROOT\VIGEMBUS\0000", "Controller (Xbox 360 For Windows)"));
    }

    [Fact]
    public void AutoPickPhysicalSlots_SkipsVirtualSlotAndPicksNonContiguousSlots0And2()
    {
        // Real user scenario: physical controllers on Slot 0 & Slot 2, ViGEm virtual controller took Slot 1!
        var connected = new[] { 0, 1, 2 };
        var (p1, p2) = ControllerDetector.AutoPickPhysicalSlots(connected, virtualSlot: 1, currentP1Slot: 0, currentP2Slot: 1);

        Assert.Equal(0, p1);
        Assert.Equal(2, p2);
        Assert.NotEqual(1, p1);
        Assert.NotEqual(1, p2);
    }

    [Fact]
    public void HidHideService_ParsesGamingJsonAndFiltersAbsentAndVirtualDevices()
    {
        const string sampleJson = """
        [
          {
            "friendlyName": "Controller (Flydigi VADER3)",
            "devices": [
              {
                "present": false,
                "gamingDevice": false,
                "product": "",
                "deviceInstancePath": "HID\\VID_045E&PID_028E&IG_00\\7&3693a0c&0&0000",
                "baseContainerDeviceInstancePath": "USB\\VID_045E&PID_028E\\FLYDIGI_VADER3"
              },
              {
                "present": true,
                "gamingDevice": true,
                "product": "Controller (Flydigi VADER3)",
                "deviceInstancePath": "HID\\VID_045E&PID_028E&IG_03\\7&308c9a0b&0&0000",
                "baseContainerDeviceInstancePath": "USB\\VID_045E&PID_028E\\FLYDIGI_VADER3"
              }
            ]
          },
          {
            "friendlyName": "Controller (Xbox One For Windows)",
            "devices": [
              {
                "present": true,
                "gamingDevice": true,
                "product": "Controller (Xbox One For Windows)",
                "deviceInstancePath": "HID\\VID_045E&PID_02FF&IG_00\\8&49d9237&0&0000",
                "baseContainerDeviceInstancePath": "USB\\VID_045E&PID_02FF\\0001"
              }
            ]
          },
          {
            "friendlyName": "Virtual Xbox 360",
            "devices": [
              {
                "present": true,
                "gamingDevice": true,
                "product": "Controller (Xbox 360 For Windows)",
                "deviceInstancePath": "HID\\VID_045E&PID_028E&IG_01\\1&234",
                "baseContainerDeviceInstancePath": "ROOT\\VIGEMBUS\\0000"
              }
            ]
          }
        ]
        """;

        var parsed = HidHideService.ParseGamingDevicesJson(sampleJson)
            .Where(d => d.IsPresent && d.IsGamingDevice && !d.IsViGEmVirtual)
            .ToList();

        Assert.Equal(2, parsed.Count);
        Assert.Contains(parsed, d => d.FriendlyName.Contains("Flydigi VADER3"));
        Assert.Contains(parsed, d => d.FriendlyName.Contains("Xbox One For Windows"));
    }
}
