using FocusGuard.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FocusGuard.Tests;

public sealed class FocusGuardStoreTests
{
    [Fact]
    public async Task AddApplicationAsync_DeduplicatesWindowsPathsWithoutCaseSensitivity()
    {
        var databasePath = CreateDatabasePath();
        try
        {
            await using (var context = CreateContext(databasePath))
            {
                var store = new FocusGuardStore(context);
                await store.InitializeAsync();

                var first = await store.AddApplicationAsync("Editor", @"C:\Program Files\Editor\Editor.exe");
                var duplicate = await store.AddApplicationAsync("Editor Copy", @"c:\program files\editor\editor.exe");

                Assert.Equal(first.Id, duplicate.Id);
                Assert.Single(await store.GetApplicationsAsync());
            }
        }
        finally
        {
            DeleteDatabase(databasePath);
        }
    }

    [Fact]
    public async Task ActiveSession_IsRestoredAfterReopeningTheDatabase()
    {
        var databasePath = CreateDatabasePath();
        try
        {
            int applicationId;
            await using (var context = CreateContext(databasePath))
            {
                var store = new FocusGuardStore(context);
                await store.InitializeAsync();
                var app = await store.AddApplicationAsync("Editor", @"C:\Program Files\Editor\Editor.exe");
                applicationId = app.Id;
                await store.StartSessionAsync(null, "Focus mode", TimeSpan.FromMinutes(20), [applicationId], []);
            }

            await using (var reopenedContext = CreateContext(databasePath))
            {
                var reopenedStore = new FocusGuardStore(reopenedContext);
                await reopenedStore.InitializeAsync();
                var session = await reopenedStore.GetActiveSessionAsync();

                Assert.NotNull(session);
                Assert.True(session.EndTime > DateTimeOffset.Now);
                Assert.Equal(applicationId, Assert.Single(session.Applications).ApplicationEntryId);
            }
        }
        finally
        {
            DeleteDatabase(databasePath);
        }
    }

    [Fact]
    public async Task SavedProfile_RestoresAndUpdatesItsAppAndWebsiteSelection()
    {
        var databasePath = CreateDatabasePath();
        try
        {
            await using (var context = CreateContext(databasePath))
            {
                var store = new FocusGuardStore(context);
                await store.InitializeAsync();
                var app = await store.AddApplicationAsync("Editor", @"C:\Program Files\Editor\Editor.exe");
                var website = await store.AddWebsiteAsync("github.com", includeSubdomains: true);
                var profile = await store.CreateProfileAsync("Writing", [app.Id], [website.Id]);

                var loaded = Assert.Single(await store.GetProfilesAsync());
                Assert.Equal(profile.Id, loaded.Id);
                Assert.Equal(app.Id, Assert.Single(loaded.Applications).ApplicationEntryId);
                Assert.Equal(website.Id, Assert.Single(loaded.Websites).WebsiteRuleId);

                await store.UpdateProfileAsync(profile.Id, "Reading", [], [website.Id]);
                loaded = Assert.Single(await store.GetProfilesAsync());
                Assert.Equal("Reading", loaded.Name);
                Assert.Empty(loaded.Applications);
                Assert.Equal(website.Id, Assert.Single(loaded.Websites).WebsiteRuleId);

                await store.UpdateProfileAsync(profile.Id, "Writing", [app.Id], [website.Id]);
                loaded = Assert.Single(await store.GetProfilesAsync());
                Assert.Equal(app.Id, Assert.Single(loaded.Applications).ApplicationEntryId);
            }
        }
        finally
        {
            DeleteDatabase(databasePath);
        }
    }

    [Fact]
    public async Task InitializeAsync_AddsTheAppSourceColumnToAnExistingDatabase()
    {
        var databasePath = CreateDatabasePath();
        try
        {
            await using (var oldContext = CreateContext(databasePath))
            {
                var oldStore = new FocusGuardStore(oldContext);
                await oldStore.InitializeAsync();
                await oldStore.AddApplicationAsync("Editor", @"C:\Program Files\Editor\Editor.exe");
                await oldContext.Database.ExecuteSqlRawAsync("ALTER TABLE Applications DROP COLUMN Source");
            }

            await using (var migratedContext = CreateContext(databasePath))
            {
                var migratedStore = new FocusGuardStore(migratedContext);
                await migratedStore.InitializeAsync();
                var application = Assert.Single(await migratedStore.GetApplicationsAsync());
                Assert.Equal(FocusGuard.Core.Models.ApplicationSource.Legacy, application.Source);
            }
        }
        finally
        {
            DeleteDatabase(databasePath);
        }
    }

