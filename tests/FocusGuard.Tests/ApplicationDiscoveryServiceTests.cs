using FocusGuard.Infrastructure.Windows;

namespace FocusGuard.Tests;

public sealed class ApplicationDiscoveryServiceTests
{
    [Theory]
    [InlineData("Discord", "C:\\Users\\Arion\\AppData\\Local\\Discord\\Discord.exe")]
    [InlineData("Obsidian", "C:\\Users\\Arion\\AppData\\Local\\Obsidian\\Obsidian.exe")]
    [InlineData("chrome", "C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe")]
    public void IsUserFacingApplication_AllowsNormalDesktopApps(string processName, string path)
    {
        Assert.True(ApplicationDiscoveryService.IsUserFacingApplication(processName, path));
    }

    [Theory]
    [InlineData("NVIDIA Share", "C:\\Program Files\\NVIDIA Corporation\\NVIDIA Share\\NVIDIA Share.exe")]
    [InlineData("AMDRSServ", "C:\\Program Files\\AMD\\CNext\\CNext\\AMDRSServ.exe")]
    [InlineData("igfxEM", "C:\\Windows\\System32\\igfxEM.exe")]
    [InlineData("explorer", "C:\\Windows\\explorer.exe")]
    public void IsUserFacingApplication_RejectsSystemAndHardwareUtilities(string processName, string path)
    {
        Assert.False(ApplicationDiscoveryService.IsUserFacingApplication(processName, path));
    }

    [Fact]
    public void IsUserFacingApplication_RejectsProcessesWithoutAVisibleWindowTitle()
    {
        Assert.False(ApplicationDiscoveryService.IsUserFacingApplication(
            "GameInputRedistService",
            @"C:\Program Files\Microsoft GameInput\x64\GameInputRedistService.exe",
            string.Empty));
    }

    [Fact]
    public void IsLegacyBackgroundHelper_RecognizesOldPickerEntries()
    {
        Assert.True(ApplicationDiscoveryService.IsLegacyBackgroundHelper(new FocusGuard.Core.Models.ApplicationEntry
        {
            Name = "Microsoft Build Engine",
            ExecutablePath = @"C:\Program Files\Microsoft Visual Studio\MSBuild.exe"
        }));
    }
}

public sealed class VersionedPathTests
{
    [Fact]
    public void NormalizeVersionedPath_TreatsUpdatedAppFoldersAsTheSameApp()
    {
        var before = FocusGuard.Infrastructure.Windows.ApplicationDiscoveryService.NormalizeVersionedPath(@"C:\Users\me\AppData\Local\Discord\app-1.0.9248\Discord.exe");
        var after = FocusGuard.Infrastructure.Windows.ApplicationDiscoveryService.NormalizeVersionedPath(@"C:\Users\me\AppData\Local\Discord\app-1.0.9301\Discord.exe");
        var beta = FocusGuard.Infrastructure.Windows.ApplicationDiscoveryService.NormalizeVersionedPath(@"C:\Users\me\AppData\Local\GitHubDesktop\app-3.6.8-beta4\GitHubDesktop.exe");
        Assert.Equal(before, after);
        Assert.Equal(@"C:\Users\me\AppData\Local\GitHubDesktop\app-*\GitHubDesktop.exe", beta);
        Assert.Equal(@"C:\Program Files\Editor\editor.exe", FocusGuard.Infrastructure.Windows.ApplicationDiscoveryService.NormalizeVersionedPath(@"C:\Program Files\Editor\editor.exe"));
    }

    [Fact]
    public void ResolveCurrentPath_FindsTheNewestInstalledVersion()
    {
        var root = Path.Combine(Path.GetTempPath(), "WhitelistLockInTests", Guid.NewGuid().ToString("N"));
        try
        {
            var current = Path.Combine(root, "app-2.0.0", "Chat.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(current)!);
            File.WriteAllText(current, "");
            var resolved = FocusGuard.Infrastructure.Windows.ApplicationDiscoveryService.ResolveCurrentPath(Path.Combine(root, "app-1.0.0", "Chat.exe"));
            Assert.Equal(current, resolved);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
}
