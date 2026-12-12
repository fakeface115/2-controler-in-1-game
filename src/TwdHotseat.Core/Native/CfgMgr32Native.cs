using System.Runtime.InteropServices;
using System.Text;

namespace TwdHotseat.Core.Native;

/// <summary>
/// Win32 Configuration Manager (cfgmgr32.dll) P/Invoke declarations and DEVPROPKEY definitions
/// for zero-subprocess PnP device tree enumeration, ancestor traversal, and device stack restart.
/// </summary>
public static class CfgMgr32Native
{
    public const uint CR_SUCCESS = 0x00000000;
    public const uint CR_NO_SUCH_DEVNODE = 0x0000000D;
    public const uint CR_BUFFER_SMALL = 0x0000001A;
    public const uint CR_NEED_RESTART = 0x00000022;
    public const uint CR_NOT_DISABLEABLE = 0x00000028;
    public const uint CR_ACCESS_DENIED = 0x00000033;

    public const uint CM_LOCATE_DEVNODE_NORMAL = 0x00000000;
    public const uint CM_GETIDLIST_FILTER_NONE = 0x00000000;
    public const uint CM_GETIDLIST_FILTER_PRESENT = 0x00000100;
    public const uint CM_GETIDLIST_FILTER_CLASS = 0x00000200;

    public const uint CM_DISABLE_POLITE = 0x00000000;
    public const uint CM_DISABLE_UI_NOT_OK = 0x00000004;

    public static readonly Guid XnaCompositeClassGuid = new("D61CA365-5AF4-4486-998B-9DB4734C6CA3");
    public static readonly Guid HidClassGuid = new("745A17A0-74D3-11D0-B6FE-00A0C90F57DA");

    [StructLayout(LayoutKind.Sequential)]
    public struct DEVPROPKEY
    {
        public Guid fmtid;
        public uint pid;

        public DEVPROPKEY(Guid fmtid, uint pid)
        {
            this.fmtid = fmtid;
            this.pid = pid;
        }
    }

    public static readonly DEVPROPKEY DEVPKEY_Device_DeviceDesc =
        new(new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 2);

    public static readonly DEVPROPKEY DEVPKEY_Device_HardwareIds =
        new(new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 3);

    public static readonly DEVPROPKEY DEVPKEY_Device_CompatibleIds =
        new(new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 4);

    public static readonly DEVPROPKEY DEVPKEY_Device_Class =
        new(new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 9);

    public static readonly DEVPROPKEY DEVPKEY_Device_ClassGuid =
        new(new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 10);

    public static readonly DEVPROPKEY DEVPKEY_Device_FriendlyName =
        new(new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 14);

