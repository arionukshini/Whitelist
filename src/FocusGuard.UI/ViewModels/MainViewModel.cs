using FocusGuard.Core.Models;
using FocusGuard.Core.Services;
using FocusGuard.Enforcement;
using FocusGuard.Infrastructure.Persistence;
using FocusGuard.Infrastructure.Windows;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows.Data;
using System.Windows.Threading;

namespace FocusGuard.UI.ViewModels;

public sealed class MainViewModel : ObservableObject
{
    private static readonly string[] Steps = ["Whitelist", "Websites", "Duration", "Start"];

    private readonly FocusGuardStore _store;
    private readonly ApplicationDiscoveryService _applicationDiscovery;
    private readonly ProcessEnforcementService _enforcement;
    private readonly WebsiteAllowlistServer _websiteServer;
    private readonly AppPreferences _preferences;
    private readonly DispatcherTimer _timer;
    private readonly Dictionary<string, DateTimeOffset> _recentBlockNotices = new(StringComparer.OrdinalIgnoreCase);
    private FocusSession? _activeSession;
    private Profile? _selectedProfile;
    private string _selectedSection = "Whitelist";
    private string _newWebsite = string.Empty;
    private string _applicationSearch = string.Empty;
    private string _profileName = string.Empty;
    private string _noticeText = string.Empty;
    private string _durationMode = "Timer";
    private int _durationMinutes = 60;
    private string _untilTimeText = DateTime.Now.AddHours(2).ToString("HH:00", CultureInfo.InvariantCulture);
    private string _breakMode = "None";
    private int _workMinutes = 25;
    private int _breakMinutes = 5;
    private int _allowanceMinutes = 10;
    private bool? _wasBlocking;
    private string _sectionBeforeSettings = "Whitelist";
    private DateTimeOffset _noticeSetAt;
    private bool _isExtensionConnected;
    private int _ticks;
    private int _blockedCount;

    public MainViewModel(FocusGuardStore store, ApplicationDiscoveryService applicationDiscovery, ProcessEnforcementService enforcement, WebsiteAllowlistServer websiteServer)
    {
        _store = store;
        _applicationDiscovery = applicationDiscovery;
        _enforcement = enforcement;
        _websiteServer = websiteServer;
        _preferences = App.Preferences;
        _enforcement.Style = _preferences.BlockingStyle == "Minimize" ? BlockingStyle.Minimize : BlockingStyle.Close;
        _enforcement.ApplicationBlocked += name => System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => OnApplicationBlocked(name));

        ApplicationView = CollectionViewSource.GetDefaultView(SelectedApplications);
        ApplicationView.Filter = value => value is SelectableItem<ApplicationEntry> app &&
            (string.IsNullOrWhiteSpace(_applicationSearch)
             || app.DisplayName.Contains(_applicationSearch, StringComparison.OrdinalIgnoreCase)
             || app.Detail.Contains(_applicationSearch, StringComparison.OrdinalIgnoreCase));

        DurationPresets = new[] { 15, 30, 45, 60, 90, 120, 180, 240, 480 }
            .Select(minutes => new DurationPreset(minutes, value => DurationMinutes = value))
            .ToList();
        UpdatePresetSelection();

        AddApplicationCommand = new RelayCommand(_ => AddApplicationAsync());
        AddRunningApplicationsCommand = new RelayCommand(_ => AddRunningApplicationsAsync());
        RemoveApplicationCommand = new RelayCommand(item => RemoveApplicationAsync(item as SelectableItem<ApplicationEntry>));
        ImportWhitelistCommand = new RelayCommand(_ => ImportWhitelistAsync());
        ExportWhitelistCommand = new RelayCommand(_ => ExportWhitelistAsync());
        AddWebsiteCommand = new RelayCommand(_ => AddWebsiteAsync());
        RemoveWebsiteCommand = new RelayCommand(item => RemoveWebsiteAsync(item as SelectableItem<WebsiteRule>));
        StartSessionCommand = new RelayCommand(_ => StartSessionAsync(), _ => _activeSession is null);
        EndSessionCommand = new RelayCommand(_ => EndSessionAsync(), _ => _activeSession is not null && !_preferences.PreventEarlyEnd);
        SaveConfigurationCommand = new RelayCommand(_ => SaveConfigurationAsync());
        NavigateCommand = new RelayCommand(parameter => { Navigate(parameter?.ToString()); return Task.CompletedTask; });
        NextCommand = new RelayCommand(_ => NextAsync());
        BackCommand = new RelayCommand(_ => { Navigate(BackTarget); return Task.CompletedTask; }, _ => BackTarget is not null);
        OpenBrowserSetupCommand = new RelayCommand(parameter => OpenBrowserSetup(parameter as BrowserTarget));
        OpenExtensionFolderCommand = new RelayCommand(_ => OpenExtensionFolder());
        DeleteConfigurationCommand = new RelayCommand(_ => DeleteConfigurationAsync());

