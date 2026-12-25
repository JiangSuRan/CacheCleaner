using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CacheCleaner.Infrastructure;
using CacheCleaner.Presentation;
using CacheCleaner.Presentation.Dialogs;
using CacheCleaner.Presentation.Navigation;
using CacheCleaner.Views.Dev;

/// <summary>
/// 主题切换压力测试：在真实 WPF 线程上，让引用设计系统的内容存活期间反复切换浅/深色，
/// 其间新建、关闭并回收内容，断言不抛异常、资源引用随主题刷新。
/// </summary>
internal sealed class ThemeSuite : ITestSuite
{
    private const double OffScreen = -32000;

    public string Key => "theme";

    public int Run(string[] args)
    {
        var app = new CacheCleaner.App();
        app.InitializeComponent();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;

        var errors = new List<Exception>();
        app.Dispatcher.UnhandledException += (_, e) => { errors.Add(e.Exception); e.Handled = true; };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => { if (e.ExceptionObject is Exception ex) errors.Add(ex); };

        ThemeManager.Apply(false);

        // 设计系统的键是按键延迟加载的，没被请求过的键出了问题平时不会暴露。
        // 必须在创建页面之前逐个取值：坏键才能按名字报出来，而不是在某个构造函数里把套件带崩
        var broken = new List<string>();
        int realizedLight = RealizeAll(app, dark: false, broken);
        int realizedDark = RealizeAll(app, dark: true, broken);
        foreach (var item in broken.Take(8)) Console.WriteLine("BROKEN " + item);
        Check.Equal(0, broken.Count, $"两套主题下设计系统的全部资源键都能取值并展开（浅色 {realizedLight} 次，深色 {realizedDark} 次）");
        Check.Equal(realizedLight, realizedDark, "两套主题下设计系统的资源键数量一致");

        bool hasRealDialogs = typeof(CacheCleaner.App).Assembly.GetTypes().Any(type => type.IsClass && !type.IsAbstract
            && type != typeof(NullDialogService) && typeof(IDialogService).IsAssignableFrom(type));
        var dialogService = PageCatalog.CreateDialogService(typeof(CacheCleaner.App).Assembly);
        Check.True((dialogService is NullDialogService) != hasRealDialogs, "对话框服务：有真实实现时返回真实实现，否则返回替身");
        ThemeManager.Apply(false);
        Pump(200);

        // 五种存活窗口：画廊用满全部控件字典，壳与清理页是设计样例，
        // 再加套了 Window.Base 的窗口与 DialogWindow，覆盖窗口样式字典
        var services = new AppServices(new CleanSession(), new NullDialogService(),
            new NavigationService(AppPage.Clean, _ => null), new ToastService());
        var live = new List<Window>
        {
            Show(new DesignGalleryContent()),
            Show(new AppShellSample()),
            Show(new CleanPageSample()),
            Styled(Show(new CleanPageSample())),
            Dialog()
        };
        // 画廊窗口自己带降级兜底：加载失败时只剩占位说明而不抛异常，必须看内容才知道成败
        var gallery = Show(new DesignGallery());
        live.Add(gallery);
        Check.True(gallery.Content is DesignGalleryContent, "设计系统画廊窗口加载的是主体内容，不是降级占位");
        // 已实现的页面与主窗口不需要在这里登记：按 [AppPage] 与构造签名自动发现
        live.AddRange(Contents(services).Skip(3).Select(content => Show(content)));
        foreach (var type in ServiceWindows())
            live.Add(Show((Window)Activator.CreateInstance(type, services)!));
        var host = (Border)live[1].Content;
        var lightStart = ((SolidColorBrush)host.Background).Color;
        Check.Equal(lightStart, Token(app, "Brush.WindowBackground"), "切换前存活窗口的背景等于当前主题 token");

        // 页面自带的资源字典同样逐个取值；两套主题各查一遍
        var fixture = Show(new FixturePage());
        live.Add(fixture);
        int pageKeys = 0;
        var selectedCaptions = new List<(string Theme, string Text, bool SameColor, double Contrast)>();
        foreach (bool dark in new[] { false, true })
        {
            ThemeManager.Apply(dark);
            Pump(200);
            foreach (var window in live)
            {
                pageKeys += Realize(window.Resources, window.GetType().Name, broken);
                if (window.Content is DependencyObject content) pageKeys += RealizeTree(content, broken);
                selectedCaptions.AddRange(SelectedCaptions(window, dark));
            }
        }
        foreach (var item in broken.Take(8)) Console.WriteLine("BROKEN " + item);
        Check.Equal(0, broken.Count, $"两套主题下页面自带的全部资源键都能取值并展开（{pageKeys} 次）");
        Check.True(pageKeys >= 2, "页面自带的资源键确实被遍历到（夹具页两套主题各 1 次）");
        foreach (var item in selectedCaptions.Where(item => !item.SameColor || item.Contrast < 3).Take(8))
            Console.WriteLine($"LOWCONTRAST {item.Theme} 「{item.Text}」 同色={item.SameColor} 对比度={item.Contrast:F1}");
        foreach (var item in selectedCaptions)
            Console.WriteLine($"CAPTION {item.Theme} 「{item.Text}」 对比度={item.Contrast:F2}");
        Check.True(selectedCaptions.Count >= 2, $"设计样例里有选中行，说明文字被量到了（{selectedCaptions.Count} 处）");
        Check.True(selectedCaptions.All(item => item.SameColor), "两套主题下选中行的说明文字与未选中行同色");
        Check.True(selectedCaptions.All(item => item.Contrast >= 3),
            $"两套主题下选中行的说明文字与行底对比度都不低于 3（最低 {selectedCaptions.Select(item => item.Contrast).Min():F1}）");
        ThemeManager.Apply(false);
        Pump(200);
        Check.Equal(lightStart, ((SolidColorBrush)host.Background).Color, "遍历资源键后存活窗口的背景不变");

        var seen = new List<System.Windows.Media.Color> { lightStart };
        int created = 0;
        for (int round = 0; round < 8; round++)
        {
            bool dark = round % 2 == 0;
            ThemeManager.Apply(dark);
            Pump(350);

            var background = ((SolidColorBrush)host.Background).Color;
            seen.Add(background);
            Check.Equal(Token(app, "Brush.WindowBackground"), background, $"第 {round + 1} 轮切到{(dark ? "深色" : "浅色")}后存活窗口背景跟随");

            // 回收已关闭窗口留下的资源，再在切换后的字典上新建内容
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Pump(100);

            foreach (var content in Contents(services))
            {
                var window = Show(content);
                var fresh = (Border)window.Content;
                Check.Equal(Token(app, "Brush.WindowBackground"), ((SolidColorBrush)fresh.Background).Color,
                    $"切换后新建的 {content.GetType().Name} 背景正确");
                window.Close();
                created++;
            }
            Styled(Show(new CleanPageSample())).Close();
            Dialog().Close();
            Pump(150);
        }

        foreach (var window in live) window.Close();
        Pump(200);

        foreach (var error in errors.Take(3))
            Console.WriteLine("ERROR " + error.GetType().Name + ": " + error.Message + "\n" + error.StackTrace);

        Check.Equal(0, errors.Count, $"8 轮切换、{created + 16} 个新建内容（含窗口样式与对话框）期间无异常");
        Check.True(seen.Distinct().Count() == 2, "存活窗口的背景在两种主题色之间来回切换");
        Check.Equal(lightStart, seen[^1], "切回浅色后背景与起始一致");

        app.Shutdown();
        Console.WriteLine($"THEME_OK rounds=8 created={created} windows={live.Count}");
        return 0;
    }

