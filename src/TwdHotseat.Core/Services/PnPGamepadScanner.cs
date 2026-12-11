using TwdHotseat.Core.Native;

namespace TwdHotseat.Core.Services;

public sealed record PhysicalGamepadDeviceSet(
    IReadOnlyList<string> InstanceIdsToHide,
    IReadOnlyList<string> TopRestartNodeIds,
    IReadOnlyList<string> DetectedDescriptions);

/// <summary>
/// Pure Win32 cfgmgr32.dll + RawInput scanner that enumerates physical XnaComposite (xusb22)
/// and HIDClass (UsagePage=0x01, Usage=0x04/0x05) gamepads, strictly excluding ViGEm virtual
/// controllers by walking the full CM_Get_Parent ancestor chain (ROOT\SYSTEM\ or VIGEM).
/// Zero WMI / PowerShell subprocesses.
/// </summary>
public static class PnPGamepadScanner
{
    public static bool IsVirtualAncestorId(string? instanceId)
    {
        if (string.IsNullOrWhiteSpace(instanceId))
            return false;

        return instanceId.Contains(@"ROOT\SYSTEM\", StringComparison.OrdinalIgnoreCase) ||
               instanceId.Contains("VIGEM", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsVirtualBusAncestorChain(IEnumerable<string> ancestorInstanceIds)
    {
        foreach (string id in ancestorInstanceIds)
        {
            if (IsVirtualAncestorId(id))
                return true;
        }
        return false;
    }

    /// <summary>
    /// Walks up the entire PnP parent chain via CM_Get_Parent and returns true if the node itself
    /// or any ancestor belongs to ROOT\SYSTEM\ or VIGEM.
    /// </summary>
    public static bool IsVirtualViGEmNode(string instanceId)
    {
        if (IsVirtualAncestorId(instanceId))
            return true;

        if (CfgMgr32Native.CM_Locate_DevNodeW(out uint devInst, instanceId, CfgMgr32Native.CM_LOCATE_DEVNODE_NORMAL) != CfgMgr32Native.CR_SUCCESS)
            return false;

        var visited = new HashSet<uint> { devInst };
        uint current = devInst;

        while (CfgMgr32Native.CM_Get_Parent(out uint parent, current, 0) == CfgMgr32Native.CR_SUCCESS && parent != 0)
        {
            if (!visited.Add(parent))
                break;

            string? parentId = CfgMgr32Native.GetDeviceId(parent);
            if (IsVirtualAncestorId(parentId))
                return true;

            current = parent;
        }

        return false;
    }

    /// <summary>
    /// Checks whether a HIDClass PnP node is a Gamepad (0x05) or Joystick (0x04) on UsagePage 0x01,
    /// using RawInput active set plus DEVPKEY_Device_HardwareIds / CompatibleIds fallback.
    /// </summary>
    public static bool IsHidGameControllerNode(string instanceId, IReadOnlySet<string> rawInputGameControllerIds)
    {
        if (rawInputGameControllerIds.Contains(instanceId))
            return true;

        if (CfgMgr32Native.CM_Locate_DevNodeW(out uint devInst, instanceId, CfgMgr32Native.CM_LOCATE_DEVNODE_NORMAL) != CfgMgr32Native.CR_SUCCESS)
            return false;

        var hwIds = CfgMgr32Native.GetStringListProperty(devInst, CfgMgr32Native.DEVPKEY_Device_HardwareIds);
        var compatIds = CfgMgr32Native.GetStringListProperty(devInst, CfgMgr32Native.DEVPKEY_Device_CompatibleIds);

        foreach (string id in hwIds.Concat(compatIds))
        {
            if (id.Contains("HID_DEVICE_SYSTEM_GAME", StringComparison.OrdinalIgnoreCase) ||
                id.Contains("HID_DEVICE_UP:0001_U:0005", StringComparison.OrdinalIgnoreCase) ||
                id.Contains("HID_DEVICE_UP:0001_U:0004", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public static PhysicalGamepadDeviceSet ScanPhysicalGamepads()
    {
        var hideSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var restartRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var descriptions = new List<string>();

        // 1. Authoritative active HID Gamepad (0x05) / Joystick (0x04) instances from RawInput
        var rawGameControllerIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in ControllerDetector.DetectPhysicalHidControllers())
        {
            string? inst = HidHideService.ConvertRawInputPathToInstancePath(raw.DevicePath);
            if (!string.IsNullOrWhiteSpace(inst))
                rawGameControllerIds.Add(inst);
        }

        // Collect all present HIDClass nodes and index by ContainerId + game controller eligibility
        var presentHidIds = CfgMgr32Native.GetPresentDeviceIdsByClass(CfgMgr32Native.HidClassGuid);
        var hidByContainer = new Dictionary<Guid, List<string>>();
        var gameHidSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (string hidId in presentHidIds)
        {
            if (!hidId.StartsWith(@"HID\", StringComparison.OrdinalIgnoreCase))
                continue;

            if (IsVirtualViGEmNode(hidId))
                continue;

            if (!IsHidGameControllerNode(hidId, rawGameControllerIds))
                continue;

            gameHidSet.Add(hidId);

            if (CfgMgr32Native.CM_Locate_DevNodeW(out uint hidInst, hidId, CfgMgr32Native.CM_LOCATE_DEVNODE_NORMAL) == CfgMgr32Native.CR_SUCCESS)
            {
                Guid? cid = CfgMgr32Native.GetGuidProperty(hidInst, CfgMgr32Native.DEVPKEY_Device_ContainerId);
                if (cid.HasValue && cid.Value != Guid.Empty)
                {
                    if (!hidByContainer.TryGetValue(cid.Value, out var list))
                    {
                        list = [];
                        hidByContainer[cid.Value] = list;
                    }
                    list.Add(hidId);
                }
            }
        }

        // 2. Scan XnaComposite class devices (xusb22.sys Xbox 360 compatible controllers)
        var xnaCoveredHidIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var xnaIds = CfgMgr32Native.GetPresentDeviceIdsByClass(CfgMgr32Native.XnaCompositeClassGuid);

        foreach (string xnaId in xnaIds)
        {
            if (IsVirtualViGEmNode(xnaId))
                continue;

            if (CfgMgr32Native.CM_Locate_DevNodeW(out uint xnaInst, xnaId, CfgMgr32Native.CM_LOCATE_DEVNODE_NORMAL) != CfgMgr32Native.CR_SUCCESS)
                continue;

            // Collect USB parent node itself + restart root
            hideSet.Add(xnaId);
            restartRoots.Add(xnaId);

            string? desc = CfgMgr32Native.GetStringProperty(xnaInst, CfgMgr32Native.DEVPKEY_Device_FriendlyName)
                           ?? CfgMgr32Native.GetStringProperty(xnaInst, CfgMgr32Native.DEVPKEY_Device_DeviceDesc);
            descriptions.Add($"{(string.IsNullOrWhiteSpace(desc) ? "XnaComposite" : desc)} ({xnaId})");

            // Collect all HID game controller children under this XnaComposite device
            foreach (uint childInst in CfgMgr32Native.GetAllChildrenRecursive(xnaInst))
            {
                string? childId = CfgMgr32Native.GetDeviceId(childInst);
                if (string.IsNullOrWhiteSpace(childId) || !childId.StartsWith(@"HID\", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (gameHidSet.Contains(childId) || IsHidGameControllerNode(childId, rawGameControllerIds))
                {
                    hideSet.Add(childId);
                    xnaCoveredHidIds.Add(childId);
                }
            }

            // Also collect any HID game controller sharing the same DEVPKEY_Device_ContainerId
            Guid? containerId = CfgMgr32Native.GetGuidProperty(xnaInst, CfgMgr32Native.DEVPKEY_Device_ContainerId);
            if (containerId.HasValue && hidByContainer.TryGetValue(containerId.Value, out var sameContainerHids))
            {
                foreach (string hidId in sameContainerHids)
                {
                    hideSet.Add(hidId);
                    xnaCoveredHidIds.Add(hidId);
                }
            }
        }

        // 3. Collect standalone HIDClass physical game controllers (e.g., xinputhid.inf / dc1-controller Xbox One/Series, PS, Switch)
        foreach (string hidId in gameHidSet)
        {
            if (xnaCoveredHidIds.Contains(hidId))
                continue;

            hideSet.Add(hidId);

            string restartTarget = hidId;
            if (CfgMgr32Native.CM_Locate_DevNodeW(out uint hidInst, hidId, CfgMgr32Native.CM_LOCATE_DEVNODE_NORMAL) == CfgMgr32Native.CR_SUCCESS)
            {
                if (CfgMgr32Native.CM_Get_Parent(out uint parentInst, hidInst, 0) == CfgMgr32Native.CR_SUCCESS && parentInst != 0)
                {
                    string? parentId = CfgMgr32Native.GetDeviceId(parentInst);
                    Guid? parentClass = CfgMgr32Native.GetGuidProperty(parentInst, CfgMgr32Native.DEVPKEY_Device_ClassGuid);
                    if (!string.IsNullOrWhiteSpace(parentId) &&
                        !IsVirtualAncestorId(parentId) &&
                        parentClass == CfgMgr32Native.HidClassGuid &&
                        parentId.StartsWith(@"USB\", StringComparison.OrdinalIgnoreCase))
                    {
                        restartTarget = parentId;
                    }
                }

                string? desc = CfgMgr32Native.GetStringProperty(hidInst, CfgMgr32Native.DEVPKEY_Device_FriendlyName)
                               ?? CfgMgr32Native.GetStringProperty(hidInst, CfgMgr32Native.DEVPKEY_Device_DeviceDesc);
                descriptions.Add($"{(string.IsNullOrWhiteSpace(desc) ? "HID Gamepad" : desc)} ({hidId})");
            }

            restartRoots.Add(restartTarget);
        }

        return new PhysicalGamepadDeviceSet(
            InstanceIdsToHide: hideSet.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList(),
            TopRestartNodeIds: restartRoots.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList(),
            DetectedDescriptions: descriptions);
    }
}
