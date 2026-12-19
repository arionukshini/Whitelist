using FocusGuard.UI.ViewModels;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace FocusGuard.UI;

public partial class MainWindow : Window
{
    private double _scrollTarget;
    private double _scrollPosition;
    private TimeSpan _lastFrame;
    private bool _scrollAnimating;

    public MainWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => UpdateTitleBarTheme();
        App.ThemeChanged += OnThemeChanged;
        Closed += (_, _) => App.ThemeChanged -= OnThemeChanged;
        DataContextChanged += OnDataContextChanged;
        PageScroll.PreviewMouseWheel += OnPageMouseWheel;
        IsVisibleChanged += (_, _) => UpdateShownState();
        StateChanged += (_, _) => UpdateShownState();
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is INotifyPropertyChanged oldModel) oldModel.PropertyChanged -= OnViewModelChanged;
        if (e.NewValue is INotifyPropertyChanged newModel) newModel.PropertyChanged += OnViewModelChanged;
    }

    private void UpdateShownState()
    {
        if (DataContext is MainViewModel model) model.IsWindowShown = IsVisible && WindowState != WindowState.Minimized;
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.SelectedSection)) PlayPageTransition();
    }

    /// <summary>A short fade, starting from the top of the new page.</summary>
    private void PlayPageTransition()
    {
        StopSmoothScroll();
        PageScroll.ScrollToVerticalOffset(0);
        PageHost.BeginAnimation(OpacityProperty, new DoubleAnimation(0.5, 1, TimeSpan.FromMilliseconds(120)));
    }

    /// <summary>Eases the page towards the wheel target instead of jumping a fixed number of lines.</summary>
    private void OnPageMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (PageScroll.ScrollableHeight <= 0) return;
        if (!_scrollAnimating) _scrollTarget = _scrollPosition = PageScroll.VerticalOffset;
        _scrollTarget = Math.Clamp(_scrollTarget - e.Delta, 0, PageScroll.ScrollableHeight);
        e.Handled = true;
        if (_scrollAnimating) return;
        _scrollAnimating = true;
        _lastFrame = TimeSpan.Zero;
        CompositionTarget.Rendering += OnScrollFrame;
    }

    private void OnScrollFrame(object? sender, EventArgs e)
    {
        // Rendering can fire more than once per frame; step by elapsed time so speed is the same at any refresh rate.
        var time = ((RenderingEventArgs)e).RenderingTime;
        if (time == _lastFrame) return;
        var elapsed = _lastFrame == TimeSpan.Zero ? 1 / 60d : Math.Min((time - _lastFrame).TotalSeconds, 0.05);
        _lastFrame = time;
        _scrollTarget = Math.Min(_scrollTarget, PageScroll.ScrollableHeight);
        _scrollPosition += (_scrollTarget - _scrollPosition) * (1 - Math.Exp(-18 * elapsed));
        if (Math.Abs(_scrollTarget - _scrollPosition) < 0.5)
        {
            _scrollPosition = _scrollTarget;
            StopSmoothScroll();
        }
        PageScroll.ScrollToVerticalOffset(_scrollPosition);
    }

    private void StopSmoothScroll()
    {
        if (!_scrollAnimating) return;
        _scrollAnimating = false;
        CompositionTarget.Rendering -= OnScrollFrame;
    }

    private void WebsiteInput_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != Key.Enter || DataContext is not MainViewModel model) return;
        if (model.AddWebsiteCommand.CanExecute(null)) model.AddWebsiteCommand.Execute(null);
        e.Handled = true;
    }

    private void OnThemeChanged(bool isDark) => UpdateTitleBarTheme();

    private void UpdateTitleBarTheme()
    {
        if (!IsLoaded && PresentationSource.FromVisual(this) is null) return;
        try
        {
            var handle = new WindowInteropHelper(this).Handle;
            var dark = App.IsDarkTheme ? 1 : 0;
            var attribute = Environment.OSVersion.Version.Build >= 18985 ? 20 : 19;
            _ = DwmSetWindowAttribute(handle, attribute, ref dark, sizeof(int));
            if (Environment.OSVersion.Version.Build >= 22000)
            {
                // Windows 11: rounded corners and a caption that matches the header.
                var round = 2;
                _ = DwmSetWindowAttribute(handle, 33, ref round, sizeof(int));
                if (TryFindResource("SidebarBrush") is SolidColorBrush caption)
                {
                    var colorRef = caption.Color.R | caption.Color.G << 8 | caption.Color.B << 16;
                    _ = DwmSetWindowAttribute(handle, 35, ref colorRef, sizeof(int));
                }
            }
        }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
    }

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int attributeValue, int attributeSize);
}
