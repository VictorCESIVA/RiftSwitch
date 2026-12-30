using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WpfApplication = System.Windows.Application;
using WpfBrush = System.Windows.Media.Brush;
using WpfColor = System.Windows.Media.Color;
using WpfPen = System.Windows.Media.Pen;
using WpfPoint = System.Windows.Point;
using WpfSize = System.Windows.Size;

namespace RiftSwitch.Tests.Visual;

public sealed record CapturedImageInfo(string FilePath, int PixelWidth, int PixelHeight, int DistinctSampledColors);

/// <summary>
/// Dedicated STA Dispatcher host and off-screen WPF Window screenshot renderer.
/// Avoids creating multiple System.Windows.Application instances in the same AppDomain.
/// </summary>
public static class WpfVisualHarness
{
    private static readonly Lazy<Dispatcher> StaDispatcher = new(StartStaDispatcher, LazyThreadSafetyMode.ExecutionAndPublication);

    public static string ResolveOutputDirectory()
    {
        var envDir = Environment.GetEnvironmentVariable(VisualFactAttribute.ScreenshotDirEnvVar);
        if (!string.IsNullOrWhiteSpace(envDir))
        {
            Directory.CreateDirectory(envDir);
            return envDir;
        }

        var fallback = Path.Combine(Path.GetTempPath(), "RiftSwitchVisualTests");
        Directory.CreateDirectory(fallback);
        return fallback;
    }

    public static void RunOnSta(Action action)
    {
        StaDispatcher.Value.Invoke(action);
    }

    public static void RunOnStaAsync(Func<Task> asyncAction)
    {
        StaDispatcher.Value.Invoke(() =>
        {
            var task = asyncAction();
            while (!task.IsCompleted)
            {
                PumpUntilPriority(DispatcherPriority.Background);
            }

            task.GetAwaiter().GetResult();
        });
    }

    public static CapturedImageInfo CaptureWindow(
        Window window,
        string outputPath,
        double? width = null,
        double? height = null,
        int settleMs = 100,
        Action? inspect = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);

        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = -32000;
        window.Top = -32000;
        window.ShowInTaskbar = false;
        window.ShowActivated = false;

        if (width.HasValue)
        {
            window.Width = width.Value;
        }

        if (height.HasValue)
        {
            window.Height = height.Value;
        }

