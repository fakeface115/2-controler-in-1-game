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
    List<string> RestartNodeIds,
    bool TurnOffCloak = false);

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

    public async Task<CloakOperationResult> EnableCloakAsync(
        PhysicalGamepadDeviceSet scanned,
        Func<Task>? reconnectVirtualWhileDisabledAsync = null,
        CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        var logs = new List<string>();
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!IsDriverReady)
                throw new InvalidOperationException("HidHide 驱动未正常运行。");
            if (_hidHide.IsAppListInverted)
                throw new InvalidOperationException("HidHide 正在使用反向模式，请先切换为白名单模式。");

            // Preserve rules owned by other software, including currently disconnected devices.
            var missing = MissingRules(scanned.InstanceIdsToHide, _hidHide.BlockedInstanceIds);
            var restart = scanned.TopRestartNodeIds.Where(missing.Contains).ToArray();
            if (scanned.InstanceIdsToHide.Count > 0)
            {
                RegisterApplication(ResolveAppPath());
                if (Environment.ProcessPath is string processPath)
                    RegisterApplication(processPath);

                _addedInstanceIds.UnionWith(missing);
                _managedRestartNodes.UnionWith(restart);
                _weEnabledCloak |= !_hidHide.IsActive;

                // Persist the rollback plan before changing any device rules.
                WriteWatchdogState(cleanExit: false);
                EnsureWatchdogRunning();
                foreach (var id in missing)
                {
                    _hidHide.AddBlockedInstanceId(id);
                    logs.Add($"已隐藏实例: {id}");
                }
                if (!_hidHide.IsActive) _hidHide.IsActive = true;
            }

            bool needsRestart = restart.Length > 0 && await RestartDeviceStacksAsync(
                restart, reconnectVirtualWhileDisabledAsync, logs, ct).ConfigureAwait(false);

            int count = scanned.InstanceIdsToHide.Count;
            string summary = count == 0 ? "等待物理手柄接入。"
                : needsRestart ? "已设置隐藏规则，部分设备需要重新连接或重启系统后生效。"
                : $"已设置 {count} 个物理设备节点的隐藏规则。";
            return new(true, IsCloakActive, needsRestart, HasSteamInWhitelist(), count, summary, logs);
        }
        catch (Exception ex)
        {
            logs.Add(ex.Message);
            try
            {
                await RestoreInternalAsync(logs, CancellationToken.None).ConfigureAwait(false);
                MarkWatchdogCleanExit();
            }
            catch (Exception rollback) { logs.Add($"恢复失败: {rollback.Message}"); }
            return new(false, IsCloakActive, false, false, 0, $"开启防抢保护失败: {ex.Message}", logs);
        }
        finally
        {
            _gate.Release();
        }
    }

    public static HashSet<string> MissingRules(IEnumerable<string> scanned, IEnumerable<string> blocked) =>
        scanned.Except(blocked, StringComparer.OrdinalIgnoreCase).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private void RegisterApplication(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || _hidHide.ApplicationPaths.Contains(path, StringComparer.OrdinalIgnoreCase))
            return;
        _hidHide.AddApplicationPath(path);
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
            _watchdogProcess?.Dispose();
            _gate.Dispose();
        }
    }

    private async Task<bool> RestoreInternalAsync(List<string> logs, CancellationToken ct)
    {
        if (_addedInstanceIds.Count == 0 && !_weEnabledCloak && _managedRestartNodes.Count == 0)
            return false;

        RestoreRules(_hidHide, _addedInstanceIds, _weEnabledCloak);
        bool needsRestart = await RestartDeviceStacksAsync(_managedRestartNodes, null, logs, ct).ConfigureAwait(false);
        _addedInstanceIds.Clear();
        _managedRestartNodes.Clear();
        _weEnabledCloak = false;
        return needsRestart;
    }

    private static void RestoreRules(HidHideControlService service, IEnumerable<string> owned, bool turnOff)
    {
        if (!service.IsInstalled || !service.IsOperational)
            throw new InvalidOperationException("HidHide 驱动不可用，未完成恢复。");

        var existing = service.BlockedInstanceIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var id in owned.Where(existing.Contains))
            service.RemoveBlockedInstanceId(id);
        if (turnOff) service.IsActive = false;
    }

    public static void RestoreAndCleanupForWatchdog(CloakWatchdogState state)
    {
        RestoreRules(new HidHideControlService(), state.HiddenInstanceIds, state.TurnOffCloak);
        RestartDeviceStacksAsync(state.RestartNodeIds, null, [], CancellationToken.None).GetAwaiter().GetResult();
    }

    public static Task<bool> RestartDeviceStacksAsync(
        IReadOnlyCollection<string> topNodeIds,
        Func<Task>? whileDisabledAsync,
        List<string> logs,
        CancellationToken ct)
    {
        if (topNodeIds.Count == 0) return Task.FromResult(false);

        // Recheck class and ancestry even for IDs recovered from a previous watchdog file.
        var nodes = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
        foreach (string id in topNodeIds)
        {
            if (CfgMgr32Native.CM_Locate_DevNodeW(out uint node, id, 0) == CfgMgr32Native.CR_SUCCESS &&
                CfgMgr32Native.GetGuidProperty(node, CfgMgr32Native.DEVPKEY_Device_ClassGuid) == CfgMgr32Native.XnaCompositeClassGuid &&
                !PnPGamepadScanner.IsVirtualViGEmNode(id))
                nodes[id] = node;
        }

        return CycleNodesAsync(nodes.Keys,
            id => CfgMgr32Native.CM_Disable_DevNode(nodes[id], CfgMgr32Native.CM_DISABLE_UI_NOT_OK),
            id => CfgMgr32Native.CM_Enable_DevNode(nodes[id], 0),
            whileDisabledAsync, logs, ct);
    }

    internal static async Task<bool> CycleNodesAsync(
        IEnumerable<string> nodes, Func<string, uint> disable, Func<string, uint> enable,
        Func<Task>? whileDisabledAsync, List<string> logs, CancellationToken ct)
    {
        var disabled = new List<string>();
        bool needsRestart = false;
        try
        {
            foreach (string id in nodes)
            {
                ct.ThrowIfCancellationRequested();
                uint cr = disable(id);
                if (cr == CfgMgr32Native.CR_SUCCESS) disabled.Add(id);
                else needsRestart = true;
                logs.Add($"禁用 {id}: {CfgMgr32Native.FormatConfigRet(cr)}");
            }
            if (disabled.Count > 0)
            {
                await Task.Delay(250, ct).ConfigureAwait(false);
                if (whileDisabledAsync != null) await whileDisabledAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            var failures = new List<Exception>();
            foreach (string id in disabled)
            {
                try
                {
                    uint cr = enable(id);
                    logs.Add($"恢复 {id}: {CfgMgr32Native.FormatConfigRet(cr)}");
                    if (cr == CfgMgr32Native.CR_NEED_RESTART) needsRestart = true;
                    else if (cr != CfgMgr32Native.CR_SUCCESS)
                        failures.Add(new InvalidOperationException($"恢复 {id} 失败: {CfgMgr32Native.FormatConfigRet(cr)}"));
                }
                catch (Exception ex) { failures.Add(ex); }
            }
            if (failures.Count > 0) throw new AggregateException(failures);
        }
        return needsRestart;
    }

    private void WriteWatchdogState(bool cleanExit)
    {
        string path = DefaultWatchdogStatePath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var state = new CloakWatchdogState(Environment.ProcessId, cleanExit,
            _addedInstanceIds.ToList(), _managedRestartNodes.ToList(), _weEnabledCloak);
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(state));
        File.Move(path + ".tmp", path, overwrite: true);
    }

    private static void MarkWatchdogCleanExit()
    {
        try
        {
            string path = DefaultWatchdogStatePath;
            if (!File.Exists(path)) return;
            var cur = JsonSerializer.Deserialize<CloakWatchdogState>(File.ReadAllText(path));
            if (cur?.ParentPid == Environment.ProcessId)
            {
                File.WriteAllText(path, JsonSerializer.Serialize(cur with { CleanExit = true }));
            }
        }
        catch { }
    }

    private void EnsureWatchdogRunning()
    {
        if (_watchdogProcess is not null && !_watchdogProcess.HasExited)
            return;

        _watchdogProcess = Process.Start(new ProcessStartInfo
        {
            FileName = ResolveAppPath(),
            Arguments = $"--watchdog {Environment.ProcessId} \"{DefaultWatchdogStatePath}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden
        }) ?? throw new InvalidOperationException("无法启动崩溃恢复进程。");
    }

    private static string ResolveAppPath()
    {
        string candidate = Path.Combine(AppContext.BaseDirectory, "TwdHotseat.exe");
        return File.Exists(candidate) ? candidate : (Environment.ProcessPath ?? candidate);
    }
}
