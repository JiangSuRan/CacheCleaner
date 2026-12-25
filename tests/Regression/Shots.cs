using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CacheCleaner.Infrastructure;

/// <summary>
/// 离屏渲染界面截图，不依赖桌面会话与屏幕缩放：
///   dotnet run --project tests/Regression -c Release -- --shot &lt;输出目录&gt; [--theme light|dark|both] [--scale 1.5] [--only 名称片段] [--settle 800]
/// 新增截图只需在测试程序集里加一个实现 IShotProvider 的类，无需改动本文件。
/// </summary>
internal static class ShotRunner
{
    private const double OffScreen = -32000;

    internal sealed record ShotSpec(string Name, int Width, int Height, Func<FrameworkElement> Build);

    public static int Run(string[] args)
    {
        string outDir = Path.GetFullPath(Value(args, "--shot") ?? "_tmp/shots");
        string theme = Value(args, "--theme") ?? "both";
        double scale = double.TryParse(Value(args, "--scale"), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ? parsed : 1.0;
        int settle = int.TryParse(Value(args, "--settle"), out var ms) ? ms : 700;
        string? only = Value(args, "--only");

        Directory.CreateDirectory(outDir);
        // InitializeComponent 会套用 XAML 里的 ShutdownMode，必须在它之后改成显式退出，
        // 否则第一张截图的窗口一关应用就结束
        var app = new CacheCleaner.App();
        app.InitializeComponent();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;

        bool[] themes = theme == "dark" ? [true] : theme == "light" ? [false] : [false, true];
        int written = 0;
        foreach (var spec in Discover().Where(s => only is null || s.Name.Contains(only, StringComparison.OrdinalIgnoreCase)))
            foreach (bool dark in themes)
            {
                var file = Path.Combine(outDir, $"{spec.Name}.{(dark ? "dark" : "light")}.png");
                Capture(spec, file, dark, scale, settle);
                Console.WriteLine("SHOT " + file);
                written++;
            }
        return written == 0 ? 2 : 0;
    }

    private static IEnumerable<ShotSpec> Discover() =>
        typeof(ShotSpec).Assembly.GetTypes()
            .Where(t => !t.IsAbstract && typeof(IShotProvider).IsAssignableFrom(t))
            .Select(Activator.CreateInstance)
            .Cast<IShotProvider>()
            .SelectMany(p => p.GetShots());

    private static void Capture(ShotSpec spec, string file, bool dark, double scale, int settle)
    {
        ThemeManager.Apply(dark);
        var element = spec.Build();
        FrameworkElement root;
        Window window;
        if (element is Window own)
        {
            window = own;
            root = own;
            if (spec.Width > 0) own.Width = spec.Width;
            if (spec.Height > 0) own.Height = spec.Height;
        }
        else
        {
            var host = new Border { Child = element };
            host.SetResourceReference(Border.BackgroundProperty, "Brush.WindowBackground");
            window = new Window
            {
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                ShowActivated = false,
                Width = spec.Width,
                Height = spec.Height,
                Content = host
            };
            root = host;
        }

        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = OffScreen;
        window.Top = OffScreen;
        window.Show();
        Pump(settle);
        try
        {
            root.UpdateLayout();
            var width = (int)Math.Ceiling(root.ActualWidth * scale);
            var height = (int)Math.Ceiling(root.ActualHeight * scale);
            var bitmap = new RenderTargetBitmap(width, height, 96 * scale, 96 * scale, System.Windows.Media.PixelFormats.Pbgra32);
            bitmap.Render(root);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = File.Create(file);
            encoder.Save(stream);
        }
        finally
        {
            window.Close();
            Pump(50);
        }
    }

    private static void Pump(int milliseconds)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.ApplicationIdle)
        {
            Interval = TimeSpan.FromMilliseconds(milliseconds)
        };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            frame.Continue = false;
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    private static string? Value(string[] args, string name)
    {
        int index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }
}

internal interface IShotProvider
{
    IEnumerable<ShotRunner.ShotSpec> GetShots();
}

internal sealed class GalleryShots : IShotProvider
{
    public IEnumerable<ShotRunner.ShotSpec> GetShots() =>
    [
        new("gallery", 1280, 800, () => new CacheCleaner.Views.Dev.DesignGallery())
    ];
}
