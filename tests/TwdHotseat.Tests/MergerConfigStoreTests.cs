using TwdHotseat.Core.Models;
using Xunit;

namespace TwdHotseat.Tests;

public class MergerConfigStoreTests
{
    private static string CreateTempConfigPath() =>
        Path.Combine(Path.GetTempPath(), $"twd_merger_test_{Guid.NewGuid():N}", "merger_profiles.json");

    [Fact]
    public void Load_CreatesBuiltInPresets_AndPersistsEditsAcrossReload()
    {
        string path = CreateTempConfigPath();
        try
        {
            var store = new MergerConfigStore(path);
            var env = store.Load();

            Assert.True(File.Exists(path));
            Assert.True(env.Profiles.Count >= 3);

            var active = MergerConfigStore.GetActiveProfile(env);
            active.Config.Mode = ControlMode.QteRescue;
            active.Config.VoteTriggerPermission = VoteTriggerPermission.AllPlayers;
            active.Config.OverlayAnchor = OverlayAnchor.TopCenter;
            active.Config.ShowKeystrokeFeed = false;
            active.Config.StickDeadzonePercent = 18;
            active.Config.Players[0].Nickname = "阿强";
            active.Config.Players[1].Nickname = "小美";

            MergerConfigStore.UpsertProfile(env, active.Name, active.Config, setActive: true);
            store.Save(env);

            // Reload from disk with a brand-new store instance
            var reloaded = new MergerConfigStore(path).Load();
            var reloadedActive = MergerConfigStore.GetActiveProfile(reloaded);

            Assert.Equal(active.Name, reloaded.ActiveProfileName);
            Assert.Equal(ControlMode.QteRescue, reloadedActive.Config.Mode);
            Assert.Equal(VoteTriggerPermission.AllPlayers, reloadedActive.Config.VoteTriggerPermission);
            Assert.Equal(OverlayAnchor.TopCenter, reloadedActive.Config.OverlayAnchor);
            Assert.False(reloadedActive.Config.ShowKeystrokeFeed);
            Assert.Equal(18, reloadedActive.Config.StickDeadzonePercent);
            Assert.Equal("阿强", reloadedActive.Config.Players[0].Nickname);
            Assert.Equal("小美", reloadedActive.Config.Players[1].Nickname);
        }
        finally
        {
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void ProfileOperations_UpsertSwitchAndDelete_MaintainAtLeastOneProfile()
    {
        var env = new MergerSettingsEnvelope
        {
            Profiles = MergerConfigStore.CreateBuiltInProfiles()
        };
        MergerConfigStore.NormalizeEnvelope(env);

        var custom = new MergerConfig
        {
            Mode = ControlMode.SplitKey,
            OverlayAnchor = OverlayAnchor.TopRight
        };
        MergerConfigStore.UpsertProfile(env, "双人拆键专用", custom, setActive: true);

        Assert.Equal("双人拆键专用", env.ActiveProfileName);
        Assert.Equal(ControlMode.SplitKey, MergerConfigStore.GetActiveProfile(env).Config.Mode);

        // Delete all profiles until only 1 remains; deleting the final one must fail safely
        while (env.Profiles.Count > 1)
        {
            Assert.True(MergerConfigStore.DeleteProfile(env, env.ActiveProfileName));
        }
        Assert.Single(env.Profiles);
        Assert.False(MergerConfigStore.DeleteProfile(env, env.ActiveProfileName));
    }

    [Fact]
    public void NormalizeConfig_CapsPhysicalPlayersAtThree_AndClampsRanges()
    {
        var cfg = new MergerConfig
        {
            HardcoreVoteDurationMs = 99999,
            StickDeadzonePercent = 80,
            TriggerThresholdPercent = -5,
            Players =
            [
                new PlayerSlotConfig { PlayerNumber = 1, Nickname = "  ", Enabled = false, XInputSlot = 0 },
                new PlayerSlotConfig { PlayerNumber = 2, Nickname = "2P", Enabled = false, XInputSlot = 1 },
                new PlayerSlotConfig { PlayerNumber = 3, Nickname = "3P", Enabled = false, XInputSlot = 2 },
                new PlayerSlotConfig { PlayerNumber = 4, Nickname = "4P", Enabled = true, XInputSlot = 3 }
            ]
        };

        MergerConfigStore.NormalizeConfig(cfg);

        Assert.Equal(MergerConfig.MaxPhysicalPlayers, cfg.Players.Count);
        Assert.Equal(5000, cfg.HardcoreVoteDurationMs);
        Assert.Equal(35, cfg.StickDeadzonePercent);
        Assert.Equal(0, cfg.TriggerThresholdPercent);
        Assert.Equal("1P", cfg.Players[0].EffectiveName);
        Assert.True(cfg.Players[0].Enabled); // Guarantees at least 1 player enabled
    }
}
