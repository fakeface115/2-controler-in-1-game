using TwdHotseat.Core.Native;
using TwdHotseat.Core.Services;

namespace TwdHotseat.App.Services;

public sealed record HardwareStatus(bool DriversReady, bool Monitoring, bool Protected,
    CloakOperationResult? Result, string? Error);

/// <summary>Serializes hardware changes and keeps device I/O off the dispatcher and input loop.</summary>
public sealed class HardwareMonitor(MergerRunner runner, ViGEmOutputSink sink) : IAsyncDisposable
{
    private readonly GamepadCloakService _cloak = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _started;
    private bool _monitoring = true;
    private bool _protected;
    private bool _driversReady;
    private string[] _lastDevices = [];
    private int _previousMask = -1;
    private bool _disposed;

    public Task<HardwareStatus> RefreshAsync(bool? enable = null) => Task.Run(async () =>
    {
        await _gate.WaitAsync();
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (enable.HasValue) _monitoring = enable.Value;
            bool first = !_started;
            if (first || enable.HasValue)
            {
                _driversReady = DriverDetector.Detect().AllReady;
                sink.Connect();
                _started = true;
            }

            int mask = ControllerDetector.GetConnectedXInputSlots().Aggregate(0, (m, s) => m | (1 << s));
            bool retry = sink.VirtualUserIndex is int slot ? (mask & (1 << slot)) == 0
                : mask != _previousMask || enable == true;
            _previousMask = mask;

            if (!first && retry && _driversReady)
            {
                runner.Stop();
                sink.Reconnect();
            }

            CloakOperationResult? result = null;
            var devices = ControllerDetector.DetectPhysicalHidControllers();
            if (!_monitoring || sink.VirtualUserIndex is null)
            {
                if (_protected || enable == false)
                {
                    runner.Stop();
                    result = await _cloak.DisableCloakAsync();
                    _protected = !result.Success;
                    _lastDevices = [];
                }
            }
            else if (_driversReady)
            {
                var scan = PnPGamepadScanner.ScanPhysicalGamepads(devices);
                if (first || enable == true || !_lastDevices.SequenceEqual(scan.InstanceIdsToHide, StringComparer.OrdinalIgnoreCase))
                {
                    runner.Stop();
                    result = await _cloak.EnableCloakAsync(scan, first ? () =>
                    {
                        sink.Reconnect();
                        if (sink.VirtualUserIndex is null)
                            throw new InvalidOperationException("虚拟槽位未确认，已停止隔离。");
                        return Task.CompletedTask;
                    } : null);
                    _protected = result.Success && result.IsCloakActive && result.HiddenCount > 0;
                    if (result.Success)
                        _lastDevices = scan.InstanceIdsToHide.ToArray();
                    else
                        _monitoring = false;
                    if (scan.TopRestartNodeIds.Count > 0)
                    {
                        await Task.Delay(350);
                        devices = ControllerDetector.DetectPhysicalHidControllers();
                    }
                }
            }

            runner.RefreshHardwareMetadata(devices);
            runner.AutoAssignPhysicalSlots();
            return new HardwareStatus(_driversReady, _monitoring, _protected, result,
                result is { Success: false } ? result.SummaryMessage : null);
        }
        catch (Exception ex)
        {
            return new HardwareStatus(_driversReady, _monitoring, _protected, null, ex.Message);
        }
        finally
        {
            try
            {
                if (!_disposed && !runner.IsRunning) runner.Start();
            }
            finally { _gate.Release(); }
        }
    });

    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            _disposed = true;
            try { runner.Dispose(); }
            finally { await _cloak.DisposeAsync().ConfigureAwait(false); }
        }
        finally { _gate.Release(); }
    }
}
