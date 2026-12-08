using FocusGuard.Enforcement;
using Microsoft.Win32;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FocusGuard.UI;

internal static class NativeMessagingRegistration
{
    public const string HostName = "com.whitelistlockin.host";

    private static readonly string[] BrowserKeys =
    [
        @"Software\Google\Chrome\NativeMessagingHosts\",
        @"Software\Microsoft\Edge\NativeMessagingHosts\",
        @"Software\BraveSoftware\Brave-Browser\NativeMessagingHosts\",
        @"Software\Chromium\NativeMessagingHosts\"
    ];

    private static string HostPath => Path.Combine(AppContext.BaseDirectory, "NativeHost", "WhitelistLockIn.NativeHost.exe");
    private static string ManifestPath => Path.Combine(AppContext.BaseDirectory, "NativeMessagingHost.json");

    /// <summary>True when this build ships the native host (installed or published builds).</summary>
    public static bool IsHostAvailable => File.Exists(HostPath);

    /// <summary>True when Chrome or Edge points at this installation's host manifest.</summary>
    public static bool IsRegistered
    {
        get
        {
            if (!IsHostAvailable || !File.Exists(ManifestPath)) return false;
            try
            {
                foreach (var keyPath in BrowserKeys.Take(2))
                {
                    using var key = Registry.CurrentUser.OpenSubKey(keyPath + HostName);
                    if (string.Equals(key?.GetValue(string.Empty) as string, ManifestPath, StringComparison.OrdinalIgnoreCase)) return true;
                }
            }
            catch (System.Security.SecurityException) { }
            return false;
        }
    }

    public static bool RegisterIfHostIsInstalled()
    {
        if (!IsHostAvailable) return false;
        Register();
        return true;
    }

    public static void RegisterInstalledHost()
    {
        if (!IsHostAvailable) throw new FileNotFoundException("The browser bridge host is missing.", HostPath);
        Register();
    }

    private static void Register()
    {
        var manifest = new HostManifest(
            HostName,
            "Whitelist Lock In browser session bridge",
            Path.GetFullPath(HostPath),
            "stdio",
            [$"chrome-extension://{WebsiteAllowlistServer.ExtensionId}/"]);
        File.WriteAllText(ManifestPath, JsonSerializer.Serialize(manifest));

        foreach (var keyPath in BrowserKeys)
        {
            using var key = Registry.CurrentUser.CreateSubKey(keyPath + HostName, writable: true)
                ?? throw new IOException($"Could not register the browser bridge at {keyPath}.");
            key.SetValue(string.Empty, ManifestPath, RegistryValueKind.String);
        }
    }

    private sealed record HostManifest(
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("description")] string Description,
        [property: JsonPropertyName("path")] string Path,
        [property: JsonPropertyName("type")] string Type,
        [property: JsonPropertyName("allowed_origins")] IReadOnlyList<string> AllowedOrigins);
}
