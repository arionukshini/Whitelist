using FocusGuard.Enforcement;
using FocusGuard.Infrastructure.Persistence;
using FocusGuard.Infrastructure.Windows;
using FocusGuard.UI.ViewModels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Win32;
using System.IO;
using System.Windows;

namespace FocusGuard.UI;

public partial class App : System.Windows.Application
{
    public static AppPreferences Preferences { get; private set; } = new();
    public static event Action<bool>? ThemeChanged;
    public static bool IsDarkTheme => Current.Resources["BgBrush"] is System.Windows.Media.SolidColorBrush brush && brush.Color.R < 128;
    private ServiceProvider? _serviceProvider;
    private System.Windows.Forms.NotifyIcon? _trayIcon;
    private const string ShowWindowSignal = @"Local\WhitelistLockIn.Show";
    private Mutex? _singleInstance;
    private EventWaitHandle? _showSignal;
    private bool _isExiting;

    public static void ApplyTheme(string preference)
    {
        var dark = preference == "Dark" || (preference == "System" && !IsWindowsLightTheme());
        var uri = new Uri(dark ? "Themes/Dark.xaml" : "Themes/Light.xaml", UriKind.Relative);
        var next = new ResourceDictionary { Source = uri };
        var dictionaries = Current.Resources.MergedDictionaries;
        dictionaries[0] = next; // One swap, so the window restyles once.
        ThemeChanged?.Invoke(dark);
    }

    private static void LogError(Exception exception)
    {
        try { File.AppendAllText(Path.Combine(DatabasePaths.ApplicationDataDirectory, "errors.log"), $"{DateTimeOffset.Now:O} {exception}{Environment.NewLine}"); }
        catch (Exception logException) when (logException is IOException or UnauthorizedAccessException) { }
    }

