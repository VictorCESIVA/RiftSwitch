using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RiftSwitch.Models;
using WpfBrush = System.Windows.Media.Brush;
using WpfColor = System.Windows.Media.Color;

namespace RiftSwitch.Converters;

internal static class FrozenBrushPalette
{
    public static WpfBrush Freeze(string hex)
    {
        var brush = new SolidColorBrush((WpfColor)System.Windows.Media.ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }
}

public sealed class TierToBrushConverter : IValueConverter
{
    private static readonly WpfBrush IronBrush = FrozenBrushPalette.Freeze("#B9B0A8");
    private static readonly WpfBrush BronzeBrush = FrozenBrushPalette.Freeze("#D89B65");
    private static readonly WpfBrush SilverBrush = FrozenBrushPalette.Freeze("#9FB1C0");
    private static readonly WpfBrush GoldBrush = FrozenBrushPalette.Freeze("#E0B654");
    private static readonly WpfBrush PlatinumBrush = FrozenBrushPalette.Freeze("#3DB8B0");
    private static readonly WpfBrush EmeraldBrush = FrozenBrushPalette.Freeze("#2ECC71");
    private static readonly WpfBrush DiamondBrush = FrozenBrushPalette.Freeze("#5BA4F5");
    private static readonly WpfBrush MasterBrush = FrozenBrushPalette.Freeze("#CA92FB");
    private static readonly WpfBrush GrandmasterBrush = FrozenBrushPalette.Freeze("#FF8276");
    private static readonly WpfBrush ChallengerBrush = FrozenBrushPalette.Freeze("#F4C874");
    private static readonly WpfBrush UnrankedBrush = FrozenBrushPalette.Freeze("#BDCADB");

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var tier = (value as string ?? string.Empty).Trim().ToUpperInvariant();
        return tier switch
        {
            "IRON" => IronBrush,
            "BRONZE" => BronzeBrush,
            "SILVER" => SilverBrush,
            "GOLD" => GoldBrush,
            "PLATINUM" => PlatinumBrush,
            "EMERALD" => EmeraldBrush,
            "DIAMOND" => DiamondBrush,
            "MASTER" => MasterBrush,
            "GRANDMASTER" => GrandmasterBrush,
            "CHALLENGER" => ChallengerBrush,
            _ => UnrankedBrush
        };
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class RankSourceToLabelConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var source = value switch
        {
            RankSource rs => rs,
            string s when Enum.TryParse<RankSource>(s, ignoreCase: true, out var parsed) => parsed,
            _ => RankSource.None
        };

        return source switch
        {
            RankSource.OpGg => "OP.GG",
            RankSource.Lcu => "Client",
            RankSource.RiotApi => "Riot API",
            RankSource.HenrikDev => "HenrikDev",
            _ => string.Empty
        };
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class DeltaPositiveToBrushConverter : IValueConverter
{
    private static readonly WpfBrush PositiveBrush = FrozenBrushPalette.Freeze("#75CE96");
    private static readonly WpfBrush NegativeBrush = FrozenBrushPalette.Freeze("#F87171");

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? PositiveBrush : NegativeBrush;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class EqualityToBoolConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values is null || values.Length < 2)
        {
            return false;
        }

        if (values[0] is null || values[1] is null ||
            values[0] == DependencyProperty.UnsetValue ||
            values[1] == DependencyProperty.UnsetValue)
        {
            return false;
        }

        return ReferenceEquals(values[0], values[1]) || Equals(values[0], values[1]);
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class BoolToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var flag = value is bool b && b;
        if (Invert)
        {
            flag = !flag;
        }
        return flag ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class InverseBoolConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is bool b ? !b : true;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is bool b ? !b : false;
}

public sealed class NullOrEmptyToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var hasText = !string.IsNullOrWhiteSpace(value as string);
        if (Invert)
        {
            hasText = !hasText;
        }
        return hasText ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class PathToImageSourceConverter : IValueConverter
{
    private static readonly ConcurrentDictionary<string, (long WriteTicks, BitmapImage Image)> DecodedCache =
        new(StringComparer.OrdinalIgnoreCase);

    public static void ClearMemoryCache() => DecodedCache.Clear();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not string path || string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        string fullPath;
        long writeTicks;
        try
        {
            fullPath = Path.GetFullPath(path);
            if (!File.Exists(fullPath))
            {
                DecodedCache.TryRemove(fullPath, out _);
                return null;
            }

            writeTicks = File.GetLastWriteTimeUtc(fullPath).Ticks;
        }
        catch
        {
            return null;
        }

        if (DecodedCache.TryGetValue(fullPath, out var cached) && cached.WriteTicks == writeTicks)
        {
            return cached.Image;
        }

        try
        {
            using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = stream;
            bmp.EndInit();
            bmp.Freeze();

            DecodedCache[fullPath] = (writeTicks, bmp);
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
