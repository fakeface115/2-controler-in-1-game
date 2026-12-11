using System.Text.Json;
using System.Text.Json.Serialization;

namespace TwdHotseat.Core.Models;

/// <summary>
/// Saves and loads per-game HotseatConfig profiles as JSON files and provides built-in presets.
/// </summary>
public sealed class ProfileStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public string ProfilesDirectory { get; }

    public ProfileStore(string? profilesDirectory = null)
    {
        ProfilesDirectory = profilesDirectory
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TwdHotseat", "profiles");
    }

    public static List<HotseatConfig> CreateBuiltInPresets()
    {
        var twd = new HotseatConfig
        {
            ProfileName = "行尸走肉：终极版 (默认)",
            TargetProcessHint = "WDC",
            InitialMode = PlayMode.TurnBased,
            VoteTrigger = VoteTriggerMode.BackButton,
            VoteTriggerCombo = GamepadButtons.Back,
            BorderlessFocusFreeze = true
        };

        var detroit = new HotseatConfig
        {
            ProfileName = "底特律：变人 / 互动电影",
            TargetProcessHint = "DetroitBecomeHuman",
            InitialMode = PlayMode.TurnBased,
            VoteTrigger = VoteTriggerMode.LbPlusRb,
            VoteTriggerCombo = GamepadButtons.LeftShoulder | GamepadButtons.RightShoulder,
            BorderlessFocusFreeze = true,
            AutoRotateEveryNVotes = 1
        };

        var actionSplit = new HotseatConfig
        {
            ProfileName = "动作 / QTE 双人半边模式 (A键共用)",
            TargetProcessHint = "",
            InitialMode = PlayMode.QteSplitModeB,
            VoteTrigger = VoteTriggerMode.LbPlusRb,
            VoteTriggerCombo = GamepadButtons.LeftShoulder | GamepadButtons.RightShoulder,
            BorderlessFocusFreeze = false
        };
        actionSplit.SplitLayout.ButtonOwners[GamepadButtons.A] = SplitOwner.Both;

        return [twd, detroit, actionSplit];
    }

    public void EnsurePresetsExist()
    {
        Directory.CreateDirectory(ProfilesDirectory);
        if (Directory.GetFiles(ProfilesDirectory, "*.json").Length > 0)
            return;

        foreach (var preset in CreateBuiltInPresets())
        {
            Save(preset);
        }
    }

    public List<HotseatConfig> LoadAll()
    {
        EnsurePresetsExist();
        var list = new List<HotseatConfig>();
        foreach (var file in Directory.GetFiles(ProfilesDirectory, "*.json").OrderBy(f => f))
        {
            try
            {
                var json = File.ReadAllText(file);
                var cfg = JsonSerializer.Deserialize<HotseatConfig>(json, JsonOptions);
                if (cfg is not null)
                {
                    NormalizeConfig(cfg);
                    list.Add(cfg);
                }
            }
            catch
            {
                // Skip corrupted user profile files without blocking startup
            }
        }

        if (list.Count == 0)
        {
            list.AddRange(CreateBuiltInPresets());
        }

        return list;
    }

    public void Save(HotseatConfig config)
    {
        Directory.CreateDirectory(ProfilesDirectory);
        string safeName = SanitizeFileName(config.ProfileName);
        string path = Path.Combine(ProfilesDirectory, safeName + ".json");
        string json = JsonSerializer.Serialize(config, JsonOptions);
        File.WriteAllText(path, json);
    }

    public bool Delete(string profileName)
    {
        string path = Path.Combine(ProfilesDirectory, SanitizeFileName(profileName) + ".json");
        if (!File.Exists(path)) return false;
        File.Delete(path);
        return true;
    }

    public static HotseatConfig Clone(HotseatConfig source)
    {
        string json = JsonSerializer.Serialize(source, JsonOptions);
        var cloned = JsonSerializer.Deserialize<HotseatConfig>(json, JsonOptions)!;
        NormalizeConfig(cloned);
        return cloned;
    }

    private static void NormalizeConfig(HotseatConfig cfg)
    {
        cfg.P1Remap ??= new GamepadRemapConfig();
        cfg.P2Remap ??= new GamepadRemapConfig();
        cfg.SplitLayout ??= new SplitLayoutConfig();
        cfg.ExtraControllers ??= [];
        foreach (var extra in cfg.ExtraControllers)
        {
            extra.Remap ??= new GamepadRemapConfig();
        }
        if (cfg.VoteSlots is null || cfg.VoteSlots.Count != 4)
        {
            cfg.VoteSlots = HotseatConfig.CreateDefaultVoteSlots();
        }
    }

    private static string SanitizeFileName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return "Profile";

        var invalid = Path.GetInvalidFileNameChars();
        var chars = name.Trim().Select(c => invalid.Contains(c) ? '_' : c).ToArray();
        return new string(chars);
    }
}
