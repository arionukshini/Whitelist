using FocusGuard.Infrastructure.Persistence;
using System.IO;
using System.Text.Json;

namespace FocusGuard.UI;

/// <summary>Per-user settings saved in preferences.json beside the database.</summary>
public sealed class AppPreferences
{
    private static readonly string PreferencesPath = Path.Combine(DatabasePaths.ApplicationDataDirectory, "preferences.json");
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public string Theme { get; set; } = "System";
    public bool PreventEarlyEnd { get; set; }
    public string BlockingStyle { get; set; } = "Close";
    public bool NotifyBlocked { get; set; } = true;
    public bool NotifySessionEnd { get; set; } = true;
    public bool NotifyBreaks { get; set; } = true;
    public bool ExtensionSetupDismissed { get; set; }

    public static AppPreferences Load()
    {
        try
        {
            if (!File.Exists(PreferencesPath)) return new AppPreferences();
            var loaded = JsonSerializer.Deserialize<AppPreferences>(File.ReadAllText(PreferencesPath)) ?? new AppPreferences();
            if (loaded.Theme is not ("System" or "Light" or "Dark")) loaded.Theme = "System";
            if (loaded.BlockingStyle is not ("Close" or "Minimize")) loaded.BlockingStyle = "Close";
            return loaded;
        }
        catch
        {
            return new AppPreferences();
        }
    }

    public async Task SaveAsync()
    {
        await Gate.WaitAsync();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PreferencesPath)!);
            await File.WriteAllTextAsync(PreferencesPath, JsonSerializer.Serialize(this, JsonOptions));
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        finally { Gate.Release(); }
    }
}
