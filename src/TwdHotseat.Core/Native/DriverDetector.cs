using Microsoft.Win32;

namespace TwdHotseat.Core.Native;

public sealed record DriverStatusReport(
    bool ViGEmBusInstalled,
    bool HidHideInstalled,
    string? HidHideCliPath)
{
    public bool AllReady => ViGEmBusInstalled && HidHideInstalled;
}

public static class DriverDetector
{
    private static readonly string[] HidHideCliCandidates =
    [
        @"C:\Program Files\Nefarius Software Solutions\HidHide\x64\HidHideCLI.exe",
        @"C:\Program Files\Nefarius Software Solutions\HidHide\HidHideCLI.exe"
    ];

    public static DriverStatusReport Detect()
    {
        bool vigem = ServiceExists("ViGEmBus")
                     || Directory.Exists(@"C:\Program Files\Nefarius Software Solutions\ViGEm Bus Driver");

        bool hidHide = ServiceExists("HidHide")
                       || Directory.Exists(@"C:\Program Files\Nefarius Software Solutions\HidHide");

        string? cliPath = HidHideCliCandidates.FirstOrDefault(File.Exists);

        return new DriverStatusReport(vigem, hidHide, cliPath);
    }

    private static bool ServiceExists(string serviceName)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{serviceName}");
            return key is not null;
        }
        catch
        {
            return false;
        }
    }
}