        try
        {
            window.Show();
            PumpUntilPriority(DispatcherPriority.ApplicationIdle);
            WaitWithDispatcher(TimeSpan.FromMilliseconds(settleMs));
            window.UpdateLayout();

            var target = ResolveVisualRoot(window);
            // A small CI desktop can limit the native window. Give its visual root
            // the missing space while preserving the measured frame and title bar.
            if (width is double w && height is double h && target != window &&
                (w > window.ActualWidth || h > window.ActualHeight))
            {
                var viewport = new WpfSize(
                    target.ActualWidth + Math.Max(0, w - window.ActualWidth),
                    target.ActualHeight + Math.Max(0, h - window.ActualHeight));
                target.Measure(viewport);
                target.Arrange(new Rect(viewport));
            }

            var pixelWidth = Math.Max(1, (int)Math.Ceiling(target.ActualWidth));
            var pixelHeight = Math.Max(1, (int)Math.Ceiling(target.ActualHeight));

            var bitmap = new RenderTargetBitmap(pixelWidth, pixelHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(target);

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var stream = File.Create(outputPath))
            {
                encoder.Save(stream);
            }

            var distinctColors = CountDistinctSampledColors(bitmap);
            inspect?.Invoke();
            return new CapturedImageInfo(outputPath, pixelWidth, pixelHeight, distinctColors);
        }
        finally
        {
            if (window is Views.MainWindow mainWindow)
            {
                mainWindow.ForceCloseForQuit();
            }
            else if (window is Views.TrayQuickSwitchWindow trayWindow)
            {
                trayWindow.ForceCloseForQuit();
            }
            else
            {
                window.Close();
            }

            PumpUntilPriority(DispatcherPriority.Background);
        }
    }

    public static string CreateSampleEmblemPng(string outputPath, WpfColor primary, WpfColor accent)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);

        const int size = 64;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var bgBrush = new RadialGradientBrush(accent, primary);
            bgBrush.Freeze();
            dc.DrawRectangle(bgBrush, null, new Rect(0, 0, size, size));

            var ringPen = new WpfPen(new SolidColorBrush(WpfColor.FromArgb(220, 240, 230, 210)), 3.0);
            ringPen.Freeze();
            dc.DrawEllipse(null, ringPen, new WpfPoint(size / 2.0, size / 2.0), 22, 22);

            var diamond = new StreamGeometry();
            using (var ctx = diamond.Open())
            {
                ctx.BeginFigure(new WpfPoint(32, 16), isFilled: true, isClosed: true);
                ctx.LineTo(new WpfPoint(46, 32), isStroked: true, isSmoothJoin: false);
                ctx.LineTo(new WpfPoint(32, 48), isStroked: true, isSmoothJoin: false);
                ctx.LineTo(new WpfPoint(18, 32), isStroked: true, isSmoothJoin: false);
            }
            diamond.Freeze();

            WpfBrush fill = new SolidColorBrush(WpfColor.FromArgb(230, 240, 230, 210));
            fill.Freeze();
            dc.DrawGeometry(fill, null, diamond);
        }

        var rtb = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rtb));
        using var stream = File.Create(outputPath);
        encoder.Save(stream);
        return outputPath;
    }

    private static FrameworkElement ResolveVisualRoot(Window window)
    {
        if (VisualTreeHelper.GetChildrenCount(window) > 0 &&
            VisualTreeHelper.GetChild(window, 0) is FrameworkElement rootChild &&
            rootChild.ActualWidth > 0 &&
            rootChild.ActualHeight > 0)
        {
            return rootChild;
        }

        if (window.Content is FrameworkElement content &&
            content.ActualWidth > 0 &&
            content.ActualHeight > 0)
        {
            return content;
        }

        return window;
    }

    private static int CountDistinctSampledColors(BitmapSource bitmap)
    {
        var width = bitmap.PixelWidth;
        var height = bitmap.PixelHeight;
        var stride = width * 4;
        var pixels = new byte[stride * height];
        bitmap.CopyPixels(pixels, stride, 0);

        var colors = new HashSet<uint>();
        var stepX = Math.Max(1, width / 40);
        var stepY = Math.Max(1, height / 40);

        for (var y = 0; y < height; y += stepY)
        {
            var rowOffset = y * stride;
            for (var x = 0; x < width; x += stepX)
            {
                var idx = rowOffset + (x * 4);
                var bgra = BitConverter.ToUInt32(pixels, idx);
                colors.Add(bgra);
            }
        }

        return colors.Count;
    }

    private static void PumpUntilPriority(DispatcherPriority priority)
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(priority, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    private static void WaitWithDispatcher(TimeSpan duration)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = duration
        };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            frame.Continue = false;
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    public static void ApplyCleanLanguage(Localization.LocalizationService localization, string languageCode)
    {
        var app = WpfApplication.Current;
        if (app is not null)
        {
            for (var i = app.Resources.MergedDictionaries.Count - 1; i >= 0; i--)
            {
                var src = app.Resources.MergedDictionaries[i].Source?.OriginalString;
                if (src is not null && src.Contains("Localization/Strings.", StringComparison.OrdinalIgnoreCase))
                {
                    app.Resources.MergedDictionaries.RemoveAt(i);
                }
            }
        }

        localization.ApplyLanguage(languageCode);
    }

    private static void LoadRiftSwitchDictionaries(WpfApplication app)
    {
        TryAddPackDictionary(app, "pack://application:,,,/RiftSwitch;component/Themes/DarkTheme.xaml");
        TryAddPackDictionary(app, "pack://application:,,,/RiftSwitch;component/Themes/Icons.xaml");
        TryAddPackDictionary(app, "pack://application:,,,/RiftSwitch;component/Localization/Strings.en.xaml");
    }

    private static void TryAddPackDictionary(WpfApplication app, string packUri)
    {
        try
        {
            var dict = new ResourceDictionary { Source = new Uri(packUri, UriKind.Absolute) };
            app.Resources.MergedDictionaries.Add(dict);
        }
        catch
        {
            // Optional resource dictionary (e.g., Icons.xaml before Wave 2 wiring).
        }
    }

    private static Dispatcher StartStaDispatcher()
    {
        Dispatcher? created = null;
        using var ready = new ManualResetEventSlim(false);

        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));

            WpfApplication.ResourceAssembly ??= typeof(RiftSwitch.App).Assembly;
            if (WpfApplication.Current is null)
            {
                var app = new WpfApplication
                {
                    ShutdownMode = ShutdownMode.OnExplicitShutdown
                };
                app.Startup += (_, _) =>
                {
                    LoadRiftSwitchDictionaries(app);
                    created = dispatcher;
                    ready.Set();
                };
                app.Run();
                return;
            }

            created = dispatcher;
            ready.Set();
            Dispatcher.Run();
        })
        {
            IsBackground = true,
            Name = "RiftSwitch.VisualStaHost"
        };

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait();

        return created!;
    }
}
