using FocusGuard.Core.Models;
using Microsoft.Win32;

namespace FocusGuard.UI;

/// <summary>Reopens the app after a restart while a timed session is still running, and only then.</summary>
internal static class SessionResume
{
    public const string BackgroundArgument = "--background";
    private const string KeyPath = @"Software\Microsoft\Windows\CurrentVersion\RunOnce";
    private const string ValueName = "WhitelistLockIn";

    public static void Update(FocusSession? active)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(KeyPath, writable: true);
            if (active is { UntilRestart: false }) key.SetValue(ValueName, $"\"{Environment.ProcessPath}\" {BackgroundArgument}");
            else key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException) { }
    }
}
