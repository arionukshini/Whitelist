using FocusGuard.Core.Models;
using System.Diagnostics;

namespace FocusGuard.Infrastructure.Windows;

public sealed class ApplicationDiscoveryService
{
    private static readonly HashSet<string> LegacyBackgroundHelperNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "APSDaemon", "AacAmbientLighting", "CTMsgHostChrome", "GameInputRedistService", "MSBuild",
        "Microsoft.ServiceHub.Controller", "asus_framework", "msedgewebview2", "git", "iCloudDrive",
        "iCloudServices", "node", "node_repl", "VBCSCompiler"
    };

    private static readonly HashSet<string> ExcludedProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "ApplicationFrameHost", "SearchHost", "SearchApp", "ShellExperienceHost", "StartMenuExperienceHost",
        "TextInputHost", "Widgets", "WidgetService", "SystemSettings", "Taskmgr", "LockApp",
        "explorer", "dwm", "sihost", "RuntimeBroker", "FocusGuard.UI", "WhitelistLockIn", "devenv", "dotnet"
    };

    /// <summary>Finds apps that have an open window right now.</summary>
    public IReadOnlyList<ApplicationEntry> DiscoverRunningApplications() =>
        WindowScanner.GetOpenWindows()
            .Select(window => window.ProcessId)
            .Distinct()
            .Select(TryCreateEntry)
            .OfType<ApplicationEntry>()
            .DistinctBy(entry => NormalizeVersionedPath(entry.ExecutablePath), StringComparer.OrdinalIgnoreCase)
            .OrderBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

    public static bool IsListable(ApplicationEntry entry) =>
        IsUserFacingApplication(entry.Name, entry.ExecutablePath)
        && (entry.Source != ApplicationSource.Legacy || !IsLegacyBackgroundHelper(entry));

    public static bool IsUserFacingApplication(string processName, string executablePath, string? windowTitle = null)
    {
        if (string.IsNullOrWhiteSpace(processName) || string.IsNullOrWhiteSpace(executablePath))
        {
            return false;
        }

        if (windowTitle is not null && string.IsNullOrWhiteSpace(windowTitle))
        {
            return false;
        }

        var executableName = Path.GetFileNameWithoutExtension(executablePath);
        if (ExcludedProcessNames.Contains(processName) || ExcludedProcessNames.Contains(executableName) || IsWindowsComponent(executablePath))
        {
            return false;
        }

        var normalizedName = executableName.ToLowerInvariant();
        return !normalizedName.Contains("nvidia")
            && !normalizedName.StartsWith("nv", StringComparison.Ordinal)
            && !normalizedName.StartsWith("amd", StringComparison.Ordinal)
            && !normalizedName.Contains("radeon")
            && !normalizedName.StartsWith("igfx", StringComparison.Ordinal)
            && !normalizedName.StartsWith("igcc", StringComparison.Ordinal)
            && !normalizedName.StartsWith("intc", StringComparison.Ordinal)
            && !normalizedName.StartsWith("intelgraphics", StringComparison.Ordinal)
            && !normalizedName.StartsWith("intelaudio", StringComparison.Ordinal)
            && !HasPathSegment(executablePath, "NVIDIA")
            && !HasPathSegment(executablePath, "AMD")
            && !HasPathSegment(executablePath, "Intel");
    }

    public static bool IsLegacyBackgroundHelper(ApplicationEntry entry) =>
        LegacyBackgroundHelperNames.Contains(entry.Name)
        || LegacyBackgroundHelperNames.Contains(Path.GetFileNameWithoutExtension(entry.ExecutablePath));

    private static readonly HashSet<string> GenericDescriptions = new(StringComparer.OrdinalIgnoreCase)
    {
        "Electron", "Chromium", "CefSharp.BrowserSubprocess", "Java(TM) Platform SE binary", "Application"
    };

    public static string GetFriendlyName(string executablePath)
    {
        var fileName = Path.GetFileNameWithoutExtension(executablePath);
        try
        {
            var info = FileVersionInfo.GetVersionInfo(executablePath);
            var description = info.FileDescription?.Trim();
            if (!string.IsNullOrWhiteSpace(description) && !GenericDescriptions.Contains(description)) return description;
            var product = info.ProductName?.Trim();
            if (!string.IsNullOrWhiteSpace(product) && !GenericDescriptions.Contains(product)) return product;
        }
        catch (FileNotFoundException) { }
        return fileName;
    }

    private static readonly System.Text.RegularExpressions.Regex VersionedFolder =
        new(@"\\app-\d+(\.\d+)*[^\\]*\\", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>
    /// Self-updating apps (Discord, GitHub Desktop, Slack…) live in app-1.2.3 folders that change on every update.
    /// This maps those paths to one stable key so a whitelisted app stays whitelisted after it updates.
    /// </summary>
    public static string NormalizeVersionedPath(string path) => VersionedFolder.Replace(path, @"\app-*\");

    /// <summary>Finds the current install for a saved path whose versioned folder no longer exists.</summary>
    public static string ResolveCurrentPath(string path)
    {
        if (File.Exists(path)) return path;
        var match = VersionedFolder.Match(path);
        if (!match.Success) return path;
        try
        {
            var root = path[..match.Index];
            var rest = path[(match.Index + match.Length)..];
            if (!Directory.Exists(root)) return path;
            return Directory.GetDirectories(root, "app-*")
                .Select(directory => Path.Combine(directory, rest))
                .Where(File.Exists)
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault() ?? path;
        }
        catch (IOException) { return path; }
        catch (UnauthorizedAccessException) { return path; }
    }

    /// <summary>Returns a better display name for entries saved with a generic or bare file name.</summary>
    public static string GetDisplayName(ApplicationEntry entry)
    {
        var fileName = Path.GetFileNameWithoutExtension(entry.ExecutablePath);
        var weak = string.IsNullOrWhiteSpace(entry.Name) || GenericDescriptions.Contains(entry.Name) || entry.Name.Equals(fileName, StringComparison.OrdinalIgnoreCase);
        var current = ResolveCurrentPath(entry.ExecutablePath);
        return weak && File.Exists(current) ? GetFriendlyName(current) : entry.Name;
    }

    private static ApplicationEntry? TryCreateEntry(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            var path = process.MainModule?.FileName;
            if (string.IsNullOrWhiteSpace(path) || !IsUserFacingApplication(process.ProcessName, path)) return null;
            return new ApplicationEntry { Name = GetFriendlyName(path), ExecutablePath = path, IconPath = path };
        }
        catch
        {
            return null;
        }
    }

    private static bool IsWindowsComponent(string path)
    {
        var windowsDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var windowsAppsDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "WindowsApps");

        return path.StartsWith(windowsDirectory, StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(windowsAppsDirectory, StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasPathSegment(string path, string segment) =>
        path.Contains($"\\{segment}\\", StringComparison.OrdinalIgnoreCase)
        || path.StartsWith($"{segment}\\", StringComparison.OrdinalIgnoreCase);
}
