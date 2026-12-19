using System.Runtime.InteropServices;
using System.Text;

namespace FocusGuard.Infrastructure.Windows;

public sealed record OpenWindow(IntPtr Handle, int ProcessId, string Title, bool IsMinimized);

/// <summary>Lists the app windows a user can see, in one pass over the desktop.</summary>
public static class WindowScanner
{
    private const int GwOwner = 4;
    private const int GwlExStyle = -20;
    private const int WsExToolWindow = 0x80;
    private const int DwmwaCloaked = 14;
    private const int SwMinimize = 6;
    private const uint WmClose = 0x10;

    public static IReadOnlyList<OpenWindow> GetOpenWindows()
    {
        var windows = new List<OpenWindow>();
        EnumWindows((handle, _) =>
        {
            if (!IsWindowVisible(handle) || GetWindow(handle, GwOwner) != IntPtr.Zero) return true;
            if ((GetWindowLong(handle, GwlExStyle) & WsExToolWindow) != 0) return true;
            if (DwmGetWindowAttribute(handle, DwmwaCloaked, out var cloaked, sizeof(int)) == 0 && cloaked != 0) return true;
            var title = new StringBuilder(256);
            if (GetWindowText(handle, title, title.Capacity) == 0 || string.IsNullOrWhiteSpace(title.ToString())) return true;
            GetWindowThreadProcessId(handle, out var processId);
            windows.Add(new OpenWindow(handle, processId, title.ToString(), IsIconic(handle)));
            return true;
        }, IntPtr.Zero);
        return windows;
    }

    public static void Minimize(IntPtr handle) => ShowWindowAsync(handle, SwMinimize);

    /// <summary>Asks a window to close, the same as clicking its X, so the app can offer to save.</summary>
    public static void RequestClose(IntPtr handle) => PostMessage(handle, WmClose, IntPtr.Zero, IntPtr.Zero);

    private delegate bool EnumWindowsCallback(IntPtr handle, IntPtr parameter);

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsCallback callback, IntPtr parameter);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr handle);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr handle);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr handle, int command);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr handle, int index);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr handle, StringBuilder text, int length);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr handle, out int processId);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr handle, int command);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool PostMessage(IntPtr handle, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr handle, int attribute, out int value, int size);
}