    private static bool IsWindowsLightTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return Convert.ToInt32(key?.GetValue("AppsUseLightTheme") ?? 0) != 0;
        }
        catch { return false; }
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (e.Args.Contains("--register-native-host", StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                NativeMessagingRegistration.RegisterInstalledHost();
                Shutdown(0);
            }
            catch (Exception exception)
            {
                System.Windows.MessageBox.Show($"Browser integration could not be registered: {exception.Message}", "Whitelist Lock In", MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown(1);
            }
            return;
        }

        DispatcherUnhandledException += (_, args) =>
        {
            // A failed click must not take a running session down with it.
            LogError(args.Exception);
            args.Handled = true;
        };

        Preferences = AppPreferences.Load();
        ApplyTheme(Preferences.Theme);
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        try { NativeMessagingRegistration.RegisterIfHostIsInstalled(); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }

        _singleInstance = new Mutex(true, "Local\\WhitelistLockIn", out var createdNew);
        if (!createdNew)
        {
            // Ask the running copy to show its window instead of opening a second one.
            try
            {
                using var show = EventWaitHandle.OpenExisting(ShowWindowSignal);
                show.Set();
            }
            catch (WaitHandleCannotBeOpenedException)
            {
                System.Windows.MessageBox.Show("Whitelist Lock In is already running. Use its notification area icon to reopen it.", "Whitelist Lock In", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            Shutdown();
            return;
        }

        var services = new ServiceCollection();
        services.AddDbContext<FocusGuardDbContext>(options => options.UseSqlite($"Data Source={DatabasePaths.DefaultDatabasePath}"));
        services.AddScoped<FocusGuardStore>();
        services.AddSingleton<ApplicationDiscoveryService>();
        services.AddSingleton<ProcessEnforcementService>();
        services.AddSingleton<WebsiteAllowlistServer>();
        services.AddSingleton<MainViewModel>();
        services.AddSingleton<MainWindow>();
        _serviceProvider = services.BuildServiceProvider();

        _serviceProvider.GetRequiredService<WebsiteAllowlistServer>().Start();

        var viewModel = _serviceProvider.GetRequiredService<MainViewModel>();
        await viewModel.InitializeAsync();
        if (e.Args.Contains("--setup-browser", StringComparer.OrdinalIgnoreCase) && !viewModel.IsSessionActive)
            viewModel.NavigateCommand.Execute("Websites");

        var window = _serviceProvider.GetRequiredService<MainWindow>();
        window.DataContext = viewModel;
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var toldAboutTray = false;
        window.Closing += (_, args) =>
        {
            if (_isExiting) return;
            if (!viewModel.IsSessionActive)
            {
                // Nothing to enforce, so closing really closes the app.
                _isExiting = true;
                return;
            }
            args.Cancel = true;
            window.Hide();
            if (toldAboutTray) return;
            toldAboutTray = true;
            _trayIcon?.ShowBalloonTip(1800, "Whitelist Lock In", "Your session keeps running here.", System.Windows.Forms.ToolTipIcon.Info);
        };
        window.Closed += (_, _) => Shutdown();

        var menu = new System.Windows.Forms.ContextMenuStrip
        {
            ShowImageMargin = false,
            ShowCheckMargin = false,
            Padding = new System.Windows.Forms.Padding(6)
        };
        var menuHeading = new System.Windows.Forms.ToolStripMenuItem("Whitelist Lock In") { Enabled = false, Padding = new System.Windows.Forms.Padding(10, 7, 10, 7) };
        menu.Items.Add(menuHeading);
        var status = new System.Windows.Forms.ToolStripMenuItem(viewModel.TrayStatusText) { Enabled = false, Padding = new System.Windows.Forms.Padding(10, 6, 10, 6) };
        menu.Items.Add(status);
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        var openItem = new System.Windows.Forms.ToolStripMenuItem("Open Whitelist Lock In", null, (_, _) =>
        {
            window.Show();
            window.WindowState = WindowState.Normal;
            window.Activate();
        }) { Padding = new System.Windows.Forms.Padding(10, 8, 10, 8) };
        menu.Items.Add(openItem);
        var exitItem = new System.Windows.Forms.ToolStripMenuItem("Exit") { ToolTipText = "Available after the session ends.", Padding = new System.Windows.Forms.Padding(10, 8, 10, 8) };
        exitItem.Click += (_, _) =>
        {
            if (viewModel.IsSessionActive) return;
            _isExiting = true;
            Shutdown();
        };
        menu.Items.Add(exitItem);
        menu.Opening += (_, _) =>
        {
            status.Text = viewModel.TrayStatusText;
            exitItem.Enabled = !viewModel.IsSessionActive;
            var background = ((System.Windows.Media.SolidColorBrush)Current.Resources["PanelBrush"]).Color;
            var foreground = ((System.Windows.Media.SolidColorBrush)Current.Resources["InkBrush"]).Color;
            var dark = background.R < 128;
            menu.BackColor = System.Drawing.Color.FromArgb(background.A, background.R, background.G, background.B);
            menu.ForeColor = System.Drawing.Color.FromArgb(foreground.A, foreground.R, foreground.G, foreground.B);
            menu.Renderer = new System.Windows.Forms.ToolStripProfessionalRenderer(new TrayColorTable(dark));
        };
        _trayIcon = new System.Windows.Forms.NotifyIcon
        {
            Text = "Whitelist Lock In",
            Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? System.Drawing.SystemIcons.Application,
            ContextMenuStrip = menu,
            Visible = true
        };
        viewModel.NotificationRequested += (title, text) =>
            _trayIcon?.ShowBalloonTip(3000, title, text, System.Windows.Forms.ToolTipIcon.Info);
        _trayIcon.DoubleClick += (_, _) =>
        {
            window.Show();
            window.WindowState = WindowState.Normal;
            window.Activate();
        };
        _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, ShowWindowSignal);
        var signal = _showSignal;
        _ = Task.Run(() =>
        {
            try
            {
                while (signal.WaitOne())
                {
                    if (_isExiting) return;
                    Dispatcher.BeginInvoke(() =>
                    {
                        window.Show();
                        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
                        window.Activate();
                    });
                }
            }
            catch (ObjectDisposedException) { }
        });
        if (!e.Args.Contains(SessionResume.BackgroundArgument, StringComparer.OrdinalIgnoreCase) || !viewModel.IsSessionActive) window.Show();
    }

    private static void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (Preferences.Theme == "System") Current.Dispatcher.BeginInvoke(() => ApplyTheme("System"));
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_trayIcon is not null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
        }
        _serviceProvider?.Dispose();
        _singleInstance?.Dispose();
        _showSignal?.Dispose();
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        base.OnExit(e);
    }
}
