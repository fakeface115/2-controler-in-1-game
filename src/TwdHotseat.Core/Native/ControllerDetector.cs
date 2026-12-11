using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using TwdHotseat.Core.Models;

namespace TwdHotseat.Core.Native;

public sealed record DetectedPhysicalController(
    string DevicePath,
    ushort VendorId,
    ushort ProductId,
    string DisplayName,
    ControllerBrandKind Brand,
    bool IsVirtualViGEm);

public sealed record ControllerSlotSummary(
    int SlotIndex,
    bool IsXInputConnected,
    bool IsOurVirtualController,
    string SubTypeText,
    ControllerBrandKind InferredBrand,
    string InferredLabel);

/// <summary>
/// Detects connected physical HID controllers (reading USB product strings via hid.dll)
/// and XInput slot capabilities, cleanly excluding the virtual ViGEmBus controller.
/// </summary>
public static class ControllerDetector
{
    private const uint RimTypeHid = 2;
    private const uint RidiDeviceName = 0x20000007;
    private const uint RidiDeviceInfo = 0x2000000b;
    private const ushort UsagePageGenericDesktop = 0x01;
    private const ushort UsageJoystick = 0x04;
    private const ushort UsageGamepad = 0x05;

    private const uint FileShareRead = 1;
    private const uint FileShareWrite = 2;
    private const uint OpenExisting = 3;

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputDeviceList
    {
        public IntPtr hDevice;
        public uint dwType;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct RidDeviceInfo
    {
        [FieldOffset(0)] public uint cbSize;
        [FieldOffset(4)] public uint dwType;
        [FieldOffset(8)] public uint dwVendorId;
        [FieldOffset(12)] public uint dwProductId;
        [FieldOffset(16)] public uint dwVersionNumber;
        [FieldOffset(20)] public ushort usUsagePage;
        [FieldOffset(22)] public ushort usUsage;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XInputCapabilities
    {
        public byte Type;
        public byte SubType;
        public ushort Flags;
        public ushort wButtons;
        public byte bLeftTrigger;
        public byte bRightTrigger;
        public short sThumbLX;
        public short sThumbLY;
        public short sThumbRX;
        public short sThumbRY;
        public ushort wLeftMotorSpeed;
        public ushort wRightMotorSpeed;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetRawInputDeviceList(
        [Out] RawInputDeviceList[]? pRawInputDeviceList,
        ref uint puiNumDevices,
        uint cbSize);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetRawInputDeviceInfoW(
        IntPtr hDevice,
        uint uiCommand,
        IntPtr pData,
        ref uint pcbSize);

    [DllImport("xinput1_4.dll", EntryPoint = "XInputGetCapabilities")]
    private static extern int XInputGetCapabilities(int dwUserIndex, uint dwFlags, out XInputCapabilities pCapabilities);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("hid.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool HidD_GetProductString(
        SafeFileHandle hidDeviceObject,
        byte[] buffer,
        uint bufferLength);

    [DllImport("hid.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool HidD_GetManufacturerString(
        SafeFileHandle hidDeviceObject,
        byte[] buffer,
        uint bufferLength);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Locate_DevNodeW(out uint pdnDevInst, string pDeviceID, uint ulFlags);

    [DllImport("cfgmgr32.dll")]
    private static extern int CM_Get_Parent(out uint pdnDevInst, uint dnDevInst, uint ulFlags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_IDW(uint dnDevInst, char[] Buffer, int BufferLen, uint ulFlags);

    public static bool IsVirtualAncestorId(string? instanceId)
    {
        if (string.IsNullOrWhiteSpace(instanceId))
            return false;

        string id = instanceId.Trim();
        return id.Contains("VIGEM", StringComparison.OrdinalIgnoreCase) ||
               id.Contains("Nefarius", StringComparison.OrdinalIgnoreCase) ||
               id.StartsWith(@"ROOT\", StringComparison.OrdinalIgnoreCase) ||
               id.StartsWith(@"SWD\VIGEM", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Walks up the Windows PnP device tree (up to 6 hops) via cfgmgr32.dll to detect virtual
    /// bus devices (e.g. ViGEmBus Xbox 360 virtual controllers whose grandparent is ROOT\SYSTEM\0001).
    /// </summary>
    public static bool IsVirtualBusDescendant(string? instancePath)
    {
        if (string.IsNullOrWhiteSpace(instancePath))
            return false;

        if (IsVirtualAncestorId(instancePath))
            return true;

        try
        {
            if (CM_Locate_DevNodeW(out uint devInst, instancePath, 0) != 0)
                return false;

            char[] buf = new char[512];
            for (int hop = 0; hop < 6; hop++)
            {
                if (CM_Get_Parent(out uint parent, devInst, 0) != 0 || parent == 0)
                    break;

                if (CM_Get_Device_IDW(parent, buf, buf.Length, 0) == 0)
                {
                    int nul = Array.IndexOf(buf, '\0');
                    string parentId = nul >= 0 ? new string(buf, 0, nul) : new string(buf);
                    if (IsVirtualAncestorId(parentId))
                        return true;
                }

                devInst = parent;
            }
        }
        catch
        {
            // Ignore cfgmgr32 lookup failures on exotic setups
        }

        return false;
    }

    public static List<DetectedPhysicalController> DetectPhysicalHidControllers()
    {
        var results = new List<DetectedPhysicalController>();
        uint count = 0;
        uint structSize = (uint)Marshal.SizeOf<RawInputDeviceList>();

        if (GetRawInputDeviceList(null, ref count, structSize) != 0 || count == 0)
            return results;

        var list = new RawInputDeviceList[count];
        if (GetRawInputDeviceList(list, ref count, structSize) == uint.MaxValue)
            return results;

        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in list)
        {
            if (item.dwType != RimTypeHid) continue;

            var info = new RidDeviceInfo { cbSize = (uint)Marshal.SizeOf<RidDeviceInfo>() };
            uint infoSize = info.cbSize;
            IntPtr infoPtr = Marshal.AllocHGlobal((int)infoSize);
            try
            {
                Marshal.StructureToPtr(info, infoPtr, false);
                if (GetRawInputDeviceInfoW(item.hDevice, RidiDeviceInfo, infoPtr, ref infoSize) == uint.MaxValue)
                    continue;
                info = Marshal.PtrToStructure<RidDeviceInfo>(infoPtr);
            }
            finally
            {
                Marshal.FreeHGlobal(infoPtr);
            }

            if (info.usUsagePage != UsagePageGenericDesktop ||
                (info.usUsage != UsageGamepad && info.usUsage != UsageJoystick))
                continue;

            string devPath = ReadDeviceName(item.hDevice);
            if (!string.IsNullOrEmpty(devPath) && !seenPaths.Add(devPath))
                continue;

            ushort vid = (ushort)info.dwVendorId;
            ushort pid = (ushort)info.dwProductId;
            var (product, manufacturer) = ReadHidStrings(devPath);

            string? instancePath = HidHideService.ConvertRawInputPathToInstancePath(devPath);
            bool isViGEm = manufacturer.Contains("Nefarius", StringComparison.OrdinalIgnoreCase) ||
                           product.Contains("ViGEm", StringComparison.OrdinalIgnoreCase) ||
                           IsVirtualBusDescendant(instancePath);

            var brand = ClassifyController(vid, pid, product);
            string display = !string.IsNullOrWhiteSpace(product) ? product : FormatBrandName(brand);

            results.Add(new DetectedPhysicalController(devPath, vid, pid, display, brand, isViGEm));
        }

        return results;
    }

    /// <summary>
    /// Automatically chooses physical XInput slots (excluding virtualSlot) when configured slots
    /// are disconnected or collide with the virtual ViGEm controller.
    /// </summary>
    public static (int P1Slot, int P2Slot) AutoPickPhysicalSlots(
        IReadOnlyList<int> connectedXInputSlots,
        int? virtualSlot,
        int currentP1Slot,
        int currentP2Slot)
    {
        var physical = connectedXInputSlots
            .Where(s => s is >= 0 and <= 3 && s != virtualSlot)
            .Distinct()
            .OrderBy(s => s)
            .ToList();

        if (physical.Count == 0)
        {
            // Keep current slots unless one points directly at the virtual slot
            int fallback1 = currentP1Slot != virtualSlot ? currentP1Slot : 0;
            int fallback2 = currentP2Slot != virtualSlot && currentP2Slot != fallback1 ? currentP2Slot : (fallback1 == 0 ? 1 : 0);
            return (fallback1, fallback2);
        }

        bool p1Valid = physical.Contains(currentP1Slot);
        int pickedP1 = p1Valid ? currentP1Slot : physical[0];

        bool p2Valid = physical.Contains(currentP2Slot) && currentP2Slot != pickedP1;
        int pickedP2 = p2Valid
            ? currentP2Slot
            : (physical.FirstOrDefault(s => s != pickedP1, -1) is int other && other >= 0
                ? other
                : Enumerable.Range(0, 4).First(s => s != pickedP1 && s != virtualSlot));

        return (pickedP1, pickedP2);
    }

    public static List<int> GetConnectedXInputSlots()
    {
        var list = new List<int>();
        for (int i = 0; i < 4; i++)
        {
            try
            {
                if (XInputGetCapabilities(i, 0, out _) == 0)
                    list.Add(i);
            }
            catch { }
        }
        return list;
    }

    public static ControllerSlotSummary InspectXInputSlot(
        int slotIndex,
        int? virtualUserIndex,
        IReadOnlyList<DetectedPhysicalController> physicalDevices)
    {
        if (slotIndex is < 0 or > 3)
            return new ControllerSlotSummary(slotIndex, false, false, "无效接口", ControllerBrandKind.Unknown, "未连接");

        if (virtualUserIndex == slotIndex)
            return new ControllerSlotSummary(slotIndex, true, true, "虚拟输出", ControllerBrandKind.Xbox, "虚拟 1P 手柄 (系统占用)");

        bool ok;
        XInputCapabilities caps = default;
        try
        {
            ok = XInputGetCapabilities(slotIndex, 0, out caps) == 0;
        }
        catch
        {
            ok = false;
        }

        if (!ok)
            return new ControllerSlotSummary(slotIndex, false, false, "未连接", ControllerBrandKind.Unknown, "未插手柄");

        string subType = caps.SubType switch
        {
            1 => "手柄",
            2 => "方向盘",
            3 => "街机摇杆",
            4 => "飞行摇杆",
            _ => "控制器"
        };

        var nonVirtual = physicalDevices.Where(d => !d.IsVirtualViGEm).ToList();
        // Match by physical order among active non-virtual slots
        var activeNonVirtualSlots = GetConnectedXInputSlots().Where(s => s != virtualUserIndex).ToList();
        int rank = activeNonVirtualSlots.IndexOf(slotIndex);

        if (rank >= 0 && rank < nonVirtual.Count)
        {
            var matched = nonVirtual[rank];
            string shortName = SimplifyProductName(matched.DisplayName, matched.Brand);
            return new ControllerSlotSummary(slotIndex, true, false, subType, matched.Brand, shortName);
        }

        return new ControllerSlotSummary(slotIndex, true, false, subType, ControllerBrandKind.GenericXInput, $"XInput {subType}");
    }

    public static ControllerBrandKind ClassifyController(ushort vendorId, ushort productId, string? deviceName)
    {
        string name = deviceName ?? string.Empty;

        // Check known third-party names even when they emulate Xbox 360 VID_045E&PID_028E (e.g. Flydigi VADER3)
        if (name.Contains("Flydigi", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Betop", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("GameSir", StringComparison.OrdinalIgnoreCase))
            return ControllerBrandKind.GenericXInput;

        if (vendorId == 0x054C) return ControllerBrandKind.PlayStation;
        if (vendorId == 0x057E) return ControllerBrandKind.Nintendo;
        if (vendorId == 0x2DC8) return ControllerBrandKind.EightBitDo;
        if (vendorId == 0x046D) return ControllerBrandKind.Logitech;
        if (vendorId is 0x045E or 0x0E6F or 0x20D6 or 0x0F0D or 0x24C6) return ControllerBrandKind.Xbox;

        if (name.Contains("Xbox", StringComparison.OrdinalIgnoreCase))
            return ControllerBrandKind.Xbox;

        if (name.Contains("DualSense", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("DualShock", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("Wireless Controller", StringComparison.OrdinalIgnoreCase))
            return ControllerBrandKind.PlayStation;

        if (name.Contains("Pro Controller", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Joy-Con", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Nintendo", StringComparison.OrdinalIgnoreCase))
            return ControllerBrandKind.Nintendo;

        if (name.Contains("8BitDo", StringComparison.OrdinalIgnoreCase))
            return ControllerBrandKind.EightBitDo;

        if (name.Contains("Logitech", StringComparison.OrdinalIgnoreCase))
            return ControllerBrandKind.Logitech;

        if (vendorId != 0)
            return ControllerBrandKind.GenericXInput;

        return ControllerBrandKind.Unknown;
    }

    private static string SimplifyProductName(string rawName, ControllerBrandKind brand)
    {
        if (string.IsNullOrWhiteSpace(rawName))
            return FormatBrandName(brand);

        string cleaned = rawName.Replace("Controller (", "").TrimEnd(')').Trim();
        return cleaned.Length > 22 ? cleaned[..22] : cleaned;
    }

    public static string FormatBrandName(ControllerBrandKind brand) => brand switch
    {
        ControllerBrandKind.Xbox => "Xbox / 授权手柄",
        ControllerBrandKind.PlayStation => "PlayStation 手柄",
        ControllerBrandKind.Nintendo => "Switch 手柄",
        ControllerBrandKind.EightBitDo => "八位堂手柄",
        ControllerBrandKind.Logitech => "罗技手柄",
        ControllerBrandKind.GenericXInput => "通用兼容手柄",
        _ => "标准手柄"
    };

    public static ControllerLabelStyle ResolveLabelStyle(ControllerLabelStyle preference, ControllerBrandKind detectedBrand)
    {
        if (preference != ControllerLabelStyle.Auto)
            return preference;

        return detectedBrand switch
        {
            ControllerBrandKind.PlayStation => ControllerLabelStyle.PlayStation,
            ControllerBrandKind.Nintendo => ControllerLabelStyle.Nintendo,
            _ => ControllerLabelStyle.Xbox
        };
    }

    private static string ReadDeviceName(IntPtr hDevice)
    {
        uint chars = 0;
        GetRawInputDeviceInfoW(hDevice, RidiDeviceName, IntPtr.Zero, ref chars);
        if (chars == 0) return string.Empty;

        IntPtr buf = Marshal.AllocHGlobal((int)(chars * 2));
        try
        {
            if (GetRawInputDeviceInfoW(hDevice, RidiDeviceName, buf, ref chars) == uint.MaxValue)
                return string.Empty;
            return Marshal.PtrToStringUni(buf) ?? string.Empty;
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    private static (string Product, string Manufacturer) ReadHidStrings(string devicePath)
    {
        if (string.IsNullOrWhiteSpace(devicePath)) return (string.Empty, string.Empty);
        try
        {
            using var handle = CreateFileW(devicePath, 0, FileShareRead | FileShareWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
            if (handle.IsInvalid) return (string.Empty, string.Empty);

            byte[] prodBuf = new byte[256];
            byte[] mfgBuf = new byte[256];
            string prod = HidD_GetProductString(handle, prodBuf, (uint)prodBuf.Length)
                ? Encoding.Unicode.GetString(prodBuf).TrimEnd('\0').Trim()
                : string.Empty;
            string mfg = HidD_GetManufacturerString(handle, mfgBuf, (uint)mfgBuf.Length)
                ? Encoding.Unicode.GetString(mfgBuf).TrimEnd('\0').Trim()
                : string.Empty;

            return (prod, mfg);
        }
        catch
        {
            return (string.Empty, string.Empty);
        }
    }
}
