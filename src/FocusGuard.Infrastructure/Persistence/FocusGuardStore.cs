using FocusGuard.Core.Models;
using FocusGuard.Core.Services;
using FocusGuard.Infrastructure.Windows;
using Microsoft.EntityFrameworkCore;

namespace FocusGuard.Infrastructure.Persistence;

public sealed class FocusGuardStore
{
    private readonly FocusGuardDbContext _db;

    public FocusGuardStore(FocusGuardDbContext db)
    {
        _db = db;
    }

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_db.Database.GetDbConnection().DataSource)!);
        await _db.Database.EnsureCreatedAsync();
        await EnsureColumnsAsync();
        await CompleteExpiredSessionsAsync();
    }

    private async Task EnsureColumnsAsync()
    {
        await _db.Database.OpenConnectionAsync();
        try
        {
            await EnsureColumnAsync("Applications", "Source", "INTEGER NOT NULL DEFAULT 0");
            await EnsureColumnAsync("FocusSessions", "UntilRestart", "INTEGER NOT NULL DEFAULT 0");
            await EnsureColumnAsync("FocusSessions", "BootTicks", "INTEGER NOT NULL DEFAULT 0");
            await EnsureColumnAsync("FocusSessions", "BreakMode", "INTEGER NOT NULL DEFAULT 0");
            await EnsureColumnAsync("FocusSessions", "WorkMinutes", "INTEGER NOT NULL DEFAULT 0");
            await EnsureColumnAsync("FocusSessions", "BreakMinutes", "INTEGER NOT NULL DEFAULT 0");
            await EnsureColumnAsync("FocusSessions", "AllowanceMinutes", "INTEGER NOT NULL DEFAULT 0");
        }
        finally
        {
            await _db.Database.CloseConnectionAsync();
        }
    }

    private async Task EnsureColumnAsync(string table, string column, string definition)
    {
        var connection = _db.Database.GetDbConnection();
        await using (var check = connection.CreateCommand())
        {
            check.CommandText = $"PRAGMA table_info('{table}')";
            await using var reader = await check.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                if (reader.GetString(1).Equals(column, StringComparison.OrdinalIgnoreCase)) return;
            }
        }

        await using var alter = connection.CreateCommand();
        alter.CommandText = $"ALTER TABLE {table} ADD COLUMN {column} {definition}";
        await alter.ExecuteNonQueryAsync();
    }

    public Task<List<ApplicationEntry>> GetApplicationsAsync() =>
        _db.Applications.OrderBy(x => x.Name).ToListAsync();

    public Task<List<WebsiteRule>> GetWebsitesAsync() =>
        _db.Websites.OrderBy(x => x.Domain).ToListAsync();

    public Task<List<Profile>> GetProfilesAsync() =>
        _db.Profiles
            .Include(x => x.Applications).ThenInclude(x => x.ApplicationEntry)
            .Include(x => x.Websites).ThenInclude(x => x.WebsiteRule)
            .OrderBy(x => x.Name)
            .ToListAsync();

    /// <summary>Reads the live count; the tracked session would keep returning the value it was loaded with.</summary>
    public Task<int> GetBlockedApplicationCountAsync(int sessionId) =>
        _db.FocusSessions.Where(x => x.Id == sessionId).Select(x => x.BlockedApplicationAttempts).FirstOrDefaultAsync();

    public Task<FocusSession?> GetActiveSessionAsync() =>
        _db.FocusSessions
            .Include(x => x.Applications).ThenInclude(x => x.ApplicationEntry)
            .Include(x => x.Websites).ThenInclude(x => x.WebsiteRule)
            .FirstOrDefaultAsync(x => x.Status == FocusSessionStatus.Active);

    public async Task<ApplicationEntry> AddApplicationAsync(string name, string executablePath, ApplicationSource source = ApplicationSource.UserSelected)
    {
        var path = Path.GetFullPath(executablePath);
        var key = ApplicationDiscoveryService.NormalizeVersionedPath(path);
        var existing = (await _db.Applications.ToListAsync())
            .FirstOrDefault(x => ApplicationDiscoveryService.NormalizeVersionedPath(x.ExecutablePath).Equals(key, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            existing.Source = source;
            if (!existing.ExecutablePath.Equals(path, StringComparison.OrdinalIgnoreCase))
            {
                // Same app, updated into a new version folder.
                existing.ExecutablePath = path;
                existing.IconPath = path;
            }
            await _db.SaveChangesAsync();
            return existing;
        }

        var app = new ApplicationEntry { Name = name, ExecutablePath = path, IconPath = path, Source = source };
        _db.Applications.Add(app);
        await _db.SaveChangesAsync();
        return app;
    }

    public async Task RemoveApplicationAsync(int applicationId)
    {
        var application = await _db.Applications.FindAsync(applicationId);
        if (application is null)
        {
            return;
        }

        _db.RemoveRange(_db.Set<ProfileApplication>().Where(x => x.ApplicationEntryId == applicationId));
        _db.RemoveRange(_db.Set<SessionApplication>().Where(x => x.ApplicationEntryId == applicationId));
        _db.Applications.Remove(application);
        await _db.SaveChangesAsync();
    }

    public async Task<WebsiteRule> AddWebsiteAsync(string input, bool includeSubdomains)
    {
        var domain = DomainRuleMatcher.NormalizeDomain(input);
        var existing = await _db.Websites.FirstOrDefaultAsync(x => x.Domain == domain);
        if (existing is not null)
        {
            existing.IncludeSubdomains = includeSubdomains;
            await _db.SaveChangesAsync();
            return existing;
        }

        var website = new WebsiteRule { Domain = domain, IncludeSubdomains = includeSubdomains };
        _db.Websites.Add(website);
        await _db.SaveChangesAsync();
        return website;
    }

    public async Task RemoveWebsiteAsync(int websiteId)
    {
        var website = await _db.Websites.FindAsync(websiteId);
        if (website is null)
        {
            return;
        }

        _db.RemoveRange(_db.Set<ProfileWebsite>().Where(x => x.WebsiteRuleId == websiteId));
        _db.RemoveRange(_db.Set<SessionWebsite>().Where(x => x.WebsiteRuleId == websiteId));
        _db.Websites.Remove(website);
        await _db.SaveChangesAsync();
    }

    public async Task<Profile> CreateProfileAsync(string name, IEnumerable<int> applicationIds, IEnumerable<int> websiteIds)
    {
        var profile = new Profile { Name = name.Trim() };
        profile.Applications.AddRange(applicationIds.Distinct().Select(id => new ProfileApplication { ApplicationEntryId = id }));
        profile.Websites.AddRange(websiteIds.Distinct().Select(id => new ProfileWebsite { WebsiteRuleId = id }));
        _db.Profiles.Add(profile);
        await _db.SaveChangesAsync();
        return profile;
    }

    public async Task<Profile> UpdateProfileAsync(int profileId, string name, IEnumerable<int> applicationIds, IEnumerable<int> websiteIds)
    {
        var profile = await _db.Profiles
            .Include(x => x.Applications)
            .Include(x => x.Websites)
            .FirstAsync(x => x.Id == profileId);
        profile.Name = name.Trim();
        var desiredApplications = applicationIds.Distinct().ToHashSet();
        var removedApplications = profile.Applications.Where(x => !desiredApplications.Contains(x.ApplicationEntryId)).ToList();
        _db.RemoveRange(removedApplications);
        foreach (var application in removedApplications) profile.Applications.Remove(application);
        var existingApplicationIds = profile.Applications.Select(x => x.ApplicationEntryId).ToHashSet();
        profile.Applications.AddRange(desiredApplications.Except(existingApplicationIds)
            .Select(id => new ProfileApplication { ApplicationEntryId = id }));

        var desiredWebsites = websiteIds.Distinct().ToHashSet();
        var removedWebsites = profile.Websites.Where(x => !desiredWebsites.Contains(x.WebsiteRuleId)).ToList();
        _db.RemoveRange(removedWebsites);
        foreach (var website in removedWebsites) profile.Websites.Remove(website);
        var existingWebsiteIds = profile.Websites.Select(x => x.WebsiteRuleId).ToHashSet();
        profile.Websites.AddRange(desiredWebsites.Except(existingWebsiteIds)
            .Select(id => new ProfileWebsite { WebsiteRuleId = id }));
        await _db.SaveChangesAsync();
        return profile;
    }

    public Task<FocusSession> StartSessionAsync(int? profileId, string name, TimeSpan duration, IEnumerable<int> applicationIds, IEnumerable<int> websiteIds) =>
        StartSessionAsync(profileId, name, new SessionOptions(duration), applicationIds, websiteIds);

    public async Task DeleteProfileAsync(int profileId)
    {
        var profile = await _db.Profiles.Include(x => x.Applications).Include(x => x.Websites).FirstOrDefaultAsync(x => x.Id == profileId);
        if (profile is null) return;
        await _db.FocusSessions.Where(x => x.ProfileId == profileId).LoadAsync();
        foreach (var session in _db.FocusSessions.Local.Where(x => x.ProfileId == profileId)) session.ProfileId = null;
        _db.Profiles.Remove(profile);
        await _db.SaveChangesAsync();
    }

    public async Task<FocusSession> StartSessionAsync(int? profileId, string name, SessionOptions options, IEnumerable<int> applicationIds, IEnumerable<int> websiteIds)
    {
        await CompleteExpiredSessionsAsync();

        var active = await _db.FocusSessions.FirstOrDefaultAsync(x => x.Status == FocusSessionStatus.Active);
        if (active is not null)
        {
            active.Status = FocusSessionStatus.Cancelled;
        }

        var now = DateTimeOffset.Now;
        var session = new FocusSession
        {
            ProfileId = profileId,
            Name = name.Trim(),
            StartTime = now,
            EndTime = now.Add(options.UntilRestart ? SessionOptions.UntilRestartLimit : options.Duration),
            Status = FocusSessionStatus.Active,
            UntilRestart = options.UntilRestart,
            BootTicks = SystemBoot.CurrentBootTicks,
            BreakMode = options.BreakMode,
            WorkMinutes = options.BreakMode == BreakMode.Pomodoro ? Math.Clamp(options.WorkMinutes, 1, 240) : 0,
            BreakMinutes = options.BreakMode == BreakMode.Pomodoro ? Math.Clamp(options.BreakMinutes, 1, 120) : 0,
            AllowanceMinutes = options.BreakMode == BreakMode.Allowance ? Math.Clamp(options.AllowanceMinutes, 1, 240) : 0
        };

        session.Applications.AddRange(applicationIds.Distinct().Select(id => new SessionApplication { ApplicationEntryId = id }));
        session.Websites.AddRange(websiteIds.Distinct().Select(id => new SessionWebsite { WebsiteRuleId = id }));
        _db.FocusSessions.Add(session);
        await _db.SaveChangesAsync();
        return session;
    }

    public Task RecordBlockedApplicationsAsync(int sessionId, int count) =>
        _db.FocusSessions
            .Where(x => x.Id == sessionId && x.Status == FocusSessionStatus.Active)
            .ExecuteUpdateAsync(x => x.SetProperty(y => y.BlockedApplicationAttempts, y => y.BlockedApplicationAttempts + count));

    public async Task EndActiveSessionAsync(FocusSessionStatus status = FocusSessionStatus.Cancelled)
    {
        var active = await _db.FocusSessions.FirstOrDefaultAsync(x => x.Status == FocusSessionStatus.Active);
        if (active is null)
        {
            return;
        }

        active.Status = status;
        await _db.SaveChangesAsync();
    }

    public async Task CompleteExpiredSessionsAsync()
    {
        var now = DateTimeOffset.Now;
        var activeSessions = await _db.FocusSessions
            .Where(x => x.Status == FocusSessionStatus.Active)
            .ToListAsync();
        var expired = activeSessions
            .Where(x => x.EndTime <= now || (x.UntilRestart && !SystemBoot.IsSameBoot(x.BootTicks)))
            .ToList();

        foreach (var session in expired)
        {
            session.Status = FocusSessionStatus.Completed;
        }

        if (expired.Count > 0)
        {
            await _db.SaveChangesAsync();
        }
    }
}