    [Fact]
    public async Task UntilRestartSession_EndsWhenTheBootChanges()
    {
        var databasePath = CreateDatabasePath();
        try
        {
            await using var context = CreateContext(databasePath);
            var store = new FocusGuardStore(context);
            await store.InitializeAsync();
            var app = await store.AddApplicationAsync("Editor", @"C:\Program Files\Editor\Editor.exe");
            var session = await store.StartSessionAsync(null, "Focus mode",
                new FocusGuard.Core.Services.SessionOptions(TimeSpan.Zero, UntilRestart: true), [app.Id], []);

            await store.CompleteExpiredSessionsAsync();
            Assert.NotNull(await store.GetActiveSessionAsync());

            session.BootTicks -= TimeSpan.FromHours(3).Ticks;
            await context.SaveChangesAsync();
            await store.CompleteExpiredSessionsAsync();
            Assert.Null(await store.GetActiveSessionAsync());
        }
        finally
        {
            DeleteDatabase(databasePath);
        }
    }

    [Fact]
    public async Task InitializeAsync_AddsBreakColumnsToAnOlderSessionTable()
    {
        var databasePath = CreateDatabasePath();
        try
        {
            await using (var oldContext = CreateContext(databasePath))
            {
                await new FocusGuardStore(oldContext).InitializeAsync();
                foreach (var column in new[] { "UntilRestart", "BootTicks", "BreakMode", "WorkMinutes", "BreakMinutes", "AllowanceMinutes" })
                    await oldContext.Database.ExecuteSqlRawAsync($"ALTER TABLE FocusSessions DROP COLUMN {column}");
            }

            await using var migratedContext = CreateContext(databasePath);
            var store = new FocusGuardStore(migratedContext);
            await store.InitializeAsync();
            var app = await store.AddApplicationAsync("Editor", @"C:\Program Files\Editor\Editor.exe");
            await store.StartSessionAsync(null, "Focus mode",
                new FocusGuard.Core.Services.SessionOptions(TimeSpan.FromMinutes(30), BreakMode: FocusGuard.Core.Models.BreakMode.Pomodoro), [app.Id], []);
            var active = await store.GetActiveSessionAsync();
            Assert.Equal(FocusGuard.Core.Models.BreakMode.Pomodoro, active!.BreakMode);
            Assert.Equal(25, active.WorkMinutes);
        }
        finally
        {
            DeleteDatabase(databasePath);
        }
    }

    [Fact]
    public async Task BlockedCount_IsReadLiveFromAnotherContext()
    {
        var databasePath = CreateDatabasePath();
        try
        {
            await using var uiContext = CreateContext(databasePath);
            var ui = new FocusGuardStore(uiContext);
            await ui.InitializeAsync();
            var app = await ui.AddApplicationAsync("Editor", @"C:\Apps\Editor.exe");
            var session = await ui.StartSessionAsync(null, "Focus", TimeSpan.FromMinutes(5), [app.Id], []);

            await using (var scanContext = CreateContext(databasePath))
                await new FocusGuardStore(scanContext).RecordBlockedApplicationsAsync(session.Id, 3);

            Assert.Equal(3, await ui.GetBlockedApplicationCountAsync(session.Id));
        }
        finally { DeleteDatabase(databasePath); }
    }

    [Fact]
    public async Task AddApplicationAsync_UpdatesTheSavedPathWhenAnAppUpdatesItself()
    {
        var databasePath = CreateDatabasePath();
        try
        {
            await using var context = CreateContext(databasePath);
            var store = new FocusGuardStore(context);
            await store.InitializeAsync();
            var before = await store.AddApplicationAsync("Chat", @"C:\Apps\Chat\app-1.0.0\Chat.exe");
            var after = await store.AddApplicationAsync("Chat", @"C:\Apps\Chat\app-1.1.0\Chat.exe");
            Assert.Equal(before.Id, after.Id);
            Assert.Equal(@"C:\Apps\Chat\app-1.1.0\Chat.exe", Assert.Single(await store.GetApplicationsAsync()).ExecutablePath);
        }
        finally { DeleteDatabase(databasePath); }
    }

    [Fact]
    public async Task DeleteProfileAsync_KeepsSessionsThatUsedIt()
    {
        var databasePath = CreateDatabasePath();
        try
        {
            await using var context = CreateContext(databasePath);
            var store = new FocusGuardStore(context);
            await store.InitializeAsync();
            var app = await store.AddApplicationAsync("Editor", @"C:\Apps\Editor.exe");
            var profile = await store.CreateProfileAsync("Work", [app.Id], []);
            await store.StartSessionAsync(profile.Id, "Work", TimeSpan.FromMinutes(5), [app.Id], []);
            await store.DeleteProfileAsync(profile.Id);
            Assert.Empty(await store.GetProfilesAsync());
            Assert.NotNull(await store.GetActiveSessionAsync());
        }
        finally { DeleteDatabase(databasePath); }
    }

    private static FocusGuardDbContext CreateContext(string path) => new(
        new DbContextOptionsBuilder<FocusGuardDbContext>()
            .UseSqlite($"Data Source={path};Pooling=False")
            .Options);

    private static string CreateDatabasePath()
    {
        var directory = Path.Combine(Path.GetTempPath(), "WhitelistLockInTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return Path.Combine(directory, "test.db");
    }

    private static void DeleteDatabase(string path)
    {
        var directory = Path.GetDirectoryName(path);
        if (directory is not null && Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
    }
}