    public static readonly DEVPROPKEY DEVPKEY_Device_ContainerId =
        new(new Guid("8C7ED206-3F8A-4827-B3AB-AE9E1FAEFC6C"), 2);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    public static extern uint CM_Get_Device_ID_List_SizeW(
        out uint pulLen,
        string? pszFilter,
        uint ulFlags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    public static extern uint CM_Get_Device_ID_ListW(
        string? pszFilter,
        char[] Buffer,
        uint BufferLen,
        uint ulFlags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    public static extern uint CM_Locate_DevNodeW(
        out uint pdnDevInst,
        string pDeviceID,
        uint ulFlags);

    [DllImport("cfgmgr32.dll")]
    public static extern uint CM_Get_Parent(
        out uint pdnDevInst,
        uint dnDevInst,
        uint ulFlags);

    [DllImport("cfgmgr32.dll")]
    public static extern uint CM_Get_Child(
        out uint pdnDevInst,
        uint dnDevInst,
        uint ulFlags);

    [DllImport("cfgmgr32.dll")]
    public static extern uint CM_Get_Sibling(
        out uint pdnDevInst,
        uint dnDevInst,
        uint ulFlags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    public static extern uint CM_Get_Device_IDW(
        uint dnDevInst,
        char[] Buffer,
        int BufferLen,
        uint ulFlags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    public static extern uint CM_Get_DevNode_PropertyW(
        uint dnDevInst,
        ref DEVPROPKEY PropertyKey,
        out uint PropertyType,
        byte[]? PropertyBuffer,
        ref uint PropertyBufferSize,
        uint ulFlags);

    [DllImport("cfgmgr32.dll")]
    public static extern uint CM_Disable_DevNode(
        uint dnDevInst,
        uint ulFlags);

    [DllImport("cfgmgr32.dll")]
    public static extern uint CM_Enable_DevNode(
        uint dnDevInst,
        uint ulFlags);

    /// <summary>
    /// Enumerates present PnP device instance IDs for a given setup class GUID (or all if null).
    /// </summary>
    public static List<string> GetPresentDeviceIdsByClass(Guid? classGuid)
    {
        string? filter = classGuid.HasValue ? $"{{{classGuid.Value:D}}}" : null;
        uint flags = CM_GETIDLIST_FILTER_PRESENT | (classGuid.HasValue ? CM_GETIDLIST_FILTER_CLASS : CM_GETIDLIST_FILTER_NONE);

        // A hotplug can grow the list between the size query and the actual read.
        for (int attempt = 0; attempt < 3; attempt++)
        {
            uint cr = CM_Get_Device_ID_List_SizeW(out uint len, filter, flags);
            if (cr != CR_SUCCESS)
                throw new InvalidOperationException($"读取设备列表大小失败: {FormatConfigRet(cr)}");
            if (len <= 1) return [];

            var buffer = new char[len];
            cr = CM_Get_Device_ID_ListW(filter, buffer, len, flags);
            if (cr == CR_SUCCESS) return SplitMultiSz(buffer);
            if (cr != CR_BUFFER_SMALL)
                throw new InvalidOperationException($"读取设备列表失败: {FormatConfigRet(cr)}");
        }
        throw new InvalidOperationException("设备列表正在变化，请稍后重试。");
    }

    public static string? GetDeviceId(uint devInst)
    {
        var buf = new char[512];
        if (CM_Get_Device_IDW(devInst, buf, buf.Length, 0) != CR_SUCCESS)
            return null;

        int nul = Array.IndexOf(buf, '\0');
        return nul >= 0 ? new string(buf, 0, nul) : new string(buf);
    }

    public static string? GetStringProperty(uint devInst, DEVPROPKEY key)
    {
        uint size = 0;
        uint cr = CM_Get_DevNode_PropertyW(devInst, ref key, out _, null, ref size, 0);
        if (cr != CR_BUFFER_SMALL || size < 2)
            return null;

        var buf = new byte[size];
        cr = CM_Get_DevNode_PropertyW(devInst, ref key, out _, buf, ref size, 0);
        if (cr != CR_SUCCESS)
            return null;

        return Encoding.Unicode.GetString(buf).TrimEnd('\0');
    }

    public static List<string> GetStringListProperty(uint devInst, DEVPROPKEY key)
    {
        uint size = 0;
        uint cr = CM_Get_DevNode_PropertyW(devInst, ref key, out _, null, ref size, 0);
        if (cr != CR_BUFFER_SMALL || size < 2)
            return [];

        var buf = new byte[size];
        cr = CM_Get_DevNode_PropertyW(devInst, ref key, out _, buf, ref size, 0);
        if (cr != CR_SUCCESS)
            return [];

        var chars = Encoding.Unicode.GetChars(buf);
        return SplitMultiSz(chars);
    }

    public static Guid? GetGuidProperty(uint devInst, DEVPROPKEY key)
    {
        uint size = 16;
        var buf = new byte[16];
        uint cr = CM_Get_DevNode_PropertyW(devInst, ref key, out _, buf, ref size, 0);
        if (cr != CR_SUCCESS || size != 16)
            return null;

        return new Guid(buf);
    }

    public static List<uint> GetAllChildrenRecursive(uint parentDevInst)
    {
        var results = new List<uint>();
        if (CM_Get_Child(out uint child, parentDevInst, 0) != CR_SUCCESS || child == 0)
            return results;

        uint current = child;
        while (current != 0)
        {
            results.Add(current);
            results.AddRange(GetAllChildrenRecursive(current));
            if (CM_Get_Sibling(out uint next, current, 0) != CR_SUCCESS)
                break;
            current = next;
        }
        return results;
    }

    public static string FormatConfigRet(uint cr) => cr switch
    {
        CR_SUCCESS => "CR_SUCCESS (0x00)",
        CR_NO_SUCH_DEVNODE => "CR_NO_SUCH_DEVNODE (0x0D)",
        CR_NEED_RESTART => "CR_NEED_RESTART (0x22 - 需要重启系统生效)",
        CR_NOT_DISABLEABLE => "CR_NOT_DISABLEABLE (0x28 - 设备不支持禁用)",
        CR_ACCESS_DENIED => "CR_ACCESS_DENIED (0x33 - 需要管理员权限)",
        _ => $"CONFIGRET(0x{cr:X2})"
    };

    private static List<string> SplitMultiSz(char[] buffer)
    {
        var list = new List<string>();
        int start = 0;
        for (int i = 0; i < buffer.Length; i++)
        {
            if (buffer[i] == '\0')
            {
                if (i > start)
                    list.Add(new string(buffer, start, i - start));
                else
                    break; // Double null terminator
                start = i + 1;
            }
        }
        return list;
    }
}
