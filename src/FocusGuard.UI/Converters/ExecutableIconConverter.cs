using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media.Imaging;
using System.Windows.Interop;
using System.Windows.Media;

namespace FocusGuard.UI.Converters;

public sealed class ExecutableIconConverter : IValueConverter
{
    private static readonly Dictionary<string, ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);

    public object? Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not string savedPath) return null;
        var path = FocusGuard.Infrastructure.Windows.ApplicationDiscoveryService.ResolveCurrentPath(savedPath);
        if (!File.Exists(path)) return null;
        if (Cache.TryGetValue(path, out var cached)) return cached;
        ImageSource? image = null;
        try
        {
            // Ask for the 48px frame first; the 32px associated icon is blank for some apps.
            using var icon = System.Drawing.Icon.ExtractIcon(path, 0, 48) ?? System.Drawing.Icon.ExtractAssociatedIcon(path);
            if (icon is not null)
            {
                var bitmap = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                bitmap.Freeze();
                image = bitmap;
            }
        }
        catch
        {
            image = null;
        }
        Cache[path] = image;
        return image;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => System.Windows.Data.Binding.DoNothing;
}
