using FocusGuard.Core.Models;

namespace FocusGuard.Core.Services;

/// <summary>The session shape sent to the browser extension by the native host and the loopback bridge.</summary>
public sealed record BrowserSessionPayload(
    bool Active,
    string? Name,
    DateTimeOffset? StartTime,
    DateTimeOffset? EndTime,
    bool UntilRestart,
    bool Blocking,
    DateTimeOffset? NextChange,
    string? BreakMode,
    int WorkMinutes,
    int BreakMinutes,
    int AllowanceMinutes,
    IReadOnlyList<BrowserWebsitePayload> Websites)
{
    public static readonly BrowserSessionPayload Inactive = new(false, null, null, null, false, false, null, null, 0, 0, 0, []);

    public static BrowserSessionPayload From(FocusSession? session, DateTimeOffset now) => session is null
        ? Inactive
        : new BrowserSessionPayload(
            true,
            session.Name,
            session.StartTime,
            session.EndTime,
            session.UntilRestart,
            FocusSchedule.IsBlocking(session, now),
            FocusSchedule.NextChange(session, now),
            session.BreakMode.ToString().ToLowerInvariant(),
            session.WorkMinutes,
            session.BreakMinutes,
            session.AllowanceMinutes,
            session.Websites
                .Select(x => new BrowserWebsitePayload(x.WebsiteRule.Domain, x.WebsiteRule.IncludeSubdomains))
                .ToArray());
}

public sealed record BrowserWebsitePayload(string Domain, bool IncludeSubdomains);
