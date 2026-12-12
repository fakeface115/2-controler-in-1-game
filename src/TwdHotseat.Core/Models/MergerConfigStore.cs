using System.Text.Json;
using System.Text.Json.Serialization;

namespace TwdHotseat.Core.Models;

public sealed class MergerProfile
{
    public string Name { get; set; } = "默认配置";
    public MergerConfig Config { get; set; } = new();
}

public sealed class MergerSettingsEnvelope
{
    public int SchemaVersion { get; set; } = 1;
    public bool IsDarkTheme { get; set; } = true;
    public string ActiveProfileName { get; set; } = "剧情热座 · 硬核投票";
    public List<MergerProfile> Profiles { get; set; } = [];
}

/// <summary>
/// Persists MergerConfig profiles and active selection to JSON with atomic writes and built-in presets.
/// </summary>
public sealed class MergerConfigStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public string FilePath { get; }

    public MergerConfigStore(string? filePath = null)
    {
        FilePath = filePath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "TwdHotseat",
            "merger_profiles.json");
    }

    public static List<MergerProfile> CreateBuiltInProfiles()
    {
        var storyHardcore = new MergerProfile
        {
            Name = "剧情热座 · 硬核投票",
            Config = new MergerConfig
            {
                Mode = ControlMode.StoryHotseat,
                VotingMode = VotingMode.HardcoreLockIn,
                VoteTrigger = VoteTriggerKind.ViewPlusStart,
                VoteTriggerPermission = VoteTriggerPermission.ActivePlayerOnly,
                SpectatorVoteCooldownMs = 8000,
                HardcoreVoteDurationMs = 3000,
                TieBreakerRule = VoteTieBreakerRule.Random,
                AntiConsecutivePass = true,
                HapticHandoff = true,
                OverlayEnabled = true,
                OverlayAlwaysShowActiveBadge = true,
                ShowKeystrokeFeed = false,
                OverlayAnchor = OverlayAnchor.TopCenter
            }
        };

        var storySoft = new MergerProfile
        {
            Name = "剧情热座 · 建议气泡",
            Config = new MergerConfig
            {
                Mode = ControlMode.StoryHotseat,
                VotingMode = VotingMode.SoftSuggestion,
                AntiConsecutivePass = true,
                HapticHandoff = true,
                OverlayEnabled = true,
                OverlayAlwaysShowActiveBadge = true,
                ShowKeystrokeFeed = false,
                OverlayAnchor = OverlayAnchor.TopCenter
            }
        };

        var qteRescue = new MergerProfile
        {
            Name = "QTE 救场协作",
            Config = new MergerConfig
            {
                Mode = ControlMode.QteRescue,
                VotingMode = VotingMode.Disabled,
                AntiConsecutivePass = true,
                HapticHandoff = true,
                OverlayEnabled = true,
                OverlayAlwaysShowActiveBadge = true,
                ShowKeystrokeFeed = false,
                OverlayAnchor = OverlayAnchor.TopCenter
            }
        };

        var freeMerge = new MergerProfile
        {
            Name = "双人自由合并",
            Config = new MergerConfig
            {
                Mode = ControlMode.FreeMerge,
                VotingMode = VotingMode.Disabled,
                AntiConsecutivePass = false,
                HapticHandoff = false,
                ForwardGameRumble = true,
                OverlayEnabled = true,
                OverlayAlwaysShowActiveBadge = true,
                ShowKeystrokeFeed = false,
                OverlayAnchor = OverlayAnchor.TopCenter
            }
        };

        return [storyHardcore, storySoft, qteRescue, freeMerge];
    }

    public MergerSettingsEnvelope Load()
    {
        if (File.Exists(FilePath))
        {
            try
            {
                string json = File.ReadAllText(FilePath);
                var env = JsonSerializer.Deserialize<MergerSettingsEnvelope>(json, JsonOptions);
                if (env is not null && env.Profiles is { Count: > 0 })
                {
                    NormalizeEnvelope(env);
                    return env;
                }
            }
            catch
            {
                // Fall back to clean defaults if the persisted file is unreadable or corrupted.
            }
        }

        var fallback = new MergerSettingsEnvelope
        {
            SchemaVersion = 1,
            Profiles = CreateBuiltInProfiles()
        };
        fallback.ActiveProfileName = fallback.Profiles[0].Name;
        Save(fallback);
        return fallback;
    }

    public void Save(MergerSettingsEnvelope envelope)
    {
        NormalizeEnvelope(envelope);
        string? dir = Path.GetDirectoryName(FilePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        string json = JsonSerializer.Serialize(envelope, JsonOptions);
        string tmpPath = FilePath + ".tmp";
        File.WriteAllText(tmpPath, json);
        File.Move(tmpPath, FilePath, overwrite: true);
    }

    public static MergerConfig CloneConfig(MergerConfig source)
    {
        string json = JsonSerializer.Serialize(source, JsonOptions);
        var cloned = JsonSerializer.Deserialize<MergerConfig>(json, JsonOptions) ?? new MergerConfig();
        NormalizeConfig(cloned);
        return cloned;
    }

    public static MergerProfile GetActiveProfile(MergerSettingsEnvelope envelope)
    {
        NormalizeEnvelope(envelope);
        return envelope.Profiles.FirstOrDefault(p => string.Equals(p.Name, envelope.ActiveProfileName, StringComparison.Ordinal))
               ?? envelope.Profiles[0];
    }

    public static void UpsertProfile(MergerSettingsEnvelope envelope, string name, MergerConfig config, bool setActive = true)
    {
        string trimmed = string.IsNullOrWhiteSpace(name) ? "自定义配置" : name.Trim();
        var existing = envelope.Profiles.FirstOrDefault(p => string.Equals(p.Name, trimmed, StringComparison.OrdinalIgnoreCase));
        var cloned = CloneConfig(config);

        if (existing is not null)
        {
            existing.Name = trimmed;
            existing.Config = cloned;
        }
        else
        {
            envelope.Profiles.Add(new MergerProfile
            {
                Name = trimmed,
                Config = cloned
            });
        }

        if (setActive)
            envelope.ActiveProfileName = trimmed;
    }

    public static bool DeleteProfile(MergerSettingsEnvelope envelope, string name)
    {
        if (envelope.Profiles.Count <= 1)
            return false;

        int idx = envelope.Profiles.FindIndex(p => string.Equals(p.Name, name, StringComparison.Ordinal));
        if (idx < 0)
            return false;

        envelope.Profiles.RemoveAt(idx);
        if (string.Equals(envelope.ActiveProfileName, name, StringComparison.Ordinal))
        {
            envelope.ActiveProfileName = envelope.Profiles[Math.Clamp(idx - 1, 0, envelope.Profiles.Count - 1)].Name;
        }
        return true;
    }

    public static void NormalizeEnvelope(MergerSettingsEnvelope env)
    {
        env.Profiles ??= [];
        if (env.Profiles.Count == 0)
            env.Profiles.AddRange(CreateBuiltInProfiles());

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var cleaned = new List<MergerProfile>(env.Profiles.Count);
        foreach (var profile in env.Profiles)
        {
            if (profile is null) continue;
            string name = string.IsNullOrWhiteSpace(profile.Name) ? $"配置 {cleaned.Count + 1}" : profile.Name.Trim();
            if (!seen.Add(name)) continue;

            profile.Name = name;
            profile.Config ??= new MergerConfig();
            NormalizeConfig(profile.Config);
            cleaned.Add(profile);
        }

        if (cleaned.Count == 0)
            cleaned.AddRange(CreateBuiltInProfiles());

        env.Profiles = cleaned;
        if (!env.Profiles.Any(p => string.Equals(p.Name, env.ActiveProfileName, StringComparison.Ordinal)))
            env.ActiveProfileName = env.Profiles[0].Name;
    }

    public static void NormalizeConfig(MergerConfig cfg)
    {
        cfg.HardcoreVoteDurationMs = cfg.HardcoreVoteDurationMs <= 0
            ? 0
            : Math.Clamp(cfg.HardcoreVoteDurationMs, 2000, 5000);
        cfg.VoteStartGraceMs = Math.Clamp(cfg.VoteStartGraceMs, 0, 500);
        cfg.VoteExecutePulseMs = Math.Clamp(cfg.VoteExecutePulseMs, 80, 200);
        cfg.SpectatorVoteCooldownMs = Math.Clamp(cfg.SpectatorVoteCooldownMs, 0, 30000);
        cfg.BatonCooldownMs = Math.Clamp(cfg.BatonCooldownMs, 500, 15000);
        cfg.StickDeadzonePercent = Math.Clamp(cfg.StickDeadzonePercent, 0, 35);
        cfg.TriggerThresholdPercent = Math.Clamp(cfg.TriggerThresholdPercent, 0, 50);

        cfg.OverlayScale = double.IsNaN(cfg.OverlayScale) || double.IsInfinity(cfg.OverlayScale) || cfg.OverlayScale <= 0
            ? 1.0
            : Math.Clamp(Math.Round(cfg.OverlayScale, 2), 0.75, 1.80);
        cfg.OverlayOpacity = double.IsNaN(cfg.OverlayOpacity) || double.IsInfinity(cfg.OverlayOpacity) || cfg.OverlayOpacity <= 0
            ? 0.95
            : Math.Clamp(Math.Round(cfg.OverlayOpacity, 2), 0.30, 1.00);
        cfg.OverlayEdgeMargin = double.IsNaN(cfg.OverlayEdgeMargin) || double.IsInfinity(cfg.OverlayEdgeMargin)
            ? 18.0
            : Math.Clamp(Math.Round(cfg.OverlayEdgeMargin, 1), 0.0, 80.0);
        cfg.OverlayBannerDurationMs = cfg.OverlayBannerDurationMs <= 0
            ? 2800
            : Math.Clamp(cfg.OverlayBannerDurationMs, 1000, 6000);

        cfg.Players ??= MergerConfig.CreateDefaultPlayers();
        var byNum = cfg.Players
            .Where(p => p is not null && p.PlayerNumber is >= 1 and <= MergerConfig.MaxPhysicalPlayers)
            .GroupBy(p => p.PlayerNumber)
            .ToDictionary(g => g.Key, g => g.First());

        var normalized = new List<PlayerSlotConfig>(MergerConfig.MaxPhysicalPlayers);
        for (int n = 1; n <= MergerConfig.MaxPhysicalPlayers; n++)
        {
            if (byNum.TryGetValue(n, out var slot))
            {
                slot.Nickname = string.IsNullOrWhiteSpace(slot.Nickname) ? $"{n}P" : slot.Nickname.Trim();
                if (slot.XInputSlot is < -1 or > 3) slot.XInputSlot = n - 1;
                normalized.Add(slot);
            }
            else
            {
                normalized.Add(new PlayerSlotConfig
                {
                    PlayerNumber = n,
                    Nickname = $"{n}P",
                    Enabled = n <= 2,
                    XInputSlot = n - 1
                });
            }
        }

        if (!normalized.Any(p => p.Enabled))
            normalized[0].Enabled = true;

        cfg.Players = normalized;
    }
}