    private static System.Windows.Media.Color Token(System.Windows.Application app, string key) =>
        ((SolidColorBrush)app.Resources[key]).Color;

    /// <summary>三份设计样例，加上程序集里全部已实现的页面（[AppPage]）。</summary>
    private static IReadOnlyList<FrameworkElement> Contents(AppServices services) =>
    [
        new DesignGalleryContent(),
        new AppShellSample(),
        new CleanPageSample(),
        .. PageCatalog.FindPages(typeof(CacheCleaner.App).Assembly).Values
            .Select(type => (FrameworkElement)PageCatalog.Create(type, services).View)
    ];

    private static IEnumerable<Type> ServiceWindows() =>
        typeof(CacheCleaner.App).Assembly.GetTypes().Where(type => !type.IsAbstract && type.IsSubclassOf(typeof(Window))
            && type.GetConstructor([typeof(AppServices)]) is not null);

    private static int RealizeAll(System.Windows.Application app, bool dark, List<string> broken)
    {
        ThemeManager.Apply(dark);
        Pump(200);
        return Realize(app.Resources, "app", broken);
    }

    private static int Realize(ResourceDictionary dictionary, string scope, List<string> broken)
    {
        int count = 0;
        foreach (var merged in dictionary.MergedDictionaries) count += Realize(merged, scope, broken);
        foreach (object key in dictionary.Keys.Cast<object>().ToList())
        {
            try
            {
                var value = dictionary[key];
                switch (value)
                {
                    case Style style:
                        foreach (var setter in style.Setters) _ = setter;
                        foreach (var trigger in style.Triggers) _ = trigger;
                        break;
                    case FrameworkTemplate template:
                        _ = template.LoadContent();
                        break;
                }
                count++;
            }
            catch (Exception ex) { broken.Add($"{scope}:{key}: {ex.GetType().Name}: {ex.Message}"); }
        }
        return count;
    }

