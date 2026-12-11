using TwdHotseat.Core.Native;
using TwdHotseat.Core.Services;
using Xunit;

namespace TwdHotseat.Tests;

public class HidHideServiceTests
{
    [Fact]
    public void ParseGamingDevicesJson_TruncatedChineseWindowsOutput_RecoversBothPhysicalControllers()
    {
        // Simulates real HidHideCLI --dev-gaming output on Chinese Windows where non-ASCII
        // "XINPUT 兼容的 HID 设备" truncates mid-stream right at "description" : "XINPUT
        const string truncatedJson = """
[
  {
    "friendlyName" : "Controller (Flydigi VADER3)",
    "devices" : [
      {
        "present" : true,
        "gamingDevice" : true,
        "symbolicLink" : "\\\\?\\hid#vid_045e&pid_028e&ig_00#7&3693a0c&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}",
        "vendor" : "",
        "product" : "Controller (Flydigi VADER3)",
        "serialNumber" : "",
        "usage" : "Gamepad",
        "description" : "HID-compliant game controller",
        "deviceInstancePath" : "HID\\VID_045E&PID_028E&IG_00\\7&3693a0c&0&0000",
        "baseContainerDeviceInstancePath" : "USB\\VID_045E&PID_028E\\FLYDIGI_VADER3",
        "baseContainerClassGuid" : "{D61CA365-5AF4-4486-998B-9DB4734C6CA3}",
        "baseContainerDeviceCount" : 1
      },
      {
        "present" : false,
        "gamingDevice" : false,
        "symbolicLink" : "\\\\?\\hid#vid_045e&pid_028e&ig_03#3&1c9c56e4&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}",
        "usage" : "absent"
      }
    ]
  },
  {
    "friendlyName" : "Controller (Xbox 360 For Windows)",
    "devices" : [
      {
        "present" : true,
        "gamingDevice" : true,
        "symbolicLink" : "\\\\?\\hid#vid_045e&pid_028e&ig_00#9&1234abcd&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}",
        "product" : "ViGEm Virtual Xbox 360 Controller",
        "deviceInstancePath" : "HID\\VID_045E&PID_028E&IG_00\\9&1234ABCD&0&0000",
        "baseContainerDeviceInstancePath" : "SWD\\VIGEM\\{00000000-0000-0000-0000-000000000000}"
      }
    ]
  },
  {
    "friendlyName" : "Controller (Xbox One For Windows)",
    "devices" : [
      {
        "present" : true,
        "gamingDevice" : true,
        "symbolicLink" : "\\\\?\\hid#vid_045e&pid_02ff&ig_00#8&49d9237&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}",
        "vendor" : "",
        "product" : "Controller (Xbox One For Windows)",
        "serialNumber" : "",
        "usage" : "Gamepad",
        "description" : "XINPUT
""";

        var parsed = HidHideService.ParseGamingDevicesJson(truncatedJson);

        var physical = parsed
            .Where(d => d.IsPresent && d.IsGamingDevice && !d.IsViGEmVirtual)
            .Select(d => d.DeviceInstancePath)
            .ToList();

        Assert.Equal(2, physical.Count);
        Assert.Contains(physical, p => p.Equals(@"HID\VID_045E&PID_028E&IG_00\7&3693a0c&0&0000", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(physical, p => p.Equals(@"HID\VID_045E&PID_02FF&IG_00\8&49d9237&0&0000", StringComparison.OrdinalIgnoreCase));

        // Ensure ViGEm virtual entry is properly flagged so it is never hidden
        Assert.Contains(parsed, d => d.IsViGEmVirtual && d.DeviceInstancePath.Contains("1234ABCD", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void IsVirtualAncestorId_DetectsViGEmAndRootSystem_AllowsPhysicalUsbParents()
    {
        Assert.True(ControllerDetector.IsVirtualAncestorId(@"ROOT\SYSTEM\0001"));
        Assert.True(ControllerDetector.IsVirtualAncestorId(@"SWD\VIGEM\{00000000-0000-0000-0000-000000000000}"));
        Assert.True(ControllerDetector.IsVirtualAncestorId(@"USB\Nefarius_Virtual\01"));

        Assert.False(ControllerDetector.IsVirtualAncestorId(@"USB\VID_045E&PID_028E\Flydigi_VADER3"));
        Assert.False(ControllerDetector.IsVirtualAncestorId(@"USB\ROOT_HUB30\4&123456&0&0"));
    }

    [Fact]
    public void PnPGamepadScanner_ExcludesViGEmAndRootSystemChains_AllowsPhysicalUsbChains()
    {
        Assert.True(PnPGamepadScanner.IsVirtualBusAncestorChain(
        [
            @"HID\VID_045E&PID_028E&IG_01\3&966d8b0&0&0000",
            @"USB\VID_045E&PID_028E&IG_01\2&dee0f28&0&01",
            @"USB\VID_045E&PID_028E\01",
            @"ROOT\SYSTEM\0001"
        ]));

        Assert.True(PnPGamepadScanner.IsVirtualBusAncestorChain(
        [
            @"HID\VID_045E&PID_028E\123",
            @"SWD\VIGEM\{00000000-0000-0000-0000-000000000000}"
        ]));

        Assert.False(PnPGamepadScanner.IsVirtualBusAncestorChain(
        [
            @"HID\VID_045E&PID_028E&IG_05\7&2597ae1f&0&0000",
            @"USB\VID_045E&PID_028E&IG_05\6&17d470fd&0&05",
            @"USB\VID_045E&PID_028E\Flydigi_VADER3",
            @"USB\ROOT_HUB30\4&123456&0&0"
        ]));
    }

    [Fact]
    public void CfgMgr32Constants_MatchOfficialWindowsSdk()
    {
        // Ensures CM_Get_DevNode_PropertyW two-step buffer probing works so PnPGamepadScanner
        // never misses XboxComposite / xinputhid HardwareIds.
        Assert.Equal(0x0000001Au, CfgMgr32Native.CR_BUFFER_SMALL);
        Assert.Equal(0x00000022u, CfgMgr32Native.CR_NEED_RESTART);
    }
}
