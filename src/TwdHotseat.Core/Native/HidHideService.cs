using System.Diagnostics;
using System.Text;
using System.Text.Json;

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
public static class HidHideService
{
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
        var physicalDevices = ParseGamingDevicesJson(gamingJson)
            .Where(d => d.IsPresent && d.IsGamingDevice && !d.IsViGEmVirtual)
            .ToList();

        // Fallback: HidHideCLI --dev-gaming can return empty when un-elevated.
        if (physicalDevices.Count == 0)
        {
            physicalDevices = DetectPhysicalDevicesViaRawInputFallback();
        }

        return new HidHideStatus(true, cloakOn, whitelisted, physicalDevices, hiddenSet);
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
        else if (s.StartsWith(@"\\.\"))
            s = s[4..];

        int guidIdx = s.IndexOf("#{", StringComparison.Ordinal);
        if (guidIdx > 0)
            s = s[..guidIdx];

        s = s.Replace('#', '\\').Trim('\\');
        return string.IsNullOrWhiteSpace(s) ? null : s;
    }

    /// <summary>
    /// Runs --dev-gaming (elevated), --app-reg, per-device --dev-hide, and --cloak-on as SEPARATE
    /// HidHideCLI invocations inside a single elevated PowerShell session (only 1 UAC prompt).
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
$paths = @()

try {
    $raw = & $cli --dev-gaming 2>$null | Out-String
    $idx = $raw.IndexOf('[')
    if ($idx -ge 0) {
        $groups = $raw.Substring($idx) | ConvertFrom-Json
        foreach ($g in $groups) {
            foreach ($d in $g.devices) {
                if (-not $d.present -or -not $d.gamingDevice) { continue }
                $c = [string]$d.baseContainerDeviceInstancePath
                $p = [string]$d.product
                $n = [string]$g.friendlyName
                if ($c -match 'VIGEM|Nefarius' -or $c -like 'ROOT\*' -or $c -like 'SWD\VIGEM*' -or $p -match 'ViGEm' -or $n -match 'ViGEm') { continue }
                if (-not [string]::IsNullOrWhiteSpace($d.deviceInstancePath)) {
                    $paths += [string]$d.deviceInstancePath
                }
            }
        }
    }
} catch {}

if ($paths.Count -eq 0) {
    $paths = @(
{{fallbackLines}}
    )
}

$paths = $paths | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Select-Object -Unique
if ($paths.Count -eq 0) { exit 3 }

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
            proc.WaitForExit(15000);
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

                    string name = !string.IsNullOrWhiteSpace(product) ? product : groupName;
                    bool isViGEm = IsVirtualViGEmDevice(containerPath, name);

                    list.Add(new HidHideDeviceInfo(name, instancePath, containerPath, present, gaming, isViGEm));
                }
            }
        }
        catch
        {
            // Ignore malformed CLI output
        }

        return list;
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
