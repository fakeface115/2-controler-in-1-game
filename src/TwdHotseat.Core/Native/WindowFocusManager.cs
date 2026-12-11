using System.Diagnostics;
using System.Runtime.InteropServices;

namespace TwdHotseat.Core.Native;

public sealed class WindowFocusManager
{
    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    private IntPtr _savedGameHwnd;

    public IntPtr FindGameWindow(string processHint)
    {
        if (string.IsNullOrWhiteSpace(processHint))
            return IntPtr.Zero;

        try
        {
            foreach (var proc in Process.GetProcesses())
            {
                if (proc.MainWindowHandle == IntPtr.Zero) continue;
                if (proc.ProcessName.Contains(processHint, StringComparison.OrdinalIgnoreCase) ||
                    proc.MainWindowTitle.Contains("Walking Dead", StringComparison.OrdinalIgnoreCase))
                {
                    return proc.MainWindowHandle;
                }
            }
        }
        catch
        {
            // Ignore transient process enumeration errors
        }

        return IntPtr.Zero;
    }

    public void CaptureForegroundBeforeVote(IReadOnlySet<IntPtr> ownWindows, string processHint)
    {
        var fg = GetForegroundWindow();
        if (fg != IntPtr.Zero && !ownWindows.Contains(fg))
        {
            _savedGameHwnd = fg;
            return;
        }

        var found = FindGameWindow(processHint);
        if (found != IntPtr.Zero)
        {
            _savedGameHwnd = found;
        }
    }

    public void FocusWindow(IntPtr targetHwnd)
    {
        if (targetHwnd == IntPtr.Zero || !IsWindow(targetHwnd))
            return;

        var fg = GetForegroundWindow();
        if (fg == targetHwnd)
            return;

        uint currentThread = GetCurrentThreadId();
        uint fgThread = fg != IntPtr.Zero ? GetWindowThreadProcessId(fg, out _) : 0;

        bool attached = false;
        try
        {
            if (fgThread != 0 && fgThread != currentThread)
            {
                attached = AttachThreadInput(currentThread, fgThread, true);
            }

            SetForegroundWindow(targetHwnd);
        }
        finally
        {
            if (attached)
            {
                AttachThreadInput(currentThread, fgThread, false);
            }
        }
    }

    public void RestoreSavedGameWindow()
    {
        if (_savedGameHwnd != IntPtr.Zero && IsWindow(_savedGameHwnd))
        {
            FocusWindow(_savedGameHwnd);
        }
    }

    public static bool IsVirtualKeyDown(int vKey) => (GetAsyncKeyState(vKey) & 0x8000) != 0;
}
