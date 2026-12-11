using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace TwdHotseat.Core.Services;

/// <summary>
/// Companion crash/force-kill recovery watchdog launched with `--watchdog &lt;parentPid&gt; &lt;statePath&gt;`.
/// Waits silently for the parent process; if the parent crashes or is killed without marking CleanExit,
/// immediately removes added HidHide rules, turns hiding off, and restarts physical gamepad device stacks.
/// </summary>
public static class CloakWatchdog
{
    public static async Task<int> RunAsync(string[] args)
    {
        if (args.Length < 2 || !int.TryParse(args[1], out int parentPid))
            return 1;

        string statePath = args.Length >= 3 ? args[2] : GamepadCloakService.DefaultWatchdogStatePath;

        try
        {
            using var parent = Process.GetProcessById(parentPid);
            await parent.WaitForExitAsync();
        }
        catch (ArgumentException)
        {
            // Parent already exited before watchdog attached
        }
        catch
        {
            return 1;
        }

        // Brief grace in case normal DisposeAsync is finishing its final write
        await Task.Delay(350);

        try
        {
            if (!File.Exists(statePath))
                return 0;

            var state = JsonSerializer.Deserialize<CloakWatchdogState>(File.ReadAllText(statePath));
            if (state is null || state.CleanExit || state.ParentPid != parentPid)
                return 0;

            GamepadCloakService.RestoreAndCleanupForWatchdog(state);
            try { File.Delete(statePath); } catch { }
        }
        catch
        {
            return 1;
        }

        return 0;
    }
}