    /// <summary>
    /// 列表选中态只升级主文字（半粗、升为主色），行内自带颜色的说明文字必须保持原色；
    /// 前景属性对了还不够，渲染出来与行底看不清一样是缺陷，所以量实际像素的对比度。
    /// </summary>
    private static List<(string Theme, string Text, bool SameColor, double Contrast)> SelectedCaptions(Window window, bool dark)
    {
        var found = new List<(string, string, bool, double)>();
        if (System.Windows.Application.Current.TryFindResource("TextBlock.Caption") is not Style caption
            || window.Content is not FrameworkElement root)
            return found;
        var picked = new List<TextBlock>();
        TextBlock? reference = null;
        foreach (var text in Visuals<TextBlock>(window))
        {
            // 只看颜色完全由样式决定的说明文字，页面自己染过色的不在此列
            if (!ReferenceEquals(text.Style, caption) || text.ReadLocalValue(TextBlock.ForegroundProperty) != DependencyProperty.UnsetValue
                || Nearest<ListBoxItem>(text) is not { } row) continue;
            if (row.IsSelected) picked.Add(text);
            else if (row.IsEnabled) reference ??= text;
        }
        if (reference is null) return found;
        string theme = dark ? "深色" : "浅色";
        foreach (var text in picked)
        {
            // 被滚动裁掉的文字渲染不出来，量到的是别处的像素
            var bounds = text.TransformToAncestor(root).TransformBounds(new Rect(text.RenderSize));
            if (bounds.Top < 0 || bounds.Bottom > root.ActualHeight || bounds.Left < 0 || bounds.Right > root.ActualWidth
                || bounds.Width < 20 || bounds.Height < 8)
                continue;
            found.Add((theme, text.Text, reference.Foreground.ToString() == text.Foreground.ToString(), InkContrast(root, bounds)));
        }
        return found;
    }

