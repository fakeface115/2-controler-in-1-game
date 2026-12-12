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

    [Fact]
    public void OverlayAppearanceFields_PersistAcrossReload_AndClampInNormalize()
    {
        string path = CreateTempConfigPath();
        try
        {
            var store = new MergerConfigStore(path);
            var env = store.Load();
            var active = MergerConfigStore.GetActiveProfile(env);

            active.Config.OverlayScale = 1.45;
            active.Config.OverlayOpacity = 0.65;
            active.Config.OverlayEdgeMargin = 42.0;
            active.Config.OverlayShowModeTag = false;
            active.Config.OverlayShowHandoffBanner = false;
            active.Config.OverlayBannerDurationMs = 4400;

            MergerConfigStore.UpsertProfile(env, active.Name, active.Config, setActive: true);
            store.Save(env);

            var reloaded = new MergerConfigStore(path).Load();
            var cfg = MergerConfigStore.GetActiveProfile(reloaded).Config;

            Assert.Equal(1.45, cfg.OverlayScale, 2);
            Assert.Equal(0.65, cfg.OverlayOpacity, 2);
            Assert.Equal(42.0, cfg.OverlayEdgeMargin, 1);
            Assert.False(cfg.OverlayShowModeTag);
            Assert.False(cfg.OverlayShowHandoffBanner);
            Assert.Equal(4400, cfg.OverlayBannerDurationMs);

            // Out-of-range values are clamped safely
            cfg.OverlayScale = 3.5;
            cfg.OverlayOpacity = 0.05;
            cfg.OverlayEdgeMargin = -12.0;
            cfg.OverlayBannerDurationMs = 9000;
            MergerConfigStore.NormalizeConfig(cfg);

            Assert.Equal(1.80, cfg.OverlayScale, 2);
            Assert.Equal(0.30, cfg.OverlayOpacity, 2);
            Assert.Equal(0.0, cfg.OverlayEdgeMargin, 1);
            Assert.Equal(6000, cfg.OverlayBannerDurationMs);
        }
        finally
        {
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Load_LegacyJsonWithoutOverlayAppearanceFields_UsesCleanDefaults()
    {
        string path = CreateTempConfigPath();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            const string legacyJson = """
            {
              "SchemaVersion": 1,
              "ActiveProfileName": "旧版配置",
              "Profiles": [
                {
                  "Name": "旧版配置",
                  "Config": {
                    "Mode": 0,
                    "OverlayEnabled": true,
                    "OverlayAnchor": 0
                  }
                }
              ]
            }
            """;
            File.WriteAllText(path, legacyJson);

            var env = new MergerConfigStore(path).Load();
            var cfg = MergerConfigStore.GetActiveProfile(env).Config;

            Assert.Equal(1.0, cfg.OverlayScale, 2);
            Assert.Equal(0.95, cfg.OverlayOpacity, 2);
            Assert.Equal(18.0, cfg.OverlayEdgeMargin, 1);
            Assert.True(cfg.OverlayShowModeTag);
            Assert.True(cfg.OverlayShowHandoffBanner);
            Assert.Equal(2800, cfg.OverlayBannerDurationMs);
        }
        finally
        {
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }
}
