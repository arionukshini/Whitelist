using FocusGuard.Core.Models;
using FocusGuard.Core.Services;
using FocusGuard.Infrastructure.Persistence;
using FocusGuard.Infrastructure.Windows;
using Microsoft.Extensions.DependencyInjection;
using System.Diagnostics;

namespace FocusGuard.Enforcement;

public enum BlockingStyle
{
    Close = 0,
    Minimize = 1
}

public sealed class ProcessEnforcementService : IDisposable
{
    private static readonly TimeSpan ScanInterval = TimeSpan.FromSeconds(1);

    /// <summary>How long a blocked app gets to close itself (and offer to save) before it is ended.</summary>
    private static readonly TimeSpan CloseGracePeriod = TimeSpan.FromSeconds(8);

    private static readonly HashSet<string> ProtectedProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Idle", "Registry", "smss", "csrss", "wininit", "winlogon", "services", "lsass",
        "svchost", "fontdrvhost", "dwm", "explorer", "spoolsv", "sihost", "taskhostw", "RuntimeBroker",
        "SearchIndexer", "SecurityHealthService", "MsMpEng", "FocusGuard.UI", "WhitelistLockIn", "dotnet", "devenv",
        "MSBuild", "VBCSCompiler"
    };

    private static readonly string[] ProtectedFolders = new[]
    {
        Environment.GetFolderPath(Environment.SpecialFolder.Windows),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps"),
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)
    };

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly Timer _timer;
    private readonly int _sessionId;
    private readonly Dictionary<int, DateTimeOffset> _closing = [];
    private volatile FocusSession? _active;
    private HashSet<string> _allowedPaths = new(StringComparer.OrdinalIgnoreCase);
    private int _scanning;

    public ProcessEnforcementService(IServiceScopeFactory scopeFactory)
    {
        _scopeFactory = scopeFactory;
        using (var current = Process.GetCurrentProcess()) _sessionId = current.SessionId;
        _timer = new Timer(_ => Scan(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    public bool IsRunning => _active is not null;

    /// <summary>Whether apps outside the whitelist are closed or only minimized.</summary>
    public BlockingStyle Style { get; set; } = BlockingStyle.Close;

    /// <summary>Raised on a worker thread with the app name each time a non-whitelisted app is closed or minimized.</summary>
    public event Action<string>? ApplicationBlocked;

    public async Task StartAsync()
    {
        using var scope = _scopeFactory.CreateScope();
        var active = await scope.ServiceProvider.GetRequiredService<FocusGuardStore>().GetActiveSessionAsync();
        if (active is null)
        {
            Stop();
            return;
        }

        // The session can't change while it runs, so later scans don't need the database.
        _allowedPaths = active.Applications
            .Select(x => NormalizePath(x.ApplicationEntry.ExecutablePath))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        _active = active;
        _timer.Change(TimeSpan.Zero, ScanInterval);
    }

    public void Stop()
    {
        _active = null;
        _timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    private void Scan()
    {
        if (Interlocked.Exchange(ref _scanning, 1) == 1) return;
        try
        {
            var active = _active;
            if (active is null) return;
            var now = DateTimeOffset.Now;
            if (active.EndTime <= now)
            {
                Stop();
                return;
            }
            if (!FocusSchedule.IsBlocking(active, now))
            {
                _closing.Clear();
                return;
            }

            var blocked = new List<string>();
            var stillOpen = new HashSet<int>();
            foreach (var app in WindowScanner.GetOpenWindows().GroupBy(window => window.ProcessId))
            {
                var name = RestrictIfNeeded(app.Key, app.ToList(), now, stillOpen);
                if (name is not null) blocked.Add(name);
            }
            foreach (var gone in _closing.Keys.Where(id => !stillOpen.Contains(id)).ToList()) _closing.Remove(gone);
            if (blocked.Count == 0) return;

            using (var scope = _scopeFactory.CreateScope())
            {
                scope.ServiceProvider.GetRequiredService<FocusGuardStore>()
                    .RecordBlockedApplicationsAsync(active.Id, blocked.Count).GetAwaiter().GetResult();
            }
            foreach (var name in blocked.Distinct(StringComparer.OrdinalIgnoreCase)) ApplicationBlocked?.Invoke(name);
        }
        catch
        {
            // Enforcement is best effort; a transient database or process error must not stop future scans.
        }
        finally
        {
            Volatile.Write(ref _scanning, 0);
        }
    }

    /// <returns>The app's name the first time it is blocked, or null when nothing new happened.</returns>
    private string? RestrictIfNeeded(int processId, IReadOnlyList<OpenWindow> windows, DateTimeOffset now, HashSet<int> stillOpen)
    {
        try
        {
            if (processId == Environment.ProcessId) return null;
            using var process = Process.GetProcessById(processId);
            if (process.SessionId != _sessionId || ProtectedProcessNames.Contains(process.ProcessName)) return null;

            var path = process.MainModule?.FileName;
            if (string.IsNullOrWhiteSpace(path) || ProtectedFolders.Any(folder => IsWithin(path, folder))) return null;
            if (_allowedPaths.Contains(NormalizePath(path)) || !ApplicationDiscoveryService.IsUserFacingApplication(process.ProcessName, path)) return null;

            if (Style == BlockingStyle.Minimize)
            {
                var open = windows.Where(window => !window.IsMinimized).ToList();
                if (open.Count == 0) return null;
                foreach (var window in open) WindowScanner.Minimize(window.Handle);
                return ApplicationDiscoveryService.GetFriendlyName(path);
            }

            stillOpen.Add(processId);
            if (_closing.TryGetValue(processId, out var askedAt))
            {
                // Only this process: apps it launched may be whitelisted themselves.
                if (now - askedAt >= CloseGracePeriod) process.Kill();
                return null;
            }

            _closing[processId] = now;
            foreach (var window in windows) WindowScanner.RequestClose(window.Handle);
            return ApplicationDiscoveryService.GetFriendlyName(path);
        }
        catch
        {
            // Process access can fail for elevated or protected processes. Leave those alone.
            return null;
        }
    }

    private static string NormalizePath(string path) =>
        ApplicationDiscoveryService.NormalizeVersionedPath(Path.GetFullPath(path));

    private static bool IsWithin(string path, string root) =>
        !string.IsNullOrWhiteSpace(root) &&
        path.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    public void Dispose()
    {
        Stop();
        _timer.Dispose();
    }
}
