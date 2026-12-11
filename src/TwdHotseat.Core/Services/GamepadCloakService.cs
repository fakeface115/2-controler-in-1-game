using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Nefarius.Drivers.HidHide;
using TwdHotseat.Core.Native;

namespace TwdHotseat.Core.Services;

public sealed record CloakOperationResult(
    bool Success,
    bool IsCloakActive,
    bool NeedsRestart,
    bool SteamInWhitelistWarning,
    int HiddenCount,
    string SummaryMessage,
    IReadOnlyList<string> Logs);

public sealed record CloakWatchdogState(
    int ParentPid,
    bool CleanExit,
    List<string> HiddenInstanceIds,
    List<string> RestartNodeIds);

/// <summary>
/// Manages zero-manual-intervention physical gamepad hiding via Nefarius.Drivers.HidHide,
/// silent device stack restart via cfgmgr32.dll (CM_Disable_DevNode -> 250ms -> CM_Enable_DevNode),
/// automatic restoration on DisposeAsync, and companion --watchdog crash recovery.
/// </summary>
public sealed class GamepadCloakService : IAsyncDisposable
{
    private readonly HidHideControlService _hidHide = new();
    private readonly SemaphoreSlim _gate = new(1, 1);

    private readonly HashSet<string> _addedInstanceIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _managedRestartNodes = new(StringComparer.OrdinalIgnoreCase);
    private Process? _watchdogProcess;
    private bool _weEnabledCloak;
    private bool _disposed;

    public static string DefaultWatchdogStatePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TwdHotseat", "cloak-watchdog.json");

    public bool IsDriverReady
    {
        get
        {
            try { return _hidHide.IsInstalled && _hidHide.IsOperational; }
            catch { return false; }
        }
    }

    public bool IsCloakActive
    {
        get
        {
            try { return IsDriverReady && _hidHide.IsActive; }
            catch { return false; }
        }
    }

