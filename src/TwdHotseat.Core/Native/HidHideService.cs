using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TwdHotseat.Core.Native;

public sealed record HidHideDeviceInfo(
    string FriendlyName,
    string DeviceInstancePath,
    string BaseContainerPath,
    bool IsPresent,
    bool IsGamingDevice,
    bool IsViGEmVirtual);

public sealed record HidHideStatus(
    bool IsAvailable,
    bool CloakEnabled,
    bool AppWhitelisted,
    List<HidHideDeviceInfo> PresentPhysicalDevices,
    HashSet<string> HiddenInstancePaths)
{
    public bool AllPhysicalHidden =>
        PresentPhysicalDevices.Count > 0 &&
        PresentPhysicalDevices.All(d => HiddenInstancePaths.Contains(d.DeviceInstancePath));

    public bool IsFullyProtected => IsAvailable && CloakEnabled && AppWhitelisted && AllPhysicalHidden;
}

/// <summary>
/// Wraps HidHideCLI.exe to inspect cloaking/whitelist status and perform one-click elevated setup.
/// Note: HidHideCLI accepts only ONE command per invocation, so multi-step setup runs inside a single
/// elevated PowerShell process (one UAC prompt).
/// </summary>
public static partial class HidHideService
{
    [GeneratedRegex(@"""present""\s*:", RegexOptions.IgnoreCase)]
    private static partial Regex PresentBlockRegex();

    [GeneratedRegex(@"""friendlyName""\s*:\s*""((?:[^""\\]|\\.)*)""", RegexOptions.IgnoreCase)]
    private static partial Regex FriendlyNameRegex();

    [GeneratedRegex(@"""present""\s*:\s*(true|false)", RegexOptions.IgnoreCase)]
    private static partial Regex PresentBoolRegex();

    [GeneratedRegex(@"""gamingDevice""\s*:\s*(true|false)", RegexOptions.IgnoreCase)]
    private static partial Regex GamingBoolRegex();

    [GeneratedRegex(@"""symbolicLink""\s*:\s*""((?:[^""\\]|\\.)*)""", RegexOptions.IgnoreCase)]
    private static partial Regex SymbolicLinkRegex();

    [GeneratedRegex(@"""product""\s*:\s*""((?:[^""\\]|\\.)*)""", RegexOptions.IgnoreCase)]
    private static partial Regex ProductRegex();

    [GeneratedRegex(@"""deviceInstancePath""\s*:\s*""((?:[^""\\]|\\.)*)""", RegexOptions.IgnoreCase)]
    private static partial Regex DeviceInstancePathRegex();

    [GeneratedRegex(@"""baseContainerDeviceInstancePath""\s*:\s*""((?:[^""\\]|\\.)*)""", RegexOptions.IgnoreCase)]
    private static partial Regex BaseContainerPathRegex();

    public static HidHideStatus QueryStatus(string? cliPath, string appExePath)
    {
        if (string.IsNullOrEmpty(cliPath) || !File.Exists(cliPath))
        {
            return new HidHideStatus(false, false, false, [], new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        }

        string cloakOut = RunCliReadOnly(cliPath, "--cloak-state");
        bool cloakOn = cloakOut.Contains("--cloak-on", StringComparison.OrdinalIgnoreCase);

        string appOut = RunCliReadOnly(cliPath, "--app-list");
        bool whitelisted = !string.IsNullOrWhiteSpace(appExePath) &&
                           appOut.Contains(appExePath, StringComparison.OrdinalIgnoreCase);

        string hiddenOut = RunCliReadOnly(cliPath, "--dev-list");
        var hiddenSet = ParseDeviceListOutput(hiddenOut);

        string gamingJson = RunCliReadOnly(cliPath, "--dev-gaming");
        var fromCli = ParseGamingDevicesJson(gamingJson)
            .Where(d => d.IsPresent &&
                        d.IsGamingDevice &&
                        !d.IsViGEmVirtual &&
                        !string.IsNullOrWhiteSpace(d.DeviceInstancePath) &&
                        !ControllerDetector.IsVirtualBusDescendant(d.DeviceInstancePath));

        var rawFallback = DetectPhysicalDevicesViaRawInputFallback();

        var merged = new List<HidHideDeviceInfo>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var d in fromCli.Concat(rawFallback))
        {
            if (seen.Add(d.DeviceInstancePath))
                merged.Add(d);
        }

        return new HidHideStatus(true, cloakOn, whitelisted, merged, hiddenSet);
    }

    public static List<HidHideDeviceInfo> DetectPhysicalDevicesViaRawInputFallback()
    {
        var list = new List<HidHideDeviceInfo>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var dev in ControllerDetector.DetectPhysicalHidControllers())
        {
            if (dev.IsVirtualViGEm)
                continue;

            string? instancePath = ConvertRawInputPathToInstancePath(dev.DevicePath);
            if (string.IsNullOrWhiteSpace(instancePath) || !seen.Add(instancePath))
                continue;

            if (IsVirtualViGEmDevice(instancePath, dev.DisplayName))
                continue;

            list.Add(new HidHideDeviceInfo(
                FriendlyName: dev.DisplayName,
                DeviceInstancePath: instancePath,
                BaseContainerPath: string.Empty,
                IsPresent: true,
                IsGamingDevice: true,
                IsViGEmVirtual: false));
        }

        return list;
    }

    public static string? ConvertRawInputPathToInstancePath(string? rawInputPath)
    {
        if (string.IsNullOrWhiteSpace(rawInputPath))
            return null;

        string s = rawInputPath.Trim();
        if (s.StartsWith(@"\\?\", StringComparison.Ordinal))
            s = s[4..];
        else if (s.StartsWith(@"\\.\", StringComparison.Ordinal))
            s = s[4..];

        int guidIdx = s.IndexOf("#{", StringComparison.Ordinal);
        if (guidIdx > 0)
            s = s[..guidIdx];

        s = s.Replace('#', '\\').Trim('\\');
        return string.IsNullOrWhiteSpace(s) ? null : s.ToUpperInvariant();
    }

    /// <summary>
    /// Discovers physical HID game controllers via native Windows PnP (Get-PnpDevice + DEVPKEY_Device_Parent,
    /// avoiding HidHideCLI --dev-gaming which truncates non-ASCII Chinese descriptions), then runs
    /// --app-reg, per-device --dev-hide, and --cloak-on in one elevated PowerShell session (1 UAC prompt).
    /// </summary>
    public static bool ApplyOneClickProtection(string cliPath, string appExePath, IReadOnlyList<HidHideDeviceInfo> devicesToHide)
    {
        string escapedCli = cliPath.Replace("'", "''");
        string escapedApp = appExePath.Replace("'", "''");

        var fallbackLines = new StringBuilder();
        foreach (var dev in devicesToHide)
        {
            if (!string.IsNullOrWhiteSpace(dev.DeviceInstancePath) && !dev.IsViGEmVirtual)
            {
                string escapedPath = dev.DeviceInstancePath.Replace("'", "''");
                fallbackLines.AppendLine($"    '{escapedPath}'");
            }
        }

        string script = $$"""
$ErrorActionPreference = 'Continue'
$cli = '{{escapedCli}}'
$app = '{{escapedApp}}'
$paths = @(
{{fallbackLines}}
)

function Test-IsVirtualPnP([string]$instanceId) {
    $curr = $instanceId
    for ($hop = 0; $hop -lt 6; $hop++) {
        if ([string]::IsNullOrWhiteSpace($curr)) { break }
        if ($curr -match 'VIGEM|Nefarius' -or $curr -like 'ROOT\*' -or $curr -like 'SWD\VIGEM*') { return $true }
        $curr = [string](Get-PnpDeviceProperty -InstanceId $curr -KeyName 'DEVPKEY_Device_Parent' -ErrorAction SilentlyContinue).Data
    }
    return $false
}

# Only fall back to slow Get-PnpDevice if C# RawInput + cfgmgr32 did not pass any physical devices
if (($paths | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }).Count -eq 0) {
    try {
        $hids = Get-PnpDevice -Class HIDClass -Status OK -ErrorAction SilentlyContinue |
            Where-Object { $_.FriendlyName -match '游戏控制器|game controller|XINPUT|Gamepad|Joystick|DualSense|DualShock|Pro Controller' }
        foreach ($dev in $hids) {
            $id = [string]$dev.InstanceId
            if ([string]::IsNullOrWhiteSpace($id)) { continue }
            if (Test-IsVirtualPnP $id) { continue }
            $paths += $id
        }
    } catch {}
}

$paths = $paths | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | ForEach-Object { $_.Trim() } | Select-Object -Unique
if ($paths.Count -eq 0) { exit 3 }

# Clear stale/virtual entries (e.g. accidentally hidden ViGEm virtual Xbox 360) before applying current physical list
try {
    $existingOut = & $cli --dev-list 2>$null
    foreach ($line in $existingOut) {
        if ($line -match '--dev-hide\s+"([^"]+)"') {
            & $cli --dev-unhide "$($Matches[1])" | Out-Null
        }
    }
} catch {}

& $cli --app-reg "$app" | Out-Null
foreach ($ip in $paths) {
    & $cli --dev-hide "$ip" | Out-Null
}
& $cli --cloak-on | Out-Null
exit 0
""";

        try
        {
            string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -ExecutionPolicy Bypass -EncodedCommand {encoded}",
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            });
            if (proc is null) return false;
            proc.WaitForExit(60000);
            return proc.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    public static bool SetCloakEnabled(string cliPath, bool enabled)
    {
        return RunCliElevated(cliPath, enabled ? "--cloak-on" : "--cloak-off");
    }

    public static HashSet<string> ParseDeviceListOutput(string output)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(output)) return set;

        foreach (var rawLine in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            string line = rawLine.Trim();
            if (!line.StartsWith("--dev-hide", StringComparison.OrdinalIgnoreCase)) continue;
            int firstQuote = line.IndexOf('"');
            int lastQuote = line.LastIndexOf('"');
            if (firstQuote >= 0 && lastQuote > firstQuote)
            {
                string path = line[(firstQuote + 1)..lastQuote].Trim();
                if (!string.IsNullOrEmpty(path)) set.Add(path);
            }
        }
        return set;
    }

    public static List<HidHideDeviceInfo> ParseGamingDevicesJson(string json)
    {
        var list = new List<HidHideDeviceInfo>();
        if (string.IsNullOrWhiteSpace(json)) return list;

        int arrStart = json.IndexOf('[');
        if (arrStart < 0) return list;
        string trimmed = json[arrStart..];

        try
        {
            using var doc = JsonDocument.Parse(trimmed);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return list;

            foreach (var group in doc.RootElement.EnumerateArray())
            {
                string groupName = group.TryGetProperty("friendlyName", out var fn) ? (fn.GetString() ?? "") : "";
                if (!group.TryGetProperty("devices", out var devs) || devs.ValueKind != JsonValueKind.Array)
                    continue;

                foreach (var dev in devs.EnumerateArray())
                {
                    bool present = dev.TryGetProperty("present", out var pr) && pr.GetBoolean();
                    bool gaming = dev.TryGetProperty("gamingDevice", out var gd) && gd.GetBoolean();
                    string instancePath = dev.TryGetProperty("deviceInstancePath", out var ip) ? (ip.GetString() ?? "") : "";
                    string containerPath = dev.TryGetProperty("baseContainerDeviceInstancePath", out var cp) ? (cp.GetString() ?? "") : "";
                    string product = dev.TryGetProperty("product", out var pd) ? (pd.GetString() ?? "") : "";
                    string symLink = dev.TryGetProperty("symbolicLink", out var sl) ? (sl.GetString() ?? "") : "";

                    if (string.IsNullOrWhiteSpace(instancePath) && !string.IsNullOrWhiteSpace(symLink))
                        instancePath = ConvertRawInputPathToInstancePath(symLink) ?? "";

                    string name = !string.IsNullOrWhiteSpace(product) ? product : groupName;
                    bool isViGEm = IsVirtualViGEmDevice(containerPath, name) || IsVirtualViGEmDevice(instancePath, name);

                    list.Add(new HidHideDeviceInfo(name, instancePath, containerPath, present, gaming, isViGEm));
                }
            }
            return list;
        }
        catch
        {
            // Fallback for HidHideCLI truncated non-ASCII JSON on Chinese Windows
            return ParseTruncatedGamingDevices(trimmed);
        }
    }

    private static List<HidHideDeviceInfo> ParseTruncatedGamingDevices(string trimmed)
    {
        var list = new List<HidHideDeviceInfo>();
        var presentMatches = PresentBlockRegex().Matches(trimmed);
        if (presentMatches.Count == 0) return list;

        var friendlyMatches = FriendlyNameRegex().Matches(trimmed);

        for (int i = 0; i < presentMatches.Count; i++)
        {
            int start = presentMatches[i].Index;
            int end = (i + 1 < presentMatches.Count) ? presentMatches[i + 1].Index : trimmed.Length;
            string block = trimmed[start..end];

            string groupName = "";
            for (int f = friendlyMatches.Count - 1; f >= 0; f--)
            {
                if (friendlyMatches[f].Index < start)
                {
                    groupName = UnescapeJsonString(friendlyMatches[f].Groups[1].Value);
                    break;
                }
            }

            var prMatch = PresentBoolRegex().Match(block);
            bool present = prMatch.Success && prMatch.Groups[1].Value.Equals("true", StringComparison.OrdinalIgnoreCase);

            var gdMatch = GamingBoolRegex().Match(block);
            bool gaming = gdMatch.Success && gdMatch.Groups[1].Value.Equals("true", StringComparison.OrdinalIgnoreCase);

            string symLink = UnescapeJsonString(SymbolicLinkRegex().Match(block).Groups[1].Value);
            string product = UnescapeJsonString(ProductRegex().Match(block).Groups[1].Value);
            string instancePath = UnescapeJsonString(DeviceInstancePathRegex().Match(block).Groups[1].Value);
            string containerPath = UnescapeJsonString(BaseContainerPathRegex().Match(block).Groups[1].Value);

            if (string.IsNullOrWhiteSpace(instancePath) && !string.IsNullOrWhiteSpace(symLink))
            {
                instancePath = ConvertRawInputPathToInstancePath(symLink) ?? string.Empty;
            }

            if (string.IsNullOrWhiteSpace(instancePath))
                continue;

            string name = !string.IsNullOrWhiteSpace(product) ? product : groupName;
            bool isViGEm = IsVirtualViGEmDevice(containerPath, name) || IsVirtualViGEmDevice(instancePath, name);

            list.Add(new HidHideDeviceInfo(name, instancePath, containerPath, present, gaming, isViGEm));
        }

        return list;
    }

    private static string UnescapeJsonString(string value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        return value.Replace(@"\\", @"\").Replace(@"\""", @"""");
    }

    public static bool IsVirtualViGEmDevice(string? baseContainerPath, string? productName)
    {
        string c = baseContainerPath ?? string.Empty;
        string p = productName ?? string.Empty;

        if (c.Contains("VIGEM", StringComparison.OrdinalIgnoreCase) ||
            c.Contains("Nefarius", StringComparison.OrdinalIgnoreCase) ||
            c.StartsWith(@"ROOT\", StringComparison.OrdinalIgnoreCase) ||
            c.StartsWith(@"SWD\VIGEM", StringComparison.OrdinalIgnoreCase))
            return true;

        if (p.Contains("ViGEm", StringComparison.OrdinalIgnoreCase))
            return true;

        return false;
    }

    private static string RunCliReadOnly(string cliPath, string args)
    {
        try
        {
            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = cliPath,
                    Arguments = args,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardInput = true,
                    CreateNoWindow = true
                }
            };
            proc.Start();
            proc.StandardInput.Close();

            var readTask = proc.StandardOutput.ReadToEndAsync();
            if (!proc.WaitForExit(2500))
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                return string.Empty;
            }

            return readTask.Wait(500) ? readTask.Result : string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static bool RunCliElevated(string cliPath, string args)
    {
        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = cliPath,
                Arguments = args,
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            });
            if (proc is null) return false;
            proc.WaitForExit(10000);
            return proc.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }
}