        Tabs = Steps.Append("Session")
            .Select(key => new NavTab(key, key))
            .ToList();
        UpdateTabs();
        foreach (var browser in BrowserSetup.DetectBrowsers()) Browsers.Add(browser);

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += async (_, _) => await TickAsync();
    }

    public event Action<string, string>? NotificationRequested;

    public ObservableCollection<SelectableItem<ApplicationEntry>> SelectedApplications { get; } = [];
    public ICollectionView ApplicationView { get; }
    public ObservableCollection<SelectableItem<WebsiteRule>> SelectedWebsites { get; } = [];
    public ObservableCollection<Profile> Profiles { get; } = [];
    public ObservableCollection<BrowserTarget> Browsers { get; } = [];
    public IReadOnlyList<DurationPreset> DurationPresets { get; }
    public IReadOnlyList<NavTab> Tabs { get; }
    public IReadOnlyList<string> ThemeOptions { get; } = ["System", "Light", "Dark"];

    public RelayCommand AddApplicationCommand { get; }
    public RelayCommand AddRunningApplicationsCommand { get; }
    public RelayCommand RemoveApplicationCommand { get; }
    public RelayCommand ImportWhitelistCommand { get; }
    public RelayCommand ExportWhitelistCommand { get; }
    public RelayCommand AddWebsiteCommand { get; }
    public RelayCommand RemoveWebsiteCommand { get; }
    public RelayCommand StartSessionCommand { get; }
    public RelayCommand EndSessionCommand { get; }
    public RelayCommand NavigateCommand { get; }
    public RelayCommand NextCommand { get; }
    public RelayCommand BackCommand { get; }
    public RelayCommand OpenBrowserSetupCommand { get; }
    public RelayCommand OpenExtensionFolderCommand { get; }
    public RelayCommand DeleteConfigurationCommand { get; }
    public RelayCommand SaveConfigurationCommand { get; }

    // ── Navigation ──────────────────────────────────────────────────────────

    public string SelectedSection
    {
        get => _selectedSection;
        set
        {
            if (!SetProperty(ref _selectedSection, value)) return;
            OnPropertyChanged(nameof(NextLabel));
            OnPropertyChanged(nameof(HasBack));
            OnPropertyChanged(nameof(HasNext));
            BackCommand.RaiseCanExecuteChanged();
            UpdateTabs();
            if (value == "Start") RaiseSummary();
        }
    }

    private void UpdateTabs()
    {
        if (Tabs is null) return;
        foreach (var tab in Tabs)
        {
            tab.IsCurrent = tab.Key == _selectedSection;
            tab.IsVisible = IsSessionActive == (tab.Key == "Session");
        }
    }

    private void Navigate(string? section)
    {
        if (section is null) return;
        if (IsSessionActive && section is not ("Session" or "Settings")) section = "Session";
        if (!IsSessionActive && section == "Session") section = "Start";
        if (section == "Settings" && SelectedSection != "Settings") _sectionBeforeSettings = SelectedSection;
        SelectedSection = section;
    }

    private string? BackTarget => Array.IndexOf(Steps, SelectedSection) is > 0 and var index ? Steps[index - 1] : null;

    private string? NextTarget => SelectedSection == "Settings"
        ? IsSessionActive ? "Session" : _sectionBeforeSettings
        : Array.IndexOf(Steps, SelectedSection) is >= 0 and var index && index < Steps.Length - 1 ? Steps[index + 1] : null;

    public bool HasBack => BackTarget is not null;
    public bool HasNext => NextTarget is not null || SelectedSection == "Start";
    public string NextLabel => SelectedSection switch
    {
        "Start" => "Start session",
        "Settings" => "Done",
        _ => "Continue"
    };

    private async Task NextAsync()
    {
        if (SelectedSection == "Start")
        {
            await StartSessionAsync();
            return;
        }
        if (SelectedSection == "Whitelist" && !SelectedApplications.Any(x => x.IsSelected))
        {
            NoticeText = "Tick at least one app first.";
            return;
        }
        if (SelectedSection == "Duration" && DurationError is { } error)
        {
            NoticeText = error;
            return;
        }
        Navigate(NextTarget);
    }

    // ── Settings ────────────────────────────────────────────────────────────

    public string ThemePreference
    {
        get => _preferences.Theme;
        set
        {
            if (value is not ("System" or "Light" or "Dark") || value == _preferences.Theme) return;
            _preferences.Theme = value;
            OnPropertyChanged();
            App.ApplyTheme(value);
            _ = _preferences.SaveAsync();
        }
    }

    public bool PreventEarlyEnd
    {
        get => _preferences.PreventEarlyEnd;
        set
        {
            if (IsSessionActive || value == _preferences.PreventEarlyEnd) return;
            _preferences.PreventEarlyEnd = value;
            OnPropertyChanged();
            EndSessionCommand.RaiseCanExecuteChanged();
            OnPropertyChanged(nameof(CanEndEarly));
            _ = _preferences.SaveAsync();
        }
    }

    public string BlockingStyleSetting
    {
        get => _preferences.BlockingStyle;
        set
        {
            if (IsSessionActive || value is not ("Close" or "Minimize") || value == _preferences.BlockingStyle) return;
            _preferences.BlockingStyle = value;
            _enforcement.Style = value == "Minimize" ? BlockingStyle.Minimize : BlockingStyle.Close;
            OnPropertyChanged();
            _ = _preferences.SaveAsync();
        }
    }

    public bool ShowNotifications
    {
        get => _preferences.NotifyBlocked || _preferences.NotifySessionEnd || _preferences.NotifyBreaks;
        set => SetPreference(value, v => _preferences.NotifyBlocked = _preferences.NotifySessionEnd = _preferences.NotifyBreaks = v);
    }

    private void SetPreference(bool value, Action<bool> apply, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        apply(value);
        OnPropertyChanged(name);
        _ = _preferences.SaveAsync();
    }

    public bool CanChangeSessionLock => !IsSessionActive;
    public string VersionText => $"Version {typeof(MainViewModel).Assembly.GetName().Version?.ToString(3)}";

    // ── Whitelist ───────────────────────────────────────────────────────────

    public string ApplicationSearch
    {
        get => _applicationSearch;
        set { if (SetProperty(ref _applicationSearch, value)) ApplicationView.Refresh(); }
    }

    public int SelectedApplicationCount => SelectedApplications.Count(x => x.IsSelected);
    public string WhitelistCountText => $"{SelectedApplicationCount} of {SelectedApplications.Count} allowed";
    public bool HasNoApplications => SelectedApplications.Count == 0;

    public string ProfileName
    {
        get => _profileName;
        set => SetProperty(ref _profileName, value);
    }

    public Profile? SelectedProfile
    {
        get => _selectedProfile;
        set
        {
            if (!SetProperty(ref _selectedProfile, value)) return;
            ProfileName = value?.Name ?? string.Empty;
            OnPropertyChanged(nameof(HasSelectedProfile));
            if (value is not null) ApplyProfileSelection(value);
        }
    }

    public bool HasProfiles => Profiles.Count > 0;
    public bool HasSelectedProfile => _selectedProfile is not null;

    // ── Websites ────────────────────────────────────────────────────────────

    public string NewWebsite
    {
        get => _newWebsite;
        set => SetProperty(ref _newWebsite, value);
    }

    public bool HasNoWebsites => SelectedWebsites.Count == 0;
    public bool IsExtensionConnected
    {
        get => _isExtensionConnected;
        private set => SetProperty(ref _isExtensionConnected, value);
    }
    public bool HasBrowsers => Browsers.Count > 0;

    // ── Duration ────────────────────────────────────────────────────────────

    public string DurationMode
    {
        get => _durationMode;
        set { if (SetProperty(ref _durationMode, value)) RaiseDuration(); }
    }

    public int DurationMinutes
    {
        get => _durationMinutes;
        set
        {
            if (!SetProperty(ref _durationMinutes, Math.Clamp(value, 1, 1440))) return;
            UpdatePresetSelection();
            RaiseDuration();
        }
    }

    public string UntilTimeText
    {
        get => _untilTimeText;
        set { if (SetProperty(ref _untilTimeText, value)) RaiseDuration(); }
    }

    private DateTime? UntilTime
    {
        get
        {
            if (!TimeSpan.TryParseExact(_untilTimeText.Trim(), [@"h\:mm", @"hh\:mm"], CultureInfo.InvariantCulture, out var time) || time >= TimeSpan.FromDays(1)) return null;
            var candidate = DateTime.Today + time;
            return candidate <= DateTime.Now ? candidate.AddDays(1) : candidate;
        }
    }

    private TimeSpan PlannedDuration => DurationMode switch
    {
        "Until" when UntilTime is { } until => until - DateTime.Now,
        _ => TimeSpan.FromMinutes(DurationMinutes)
    };

    private string? DurationError => DurationMode == "Until" && UntilTime is null ? "Enter an end time such as 17:30." : null;

    public string DurationPreview => DurationMode switch
    {
        "Restart" => "Only whitelisted apps can be used until you restart your computer.",
        "Until" => UntilTime is { } until ? $"Ends {DescribeDay(until)} at {until:t} · {FormatSpan(until - DateTime.Now)} from now" : "Enter a time like 17:30.",
        _ => $"Ends at {DateTime.Now.AddMinutes(DurationMinutes):t} · {FormatSpan(TimeSpan.FromMinutes(DurationMinutes))}"
    };

    private void UpdatePresetSelection()
    {
        foreach (var preset in DurationPresets) preset.Refresh(_durationMinutes);
    }

    private void RaiseDuration()
    {
        OnPropertyChanged(nameof(DurationPreview));
        OnPropertyChanged(nameof(SummaryUntil));
    }

    // ── Breaks ──────────────────────────────────────────────────────────────

    public string BreakModeSetting
    {
        get => _breakMode;
        set { if (SetProperty(ref _breakMode, value)) OnPropertyChanged(nameof(SummaryBreaks)); }
    }

    public int WorkMinutes { get => _workMinutes; set { if (SetProperty(ref _workMinutes, Math.Clamp(value, 1, 240))) OnPropertyChanged(nameof(SummaryBreaks)); } }
    public int BreakMinutes { get => _breakMinutes; set { if (SetProperty(ref _breakMinutes, Math.Clamp(value, 1, 120))) OnPropertyChanged(nameof(SummaryBreaks)); } }
    public int AllowanceMinutes { get => _allowanceMinutes; set { if (SetProperty(ref _allowanceMinutes, Math.Clamp(value, 1, 240))) OnPropertyChanged(nameof(SummaryBreaks)); } }

    // ── Summary ─────────────────────────────────────────────────────────────

    public bool HasNoSummaryApps => !SelectedApplications.Any(x => x.IsSelected);
    public IReadOnlyList<SelectableItem<ApplicationEntry>> SummaryApps => SelectedApplications.Where(x => x.IsSelected).ToList();
    public string SummaryWebsites
    {
        get
        {
            var sites = SelectedWebsites.Where(x => x.IsSelected).Select(x => x.DisplayName).ToList();
            return sites.Count == 0 ? "None. Browsers with the extension can't open any site." : string.Join(", ", sites);
        }
    }

    public string SummaryUntil => DurationMode == "Restart"
        ? "You restart your computer"
        : DurationError ?? $"{Capitalize(DescribeDay(DateTime.Now + PlannedDuration))} at {DateTime.Now + PlannedDuration:t} ({FormatSpan(PlannedDuration)})";

    public string SummaryBreaks => BreakModeSetting switch
    {
        "Pomodoro" => $"{BreakMinutes} min after every {WorkMinutes} min",
        "Allowance" => $"Everything is allowed for the first {AllowanceMinutes} min",
        _ => "None"
    };

    public string SummaryLock => PreventEarlyEnd
        ? "You won't be able to end this session early."
        : "You can end this session early if you need to.";

    private void RaiseSummary()
    {
        OnPropertyChanged(nameof(SummaryApps));
        OnPropertyChanged(nameof(HasNoSummaryApps));
        OnPropertyChanged(nameof(SummaryWebsites));
        OnPropertyChanged(nameof(SummaryUntil));
        OnPropertyChanged(nameof(SummaryBreaks));
        OnPropertyChanged(nameof(SummaryLock));
    }

    // ── Active session ──────────────────────────────────────────────────────

    public bool IsSessionActive => _activeSession is not null;
    public bool CanEndEarly => IsSessionActive && !_preferences.PreventEarlyEnd;
    public string ActiveSessionName => _activeSession is null
        ? "Ready"
        : IsBlockingNow ? "Locked in" : "On a break";
    private bool IsBlockingNow => _activeSession is not null && FocusSchedule.IsBlocking(_activeSession, DateTimeOffset.Now);
    public bool IsOnBreak => _activeSession is not null && !IsBlockingNow;

    public string RemainingText
    {
        get
        {
            if (_activeSession is null) return "--:--:--";
            if (_activeSession.UntilRestart) return FormatClock(DateTimeOffset.Now - _activeSession.StartTime);
            var remaining = _activeSession.EndTime - DateTimeOffset.Now;
            return FormatClock(remaining < TimeSpan.Zero ? TimeSpan.Zero : remaining);
        }
    }

    public string RemainingCaption => _activeSession?.UntilRestart == true ? "since you started" : "left";

    public string SessionStateDetail
    {
        get
        {
            if (_activeSession is null) return string.Empty;
            var now = DateTimeOffset.Now;
            var next = FocusSchedule.NextChange(_activeSession, now);
            var ending = _activeSession.UntilRestart ? "Ends when you restart your PC" : $"Ends at {_activeSession.EndTime.LocalDateTime:t}";
            if (_activeSession.BreakMode == BreakMode.None) return $"Only whitelisted apps can be used. {ending}.";
            return IsBlockingNow
                ? next < _activeSession.EndTime ? $"Next break at {next.LocalDateTime:t}. {ending}." : $"No more breaks. {ending}."
                : $"Every app is allowed until {next.LocalDateTime:t}. {ending}.";
        }
    }

    public double SessionProgress
    {
        get
        {
            if (_activeSession is null || _activeSession.UntilRestart) return 0;
            var total = (_activeSession.EndTime - _activeSession.StartTime).TotalSeconds;
            return total <= 0 ? 100 : Math.Clamp((DateTimeOffset.Now - _activeSession.StartTime).TotalSeconds / total * 100, 0, 100);
        }
    }

    public bool ShowProgress => _activeSession is { UntilRestart: false };
    public string BlockedCountText => _blockedCount switch
    {
        0 => "Nothing blocked yet",
        1 => "1 app blocked",
        var count => $"{count} apps blocked"
    };
    public IReadOnlyList<SelectableItem<ApplicationEntry>> SessionApps => _activeSession is null ? [] : SelectedApplications.Where(x => x.IsSelected).ToList();
    public string SessionSitesText => _activeSession is null || _activeSession.Websites.Count == 0
        ? "No websites allowed"
        : string.Join(", ", _activeSession.Websites.Select(x => x.WebsiteRule.Domain));

    /// <summary>Set by the window; nothing is redrawn while it is hidden or minimized.</summary>
    public bool IsWindowShown { get; set; }

    public string NoticeText
    {
        get => _noticeText;
        private set
        {
            _noticeSetAt = DateTimeOffset.Now;
            SetProperty(ref _noticeText, value);
        }
    }

    public string TrayStatusText => _activeSession is null
        ? "Ready when you are"
        : _activeSession.UntilRestart ? $"{ActiveSessionName} · until restart" : $"{ActiveSessionName} · {RemainingText} left";

    // ── Lifecycle ───────────────────────────────────────────────────────────

    public async Task InitializeAsync()
    {
        await _store.InitializeAsync();
        await RefreshAsync();
        SelectedSection = IsSessionActive ? "Session" : "Whitelist";
        _timer.Start();
    }

    private async Task TickAsync()
    {
        if (IsWindowShown)
        {
            if (_ticks++ % 5 == 0) IsExtensionConnected = _websiteServer.IsExtensionConnected;
            if (_noticeText.Length > 0 && DateTimeOffset.Now - _noticeSetAt > TimeSpan.FromSeconds(10)) NoticeText = string.Empty;
            switch (SelectedSection)
            {
                case "Session":
                    OnPropertyChanged(nameof(RemainingText));
                    OnPropertyChanged(nameof(SessionProgress));
                    break;
                case "Duration": OnPropertyChanged(nameof(DurationPreview)); break;
                case "Start": OnPropertyChanged(nameof(SummaryUntil)); break;
            }
        }

        if (_activeSession is null) return;
        var blocking = IsBlockingNow;
        if (_wasBlocking is { } previous && previous != blocking)
        {
            if (_preferences.NotifyBreaks)
                NotificationRequested?.Invoke(blocking ? "Break is over" : "Break time", blocking ? "Only whitelisted apps are allowed again." : "Every app is allowed until the break ends.");
            OnPropertyChanged(nameof(ActiveSessionName));
            OnPropertyChanged(nameof(IsOnBreak));
            OnPropertyChanged(nameof(SessionStateDetail));
        }
        _wasBlocking = blocking;

        var restartEnded = _activeSession.UntilRestart && !SystemBoot.IsSameBoot(_activeSession.BootTicks);
        if (_activeSession.EndTime <= DateTimeOffset.Now || restartEnded)
        {
            await RefreshAsync();
            if (_activeSession is null && _preferences.NotifySessionEnd)
                NotificationRequested?.Invoke("Session complete", "Nice work. Every app is available again.");
        }
        else if (IsWindowShown && _ticks % 3 == 0)
        {
            await RefreshBlockedCountAsync();
        }
    }

    private async Task RefreshBlockedCountAsync()
    {
        if (_activeSession is null) return;
        var count = await _store.GetBlockedApplicationCountAsync(_activeSession.Id);
        if (_blockedCount == count) return;
        _blockedCount = count;
        OnPropertyChanged(nameof(BlockedCountText));
    }

    private async Task RefreshAsync()
    {
        await _store.CompleteExpiredSessionsAsync();
        var selectedProfileId = _selectedProfile?.Id;
        var savedApplications = await _store.GetApplicationsAsync();
        ReplaceSelectable(SelectedApplications, savedApplications.Where(ApplicationDiscoveryService.IsListable).OrderBy(ApplicationDiscoveryService.GetDisplayName, StringComparer.CurrentCultureIgnoreCase), app => app.Id, ApplicationDiscoveryService.GetDisplayName, app => ApplicationDiscoveryService.ResolveCurrentPath(app.ExecutablePath));
        ReplaceSelectable(SelectedWebsites, await _store.GetWebsitesAsync(), site => site.Id, site => site.Domain, site => site.IncludeSubdomains ? "Includes subdomains" : "This domain only");

        Profiles.Clear();
        foreach (var profile in await _store.GetProfilesAsync()) Profiles.Add(profile);

        var wasActive = _activeSession is not null;
        _activeSession = await _store.GetActiveSessionAsync();
        _selectedProfile = Profiles.FirstOrDefault(profile => profile.Id == (_activeSession?.ProfileId ?? selectedProfileId));
        OnPropertyChanged(nameof(SelectedProfile));
        if (_activeSession is not null)
        {
            ApplySessionSelection(_activeSession);
            await _enforcement.StartAsync();
            _wasBlocking = IsBlockingNow;
            _blockedCount = await _store.GetBlockedApplicationCountAsync(_activeSession.Id);
        }
        else
        {
            _enforcement.Stop();
            _wasBlocking = null;
        }
        SessionResume.Update(_activeSession);

        if (wasActive && _activeSession is null && SelectedSection == "Session") SelectedSection = "Whitelist";
        if (!wasActive && _activeSession is not null) SelectedSection = "Session";
        UpdateTabs();

        foreach (var name in new[]
        {
            nameof(ActiveSessionName), nameof(IsSessionActive), nameof(CanChangeSessionLock), nameof(CanEndEarly), nameof(RemainingText),
            nameof(RemainingCaption), nameof(SessionStateDetail), nameof(SessionProgress), nameof(ShowProgress), 
            nameof(BlockedCountText), nameof(SessionApps), nameof(SessionSitesText), nameof(IsOnBreak),
            nameof(HasNoApplications), nameof(HasProfiles), nameof(HasSelectedProfile), nameof(HasNoWebsites), nameof(WhitelistCountText), nameof(SelectedApplicationCount),
            nameof(NextLabel), nameof(HasBack), nameof(HasNext)
        }) OnPropertyChanged(name);
        StartSessionCommand.RaiseCanExecuteChanged();
        EndSessionCommand.RaiseCanExecuteChanged();
        BackCommand.RaiseCanExecuteChanged();
    }

    // ── Commands ────────────────────────────────────────────────────────────

    private async Task AddApplicationAsync()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "Applications (*.exe)|*.exe",
            CheckFileExists = true,
            Title = "Choose an app to whitelist"
        };

        if (dialog.ShowDialog() != true) return;
        var app = await _store.AddApplicationAsync(ApplicationDiscoveryService.GetFriendlyName(dialog.FileName), dialog.FileName);
        await RefreshAsync();
        var item = SelectedApplications.FirstOrDefault(x => x.Value.Id == app.Id);
        if (item is not null) item.IsSelected = true;
        NoticeText = $"Added and whitelisted {app.Name}.";
    }

    private async Task AddRunningApplicationsAsync()
    {
        var apps = _applicationDiscovery.DiscoverRunningApplications().Take(40).ToList();
        var before = (await _store.GetApplicationsAsync()).Select(app => app.ExecutablePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var app in apps)
        {
            await _store.AddApplicationAsync(app.Name, app.ExecutablePath, ApplicationSource.Discovered);
        }

        var added = apps.Count(app => !before.Contains(app.ExecutablePath));
        NoticeText = apps.Count == 0
            ? "No open apps were found. Use Browse to pick one."
            : added == 0 ? "Your open apps are already listed." : added == 1 ? "Added 1 app." : $"Added {added} apps.";
        await RefreshAsync();
    }

    private async Task RemoveApplicationAsync(SelectableItem<ApplicationEntry>? item)
    {
        if (item is null) return;
        await _store.RemoveApplicationAsync(item.Value.Id);
        NoticeText = $"Removed {item.DisplayName}.";
        await RefreshAsync();
    }

    private async Task ExportWhitelistAsync()
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "Whitelist (*.json)|*.json",
            FileName = string.IsNullOrWhiteSpace(ProfileName) ? "whitelist.json" : $"{ProfileName}.json",
            Title = "Export whitelist"
        };
        if (dialog.ShowDialog() != true) return;

        var file = new WhitelistFile(
            SelectedApplications.Where(x => x.IsSelected).Select(x => new WhitelistApp(x.Value.Name, x.Value.ExecutablePath)).ToList(),
            SelectedWebsites.Where(x => x.IsSelected).Select(x => new WhitelistSite(x.Value.Domain, x.Value.IncludeSubdomains)).ToList());
        await File.WriteAllTextAsync(dialog.FileName, JsonSerializer.Serialize(file, new JsonSerializerOptions { WriteIndented = true }));
        NoticeText = "Whitelist exported.";
    }

    private async Task ImportWhitelistAsync()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "Whitelist (*.json)|*.json", Title = "Import whitelist" };
        if (dialog.ShowDialog() != true) return;

        WhitelistFile? file;
        try { file = JsonSerializer.Deserialize<WhitelistFile>(await File.ReadAllTextAsync(dialog.FileName)); }
        catch (JsonException) { file = null; }
        if (file is null)
        {
            NoticeText = "That file is not a Whitelist Lock In export.";
            return;
        }

        var appPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var skipped = 0;
        foreach (var app in file.Apps ?? [])
        {
            if (!File.Exists(app.Path)) { skipped++; continue; }
            appPaths.Add((await _store.AddApplicationAsync(app.Name, app.Path)).ExecutablePath);
        }
        var domains = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var site in file.Websites ?? [])
        {
            try { domains.Add((await _store.AddWebsiteAsync(site.Domain, site.IncludeSubdomains)).Domain); }
            catch (ArgumentException) { skipped++; }
        }

        await RefreshAsync();
        foreach (var app in SelectedApplications) app.IsSelected = appPaths.Contains(app.Value.ExecutablePath);
        foreach (var site in SelectedWebsites) site.IsSelected = domains.Contains(site.Value.Domain);
        NoticeText = skipped == 0 ? "Whitelist imported." : $"Whitelist imported. Skipped {skipped} that aren't on this PC.";
    }

    private async Task AddWebsiteAsync()
    {
        if (string.IsNullOrWhiteSpace(NewWebsite))
        {
            NoticeText = "Enter a website such as github.com.";
            return;
        }

        try
        {
            var site = await _store.AddWebsiteAsync(NewWebsite, includeSubdomains: true);
            NewWebsite = string.Empty;
            await RefreshAsync();
            var item = SelectedWebsites.FirstOrDefault(x => x.Value.Id == site.Id);
            if (item is not null) item.IsSelected = true;
            NoticeText = $"Added and allowed {site.Domain}.";
        }
        catch (ArgumentException)
        {
            NoticeText = "Enter a valid website such as github.com.";
        }
    }

    private async Task RemoveWebsiteAsync(SelectableItem<WebsiteRule>? item)
    {
        if (item is null) return;
        await _store.RemoveWebsiteAsync(item.Value.Id);
        NoticeText = $"Removed {item.DisplayName}.";
        await RefreshAsync();
    }

    private async Task StartSessionAsync()
    {
        var selectedApplicationIds = SelectedApplications.Where(x => x.IsSelected).Select(x => x.Value.Id).ToArray();
        if (selectedApplicationIds.Length == 0)
        {
            NoticeText = "Tick at least one app before starting.";
            SelectedSection = "Whitelist";
            return;
        }
        if (DurationError is { } error)
        {
            NoticeText = error;
            SelectedSection = "Duration";
            return;
        }

        var breakMode = BreakModeSetting switch { "Pomodoro" => BreakMode.Pomodoro, "Allowance" => BreakMode.Allowance, _ => BreakMode.None };
        var options = new SessionOptions(PlannedDuration, DurationMode == "Restart", breakMode, WorkMinutes, BreakMinutes, AllowanceMinutes);
        await _store.StartSessionAsync(_selectedProfile?.Id, _selectedProfile?.Name ?? "Focus session", options,
            selectedApplicationIds, SelectedWebsites.Where(x => x.IsSelected).Select(x => x.Value.Id));
        NoticeText = string.Empty;
        await RefreshAsync();
    }

    private async Task EndSessionAsync()
    {
        if (_preferences.PreventEarlyEnd)
        {
            NoticeText = "This session is locked and cannot be ended early.";
            return;
        }
        await _store.EndActiveSessionAsync();
        NoticeText = "Session ended.";
        await RefreshAsync();
    }

    private Task OpenBrowserSetup(BrowserTarget? browser)
    {
        if (!Directory.Exists(BrowserSetup.ExtensionFolder))
        {
            NoticeText = "The browser extension files are missing from this installation.";
            return Task.CompletedTask;
        }
        try
        {
            if (browser is null) return OpenExtensionFolder();
            NativeMessagingRegistration.RegisterIfHostIsInstalled();
            BrowserSetup.Open(browser);
            NoticeText = "Folder path copied. Follow the steps in your browser.";
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException or System.Runtime.InteropServices.ExternalException or IOException or UnauthorizedAccessException)
        {
            NoticeText = $"{browser?.Name ?? "The browser"} could not be opened: {exception.Message}";
        }
        return Task.CompletedTask;
    }

    private Task OpenExtensionFolder()
    {
        if (!Directory.Exists(BrowserSetup.ExtensionFolder))
        {
            NoticeText = "The browser extension files are missing from this installation.";
            return Task.CompletedTask;
        }
        try { System.Windows.Clipboard.SetText(BrowserSetup.ExtensionFolder); } catch (System.Runtime.InteropServices.ExternalException) { }
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{BrowserSetup.ExtensionFolder}\"") { UseShellExecute = true });
        NoticeText = "Folder opened and its path copied. Use Load unpacked on your browser's extensions page.";
        return Task.CompletedTask;
    }

    private void OnApplicationBlocked(string name)
    {
        var verb = _preferences.BlockingStyle == "Minimize" ? "minimized" : "closed";
        NoticeText = $"{name} isn't whitelisted, so it was {verb}.";
        if (!_preferences.NotifyBlocked) return;
        var now = DateTimeOffset.Now;
        if (_recentBlockNotices.TryGetValue(name, out var last) && now - last < TimeSpan.FromSeconds(30)) return;
        _recentBlockNotices[name] = now;
        NotificationRequested?.Invoke($"{name} is blocked", $"It isn't on your whitelist, so it was {verb}.");
    }

    // ── Helpers ─────────────────────────────────────────────────────────────

    private void ApplySessionSelection(FocusSession session)
    {
        var applicationIds = session.Applications.Select(x => x.ApplicationEntryId).ToHashSet();
        var websiteIds = session.Websites.Select(x => x.WebsiteRuleId).ToHashSet();
        foreach (var app in SelectedApplications) app.IsSelected = applicationIds.Contains(app.Value.Id);
        foreach (var site in SelectedWebsites) site.IsSelected = websiteIds.Contains(site.Value.Id);
    }

    private void ApplyProfileSelection(Profile profile)
    {
        var applicationIds = profile.Applications.Select(x => x.ApplicationEntryId).ToHashSet();
        var websiteIds = profile.Websites.Select(x => x.WebsiteRuleId).ToHashSet();
        foreach (var app in SelectedApplications) app.IsSelected = applicationIds.Contains(app.Value.Id);
        foreach (var site in SelectedWebsites) site.IsSelected = websiteIds.Contains(site.Value.Id);
    }

    private async Task SaveConfigurationAsync()
    {
        var name = ProfileName.Trim();
        if (name.Length == 0)
        {
            NoticeText = "Give this setup a name before saving.";
            return;
        }

        // Saving under a new name makes a new setup; an existing name is updated.
        var existing = Profiles.FirstOrDefault(profile => profile.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        var appIds = SelectedApplications.Where(x => x.IsSelected).Select(x => x.Value.Id).ToArray();
        var websiteIds = SelectedWebsites.Where(x => x.IsSelected).Select(x => x.Value.Id).ToArray();
        _selectedProfile = existing is null
            ? await _store.CreateProfileAsync(name, appIds, websiteIds)
            : await _store.UpdateProfileAsync(existing.Id, name, appIds, websiteIds);
        NoticeText = $"Saved setup: {name}.";
        await RefreshAsync();
    }

    private async Task DeleteConfigurationAsync()
    {
        if (_selectedProfile is null) return;
        var name = _selectedProfile.Name;
        await _store.DeleteProfileAsync(_selectedProfile.Id);
        _selectedProfile = null;
        ProfileName = string.Empty;
        await RefreshAsync();
        NoticeText = $"Deleted setup: {name}.";
    }

    private void ReplaceSelectable<T>(ObservableCollection<SelectableItem<T>> target, IEnumerable<T> values, Func<T, int> id, Func<T, string> name, Func<T, string> detail)
    {
        var selected = target.Where(x => x.IsSelected).Select(x => id(x.Value)).ToHashSet();
        foreach (var item in target) item.PropertyChanged -= OnItemChanged;
        target.Clear();
        foreach (var value in values)
        {
            var item = new SelectableItem<T>(value, name(value), detail(value))
            {
                IsSelected = selected.Contains(id(value)),
                Note = value is ApplicationEntry app && !File.Exists(ApplicationDiscoveryService.ResolveCurrentPath(app.ExecutablePath)) ? "  not installed" : string.Empty
            };
            item.PropertyChanged += OnItemChanged;
            target.Add(item);
        }
    }

    private void OnItemChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(SelectableItem<object>.IsSelected)) return;
        OnPropertyChanged(nameof(SelectedApplicationCount));
        OnPropertyChanged(nameof(WhitelistCountText));
    }

    private static string Capitalize(string text) => char.ToUpper(text[0], CultureInfo.CurrentCulture) + text[1..];

    private static string FormatClock(TimeSpan span) => $"{(int)span.TotalHours:00}:{span.Minutes:00}:{span.Seconds:00}";

    private static string FormatSpan(TimeSpan span)
    {
        var minutes = (int)Math.Round(span.TotalMinutes);
        if (minutes < 60) return $"{minutes} min";
        var hours = minutes / 60;
        var rest = minutes % 60;
        return rest == 0 ? $"{hours} h" : $"{hours} h {rest} min";
    }

    private static string DescribeDay(DateTime time) => time.Date == DateTime.Today ? "today" : time.Date == DateTime.Today.AddDays(1) ? "tomorrow" : time.ToString("ddd d MMM", CultureInfo.CurrentCulture);

    private sealed record WhitelistFile(List<WhitelistApp> Apps, List<WhitelistSite> Websites);
    private sealed record WhitelistApp(string Name, string Path);
    private sealed record WhitelistSite(string Domain, bool IncludeSubdomains);
}

/// <summary>One of the quick duration chips on the Duration step.</summary>
public sealed class DurationPreset : ObservableObject
{
    private readonly Action<int> _select;
    private bool _isSelected;

    public DurationPreset(int minutes, Action<int> select)
    {
        Minutes = minutes;
        _select = select;
    }

    public int Minutes { get; }
    public string Label => Minutes < 60 ? $"{Minutes} min" : Minutes % 60 == 0 ? $"{Minutes / 60} h" : $"{Minutes / 60.0:0.#} h";

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (value) _select(Minutes);
            else SetProperty(ref _isSelected, false);
        }
    }

    internal void Refresh(int currentMinutes) => SetProperty(ref _isSelected, currentMinutes == Minutes, nameof(IsSelected));
}

/// <summary>A step tab in the header.</summary>
public sealed class NavTab : ObservableObject
{
    private bool _isCurrent;
    private bool _isVisible = true;

    public NavTab(string key, string label)
    {
        Key = key;
        Label = label;
    }

    public string Key { get; }
    public string Label { get; }
    public bool IsCurrent { get => _isCurrent; set => SetProperty(ref _isCurrent, value); }
    public bool IsVisible { get => _isVisible; set => SetProperty(ref _isVisible, value); }
}