    public bool HasSteamInWhitelist()
    {
        try
        {
            return IsDriverReady && _hidHide.ApplicationPaths.Any(p =>
                Path.GetFileName(p).Equals("steam.exe", StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return false;
        }
    }

    public bool RemoveSteamFromWhitelist()
    {
        try
        {
            if (!IsDriverReady) return false;
            var steamPaths = _hidHide.ApplicationPaths
                .Where(p => Path.GetFileName(p).Equals("steam.exe", StringComparison.OrdinalIgnoreCase))
                .ToList();
            foreach (string sp in steamPaths)
            {
                _hidHide.RemoveApplicationPath(sp);
            }
            return steamPaths.Count > 0;
        }
        catch
        {
            return false;
        }
    }

    public async Task<CloakOperationResult> EnableCloakAsync(
        Func<Task>? reconnectVirtualWhileDisabledAsync = null,
        CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        var logs = new List<string>();
        try
        {
            if (!IsDriverReady)
            {
                return new CloakOperationResult(false, false, false, false, 0,
                    "HidHide 驱动未安装或未正常运行。", logs);
            }

            var scanned = PnPGamepadScanner.ScanPhysicalGamepads();
            if (scanned.InstanceIdsToHide.Count == 0)
            {
                return new CloakOperationResult(false, _hidHide.IsActive, false, HasSteamInWhitelist(), 0,
                    "未检测到物理手柄（已自动排除 ViGEm 虚拟手柄）。", logs);
            }

            foreach (string d in scanned.DetectedDescriptions)
                logs.Add($"发现物理设备: {d}");

            // 1. Ensure normal whitelist mode (not inverse)
            if (_hidHide.IsAppListInverted)
            {
                _hidHide.IsAppListInverted = false;
                logs.Add("已关闭 HidHide 反向模式 (IsAppListInverted = false)");
            }

            // 2. Register current executable(s) in HidHide whitelist
            string appPath = ResolveAppPath();
            if (!string.IsNullOrWhiteSpace(appPath))
            {
                _hidHide.AddApplicationPath(appPath, throwIfInvalid: false);
                logs.Add($"已加入白名单: {appPath}");
            }
            if (!string.IsNullOrWhiteSpace(Environment.ProcessPath) &&
                !Environment.ProcessPath.Equals(appPath, StringComparison.OrdinalIgnoreCase))
            {
                _hidHide.AddApplicationPath(Environment.ProcessPath, throwIfInvalid: false);
                logs.Add($"已加入进程路径白名单: {Environment.ProcessPath}");
            }

            // 3. Warn if steam.exe is in whitelist (would bypass hiding)
            bool steamWarning = HasSteamInWhitelist();
            if (steamWarning)
            {
                logs.Add("警告: 检测到 steam.exe 在 HidHide 白名单中，可能导致 Steam 穿透隐藏读取物理手柄！");
            }

            // 4. Clean any stale/virtual blocked entries and add current physical USB + HID IDs
            foreach (string existing in _hidHide.BlockedInstanceIds.ToList())
            {
                if (PnPGamepadScanner.IsVirtualViGEmNode(existing) ||
                    !scanned.InstanceIdsToHide.Contains(existing, StringComparer.OrdinalIgnoreCase))
                {
                    _hidHide.RemoveBlockedInstanceId(existing);
                    logs.Add($"清理旧/虚拟规则: {existing}");
                }
            }

            _addedInstanceIds.Clear();
            _managedRestartNodes.Clear();

            foreach (string id in scanned.InstanceIdsToHide)
            {
                _hidHide.AddBlockedInstanceId(id);
                _addedInstanceIds.Add(id);
                logs.Add($"已隐藏实例: {id}");
            }

            foreach (string root in scanned.TopRestartNodeIds)
                _managedRestartNodes.Add(root);

            // 5. Activate global hiding
            _hidHide.IsActive = true;
            _weEnabledCloak = true;
            logs.Add("已开启 HidHide 全局隐藏 (IsActive = true)");

            // Write Watchdog state and launch companion --watchdog before restarting device stacks
            WriteWatchdogState(cleanExit: false);
            EnsureWatchdogRunning();

            // 6. Silently rebuild physical device stacks (Disable -> 250ms -> Reconnect ViGEm -> Enable)
            bool needsRestart = await RestartDeviceStacksAsync(
                _managedRestartNodes,
                reconnectVirtualWhileDisabledAsync,
                logs,
                ct);

            string summary = needsRestart
                ? $"已隐藏 {scanned.InstanceIdsToHide.Count} 个设备节点，但系统返回 CR_NEED_RESTART（建议重启生效）。"
                : $"已静默隐藏 {scanned.InstanceIdsToHide.Count} 个物理节点并重建设备栈。";

            return new CloakOperationResult(
                Success: true,
                IsCloakActive: _hidHide.IsActive,
                NeedsRestart: needsRestart,
                SteamInWhitelistWarning: steamWarning,
                HiddenCount: scanned.InstanceIdsToHide.Count,
                SummaryMessage: summary,
                Logs: logs);
        }
        catch (Exception ex)
        {
            logs.Add($"开启隐藏异常: {ex.Message}");
            return new CloakOperationResult(false, IsCloakActive, false, HasSteamInWhitelist(), 0,
                $"开启防抢保护失败: {ex.Message}", logs);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<CloakOperationResult> DisableCloakAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        var logs = new List<string>();
        try
        {
            bool needsRestart = await RestoreInternalAsync(logs, ct);
            MarkWatchdogCleanExit();
            return new CloakOperationResult(
                Success: true,
                IsCloakActive: IsCloakActive,
                NeedsRestart: needsRestart,
                SteamInWhitelistWarning: false,
                HiddenCount: 0,
                SummaryMessage: "已恢复物理手柄可见状态并重建设备栈。",
                Logs: logs);
        }
        catch (Exception ex)
        {
            logs.Add($"恢复异常: {ex.Message}");
            return new CloakOperationResult(false, IsCloakActive, false, false, 0, ex.Message, logs);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;

        await _gate.WaitAsync();
        try
        {
            if (_weEnabledCloak || _addedInstanceIds.Count > 0)
            {
                var logs = new List<string>();
                await RestoreInternalAsync(logs, CancellationToken.None);
            }
            MarkWatchdogCleanExit();
        }
        catch
        {
            // Best-effort cleanup on shutdown; watchdog also covers if incomplete
        }
        finally
        {
            _gate.Release();
            _gate.Dispose();
        }
    }

    private async Task<bool> RestoreInternalAsync(List<string> logs, CancellationToken ct)
    {
        var restartNodes = _managedRestartNodes.ToList();
        var toRemove = _addedInstanceIds.ToList();

        if (IsDriverReady)
        {
            foreach (string id in toRemove)
            {
                try
                {
                    _hidHide.RemoveBlockedInstanceId(id);
                    logs.Add($"已移除隐藏规则: {id}");
                }
                catch { }
            }

            if (_weEnabledCloak)
            {
                try
                {
                    _hidHide.IsActive = false;
                    logs.Add("已关闭 HidHide 全局隐藏 (IsActive = false)");
                }
                catch { }
            }
        }

        _addedInstanceIds.Clear();
        _managedRestartNodes.Clear();
        _weEnabledCloak = false;

        if (restartNodes.Count == 0)
            return false;

        return await RestartDeviceStacksAsync(restartNodes, null, logs, ct);
    }

    /// <summary>
    /// Static synchronous-capable restore entry used by CloakWatchdog after abnormal main-process termination.
    /// </summary>
    public static void RestoreAndCleanupForWatchdog(CloakWatchdogState state)
    {
        try
        {
            var svc = new HidHideControlService();
            if (svc.IsInstalled && svc.IsOperational)
            {
                foreach (string id in state.HiddenInstanceIds)
                {
                    try { svc.RemoveBlockedInstanceId(id); } catch { }
                }
                try { svc.IsActive = false; } catch { }
            }
        }
        catch { }

        if (state.RestartNodeIds.Count > 0)
        {
            RestartDeviceStacksAsync(state.RestartNodeIds, null, [], CancellationToken.None).GetAwaiter().GetResult();
        }
    }

    public static async Task<bool> RestartDeviceStacksAsync(
        IReadOnlyCollection<string> topNodeIds,
        Func<Task>? whileDisabledAsync,
        List<string> logs,
        CancellationToken ct)
    {
        bool needsRestart = false;
        var disabledDevInsts = new List<(string Id, uint DevInst)>();

        foreach (string id in topNodeIds)
        {
            if (CfgMgr32Native.CM_Locate_DevNodeW(out uint devInst, id, CfgMgr32Native.CM_LOCATE_DEVNODE_NORMAL) != CfgMgr32Native.CR_SUCCESS)
            {
                logs.Add($"跳过不存在节点: {id}");
                continue;
            }

            uint cr = CfgMgr32Native.CM_Disable_DevNode(devInst, CfgMgr32Native.CM_DISABLE_POLITE | CfgMgr32Native.CM_DISABLE_UI_NOT_OK);
            logs.Add($"CM_Disable_DevNode({id}) -> {CfgMgr32Native.FormatConfigRet(cr)}");
            if (cr == CfgMgr32Native.CR_NEED_RESTART)
                needsRestart = true;

            disabledDevInsts.Add((id, devInst));
        }

        if (disabledDevInsts.Count > 0)
        {
            await Task.Delay(250, ct);
        }

        if (whileDisabledAsync is not null)
        {
            await whileDisabledAsync();
        }

        foreach (var (id, devInst) in disabledDevInsts)
        {
            uint cr = CfgMgr32Native.CM_Enable_DevNode(devInst, 0);
            logs.Add($"CM_Enable_DevNode({id}) -> {CfgMgr32Native.FormatConfigRet(cr)}");
            if (cr == CfgMgr32Native.CR_NEED_RESTART)
                needsRestart = true;
        }

        return needsRestart;
    }

    private void WriteWatchdogState(bool cleanExit)
    {
        try
        {
            string path = DefaultWatchdogStatePath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var state = new CloakWatchdogState(
                ParentPid: Environment.ProcessId,
                CleanExit: cleanExit,
                HiddenInstanceIds: _addedInstanceIds.ToList(),
                RestartNodeIds: _managedRestartNodes.ToList());
            File.WriteAllText(path, JsonSerializer.Serialize(state));
        }
        catch { }
    }

    private static void MarkWatchdogCleanExit()
    {
        try
        {
            string path = DefaultWatchdogStatePath;
            if (!File.Exists(path)) return;
            var cur = JsonSerializer.Deserialize<CloakWatchdogState>(File.ReadAllText(path));
            if (cur is not null)
            {
                File.WriteAllText(path, JsonSerializer.Serialize(cur with { CleanExit = true }));
            }
        }
        catch { }
    }

    private void EnsureWatchdogRunning()
    {
        try
        {
            if (_watchdogProcess is not null && !_watchdogProcess.HasExited)
                return;

            string exe = ResolveAppPath();
            if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
                return;

            _watchdogProcess = Process.Start(new ProcessStartInfo
            {
                FileName = exe,
                Arguments = $"--watchdog {Environment.ProcessId} \"{DefaultWatchdogStatePath}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            });
        }
        catch { }
    }

    private static string ResolveAppPath()
    {
        string candidate = Path.Combine(AppContext.BaseDirectory, "TwdHotseat.exe");
        return File.Exists(candidate) ? candidate : (Environment.ProcessPath ?? candidate);
    }
}
