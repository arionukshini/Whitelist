using Microsoft.Win32;
using System.Diagnostics;
using System.IO;

namespace FocusGuard.UI;

/// <summary>A Chromium browser installed on this PC that can load the unpacked extension.</summary>
public sealed record BrowserTarget(string Name, string ExecutablePath, string ExtensionsPage);

/// <summary>
/// Guides the one-time extension install. Consumer Chromium browsers do not allow a desktop app to
/// silently install an unpacked extension, so this opens the right page and folder and copies the path.
/// </summary>
public static class BrowserSetup
{
    private static readonly (string Name, string Exe, string Page)[] Known =
    [
        ("Chrome", "chrome.exe", "chrome://extensions/"),
        ("Edge", "msedge.exe", "edge://extensions/"),
        ("Brave", "brave.exe", "brave://extensions/"),
        ("Vivaldi", "vivaldi.exe", "vivaldi://extensions/")
    ];

    public static string ExtensionFolder => Path.Combine(AppContext.BaseDirectory, "BrowserExtension");

    public static IReadOnlyList<BrowserTarget> DetectBrowsers()
    {
        var found = new List<BrowserTarget>();
        foreach (var (name, exe, page) in Known)
        {
            var path = FindExecutable(exe);
            if (path is not null) found.Add(new BrowserTarget(name, path, page));
        }
        return found;
    }

    /// <summary>Opens the extension folder, copies its path and opens the browser's extensions page.</summary>
    public static void Open(BrowserTarget browser)
    {
        System.Windows.Clipboard.SetText(ExtensionFolder);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{ExtensionFolder}\"") { UseShellExecute = true });
        Process.Start(new ProcessStartInfo(browser.ExecutablePath, browser.ExtensionsPage) { UseShellExecute = false });
    }

    private static string? FindExecutable(string exe)
    {
        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            try
            {
                using var key = hive.OpenSubKey($@"Software\Microsoft\Windows\CurrentVersion\App Paths\{exe}");
                if (key?.GetValue(string.Empty) is string path && File.Exists(path.Trim('"'))) return path.Trim('"');
            }
            catch (System.Security.SecurityException) { }
            catch (UnauthorizedAccessException) { }
        }
        return null;
    }
}
