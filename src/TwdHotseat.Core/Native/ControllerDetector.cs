using System.Runtime.InteropServices;
using Microsoft.Win32;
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
    string SubTypeText,
    ControllerBrandKind InferredBrand,
    string InferredLabel);

/// <summary>
/// Detects connected physical HID controllers (Vendor/Product ID + friendly name)
/// and XInput slot capabilities without hardcoding controller brands.
/// </summary>
public static class ControllerDetector
{
    private const uint RimTypeHid = 2;
    private const uint RidiDeviceName = 0x20000007;
    private const uint RidiDeviceInfo = 0x2000000b;
    private const ushort UsagePageGenericDesktop = 0x01;
    private const ushort UsageJoystick = 0x04;
    private const ushort UsageGamepad = 0x05;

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
            bool isViGEm = vid == 0x045E && pid == 0x028E &&
                           devPath.Contains("IG_", StringComparison.OrdinalIgnoreCase);

            string friendly = LookupFriendlyDeviceName(devPath);
            var brand = ClassifyController(vid, pid, friendly);
            string display = !string.IsNullOrWhiteSpace(friendly) ? friendly : FormatBrandName(brand);

            results.Add(new DetectedPhysicalController(devPath, vid, pid, display, brand, isViGEm));
        }

        return results;
    }

    public static ControllerSlotSummary InspectXInputSlot(int slotIndex, IReadOnlyList<DetectedPhysicalController> hidDevices)
    {
        if (slotIndex is < 0 or > 3)
            return new ControllerSlotSummary(slotIndex, false, "无效接口", ControllerBrandKind.Unknown, "未连接");

        bool ok = false;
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
            return new ControllerSlotSummary(slotIndex, false, "未连接", ControllerBrandKind.Unknown, "未插手柄");

        string subType = caps.SubType switch
        {
            1 => "标准手柄",
            2 => "方向盘",
            3 => "街机摇杆",
            4 => "飞行摇杆",
            5 => "跳舞毯",
            6 => "吉他",
            8 => "鼓",
            19 => "街机格斗板",
            _ => "兼容控制器"
        };

        var physicalPads = hidDevices.Where(d => !d.IsVirtualViGEm).ToList();
        if (slotIndex < physicalPads.Count)
        {
            var matched = physicalPads[slotIndex];
            return new ControllerSlotSummary(
                slotIndex,
                true,
                subType,
                matched.Brand,
                $"{FormatBrandName(matched.Brand)} · {subType}");
        }

        return new ControllerSlotSummary(
            slotIndex,
            true,
            subType,
            ControllerBrandKind.GenericXInput,
            $"XInput {subType}");
    }

    public static ControllerBrandKind ClassifyController(ushort vendorId, ushort productId, string? deviceName)
    {
        // Prefer hardware Vendor ID first so names like "Xbox Wireless Controller" never misclassify.
        if (vendorId == 0x054C) return ControllerBrandKind.PlayStation;
        if (vendorId == 0x057E) return ControllerBrandKind.Nintendo;
        if (vendorId == 0x2DC8) return ControllerBrandKind.EightBitDo;
        if (vendorId == 0x046D) return ControllerBrandKind.Logitech;
        if (vendorId is 0x045E or 0x0E6F or 0x20D6 or 0x0F0D or 0x24C6) return ControllerBrandKind.Xbox;

        string name = deviceName ?? string.Empty;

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

    private static string LookupFriendlyDeviceName(string devicePath)
    {
        if (string.IsNullOrWhiteSpace(devicePath)) return string.Empty;
        try
        {
            // DevicePath format: \\?\HID#VID_045E&PID_0B12#...#{guid}
            string cleaned = devicePath.TrimStart('\\', '?').TrimStart('#');
            int hashIdx = cleaned.LastIndexOf("#{", StringComparison.Ordinal);
            if (hashIdx > 0) cleaned = cleaned[..hashIdx];
            string[] parts = cleaned.Split('#', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 3) return string.Empty;

            string regPath = $@"SYSTEM\CurrentControlSet\Enum\{parts[0]}\{parts[1]}\{parts[2]}";
            using var key = Registry.LocalMachine.OpenSubKey(regPath);
            if (key is null) return string.Empty;

            string? raw = key.GetValue("FriendlyName") as string ?? key.GetValue("DeviceDesc") as string;
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            int semi = raw.LastIndexOf(';');
            return semi >= 0 ? raw[(semi + 1)..].Trim() : raw.Trim();
        }
        catch
        {
            return string.Empty;
        }
    }
}
