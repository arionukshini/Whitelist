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
    private bool _scrollAnimating;

    public MainWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => UpdateTitleBarTheme();
        App.ThemeChanged += OnThemeChanged;
        Closed += (_, _) => App.ThemeChanged -= OnThemeChanged;
        DataContextChanged += OnDataContextChanged;
        PageScroll.PreviewMouseWheel += OnPageMouseWheel;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is INotifyPropertyChanged oldModel) oldModel.PropertyChanged -= OnViewModelChanged;
        if (e.NewValue is INotifyPropertyChanged newModel) newModel.PropertyChanged += OnViewModelChanged;
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.SelectedSection)) PlayPageTransition();
    }

    /// <summary>Fades and lifts the new page in, and returns the scroll position to the top.</summary>
    private void PlayPageTransition()
    {
        StopSmoothScroll();
        PageScroll.ScrollToVerticalOffset(0);
        _scrollTarget = 0;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        PageHost.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
        PageOffset.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(12, 0, TimeSpan.FromMilliseconds(280)) { EasingFunction = ease });
    }

    /// <summary>Eases the page towards the wheel target instead of jumping a fixed number of lines.</summary>
    private void OnPageMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || PageScroll.ScrollableHeight <= 0) return;
        if (!_scrollAnimating) _scrollTarget = PageScroll.VerticalOffset;
        _scrollTarget = Math.Clamp(_scrollTarget - e.Delta * 0.9, 0, PageScroll.ScrollableHeight);
        e.Handled = true;
        if (_scrollAnimating) return;
        _scrollAnimating = true;
        CompositionTarget.Rendering += OnScrollFrame;
    }

    private void OnScrollFrame(object? sender, EventArgs e)
    {
        var current = PageScroll.VerticalOffset;
        var distance = _scrollTarget - current;
        if (Math.Abs(distance) < 0.5)
        {
            PageScroll.ScrollToVerticalOffset(_scrollTarget);
            StopSmoothScroll();
            return;
        }
        PageScroll.ScrollToVerticalOffset(current + distance * 0.2);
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
