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

internal static class ConverterBrushHelper
{
    public static WpfBrush FreezeBrush(string hex)
    {
        var brush = new SolidColorBrush((WpfColor)System.Windows.Media.ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }
}

public sealed class TierToBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var tier = (value as string ?? string.Empty).Trim().ToUpperInvariant();
        var hex = tier switch
        {
            "IRON" => "#7A746E",
            "BRONZE" => "#A97142",
            "SILVER" => "#9FB1C0",
            "GOLD" => "#E0B654",
            "PLATINUM" => "#3DB8B0",
            "EMERALD" => "#2ECC71",
            "DIAMOND" => "#5BA4F5",
            "MASTER" => "#B768EA",
            "GRANDMASTER" => "#E74C3C",
            "CHALLENGER" => "#F4C874",
            _ => "#697386"
        };

        return ConverterBrushHelper.FreezeBrush(hex);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class TierToBackgroundBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var tier = (value as string ?? string.Empty).Trim().ToUpperInvariant();
        var hex = tier switch
        {
            "IRON" => "#287A746E",
            "BRONZE" => "#28A97142",
            "SILVER" => "#269FB1C0",
            "GOLD" => "#28E0B654",
            "PLATINUM" => "#263DB8B0",
            "EMERALD" => "#262ECC71",
            "DIAMOND" => "#265BA4F5",
            "MASTER" => "#28B768EA",
            "GRANDMASTER" => "#28E74C3C",
            "CHALLENGER" => "#2AF4C874",
            _ => "#20697386"
        };

        return ConverterBrushHelper.FreezeBrush(hex);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class WinRateToBrushConverter : IValueConverter
{
    private static readonly WpfBrush PositiveBrush = ConverterBrushHelper.FreezeBrush("#3FB950");
    private static readonly WpfBrush NeutralGoldBrush = ConverterBrushHelper.FreezeBrush("#C8AA6E");
    private static readonly WpfBrush NegativeCoralBrush = ConverterBrushHelper.FreezeBrush("#F87171");
    private static readonly WpfBrush FallbackBrush = ConverterBrushHelper.FreezeBrush("#A09B8C");

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (!TryGetWinRate(value, out var winRate))
        {
            return FallbackBrush;
        }

        if (winRate >= 52.0)
        {
            return PositiveBrush;
        }

        return winRate >= 48.0 ? NeutralGoldBrush : NegativeCoralBrush;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();

    private static bool TryGetWinRate(object? value, out double winRate)
    {
        switch (value)
        {
            case int i:
                winRate = i;
                return true;
            case double d when !double.IsNaN(d):
                winRate = d;
                return true;
            case float f when !float.IsNaN(f):
                winRate = f;
                return true;
            case decimal m:
                winRate = (double)m;
                return true;
            case long l:
                winRate = l;
                return true;
            case string s when double.TryParse(s.Trim().TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed):
                winRate = parsed;
                return true;
            default:
                winRate = 0;
                return false;
        }
    }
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
            _ => string.Empty
        };
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class EqualityToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var isEqual = (value, parameter) switch
        {
            (null, null) => true,
            (null, _) or (_, null) => false,
            _ => value.Equals(parameter) ||
                 string.Equals(value.ToString(), parameter.ToString(), StringComparison.OrdinalIgnoreCase)
        };

        if (Invert)
        {
            isEqual = !isEqual;
        }

        return isEqual ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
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
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not string path || string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return null;
        }

        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            bmp.UriSource = new Uri(path, UriKind.Absolute);
            bmp.EndInit();
            bmp.Freeze();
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