    /// <summary>
    /// 放大三倍渲染后取指定范围内的行底与墨色，按 WCAG 相对亮度算对比度；
    /// 原尺寸下 12px 的笔画由抗锯齿混色而成，最深像素到不了真实墨色。
    /// </summary>
    private static double InkContrast(FrameworkElement root, Rect bounds)
    {
        const int zoom = 3;
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth) * zoom, (int)Math.Ceiling(root.ActualHeight) * zoom,
            96 * zoom, 96 * zoom, PixelFormats.Pbgra32);
        bitmap.Render(root);
        var region = new Int32Rect((int)(bounds.Left * zoom), (int)(bounds.Top * zoom),
            (int)(bounds.Width * zoom), (int)(bounds.Height * zoom));
        var pixels = new byte[region.Width * region.Height * 4];
        bitmap.CopyPixels(region, pixels, region.Width * 4, 0);

        var counts = new int[65];
        var levels = new List<double>(pixels.Length / 4);
        for (int i = 0; i < pixels.Length; i += 4)
        {
            double level = Luma(pixels[i + 2], pixels[i + 1], pixels[i]);
            counts[(int)Math.Round(level * 64)]++;
            levels.Add(level);
        }
        double background = counts.Select((count, index) => (count, index)).Max().index / 64.0;
        double ink = levels.OrderBy(level => Math.Abs(background - level)).Last();
        return (Math.Max(ink, background) + 0.05) / (Math.Min(ink, background) + 0.05);
    }

    private static double Luma(byte blue, byte green, byte red)
    {
        static double Linear(byte value) => value / 255.0 <= 0.03928 ? value / 255.0 / 12.92 : Math.Pow((value / 255.0 + 0.055) / 1.055, 2.4);
        return 0.2126 * Linear(red) + 0.7152 * Linear(green) + 0.0722 * Linear(blue);
    }

    // 走可视树而不走逻辑树：数据模板生成的行不在逻辑树里
    private static IEnumerable<T> Visuals<T>(DependencyObject node) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(node);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(node, i);
            if (child is T match) yield return match;
            foreach (var nested in Visuals<T>(child)) yield return nested;
        }
    }

    private static T? Nearest<T>(DependencyObject node) where T : DependencyObject
    {
        for (DependencyObject? current = node; current is not null; current = VisualTreeHelper.GetParent(current))
            if (current is T match) return match;
        return null;
    }

    private static int RealizeTree(DependencyObject? node, List<string> broken)
    {
        if (node is null) return 0;
        int count = node is FrameworkElement element ? Realize(element.Resources, element.GetType().Name, broken) : 0;
        if (node is Visual)
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
                count += RealizeTree(VisualTreeHelper.GetChild(node, i), broken);
        return count;
    }

    private static Window Styled(Window window)
    {
        window.SetResourceReference(FrameworkElement.StyleProperty, "Window.Base");
        return window;
    }

    private static Window Dialog()
    {
        var dialog = new CacheCleaner.Controls.DialogWindow
        {
            Width = 400,
            Height = 240,
            ShowActivated = false,
            Left = OffScreen,
            Top = OffScreen,
            Content = new CleanPageSample()
        };
        dialog.WindowStartupLocation = WindowStartupLocation.Manual;
        dialog.Show();
        Pump(150);
        return dialog;
    }

    private static Window Show(FrameworkElement content)
    {
        var host = new Border { Child = content };
        host.SetResourceReference(Border.BackgroundProperty, "Brush.WindowBackground");
        return Show(new Window
        {
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Width = 1024,
            Height = 680,
            Content = host
        });
    }

    private static Window Show(Window window)
    {
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.ShowActivated = false;
        window.ShowInTaskbar = false;
        window.Left = OffScreen;
        window.Top = OffScreen;
        window.Show();
        Pump(150);
        return window;
    }

    private static void Pump(int milliseconds)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    /// <summary>只在测试程序集里的页面：自带一份资源，验证页面自带的键确实会被遍历。</summary>
    public sealed class FixturePage : System.Windows.Controls.UserControl, IAppPage
    {
        public FixturePage() => Resources["Fixture.Brush"] = new SolidColorBrush(Colors.Red);

        public object ViewModel { get; } = new object();

        public UIElement View => this;
    }
}
