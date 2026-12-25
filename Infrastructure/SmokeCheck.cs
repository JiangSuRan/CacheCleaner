using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CacheCleaner.Presentation;
using CacheCleaner.Presentation.Dialogs;
using CacheCleaner.Presentation.Navigation;

namespace CacheCleaner.Infrastructure;

/// <summary>
/// 发布产物自检：<c>CacheCleaner.exe --smoke &lt;输出目录&gt;</c>。离屏建出每个页面与主窗口并逐个截图，
/// 报告和截图写进输出目录，全部通过时进程退出码为 0。
/// 全程不扫描、不清理、不保存设置，桌面上不出现任何窗口。
/// </summary>
internal static class SmokeCheck
{
    private const double OffScreen = -32000;
    /// <summary>GetAwarenessFromDpiAwarenessContext 的返回值：每显示器 V2。</summary>
    private const int AwarenessPerMonitorV2 = 3;

    public static int Run(string outputDirectory)
    {
        Directory.CreateDirectory(outputDirectory);
        var app = System.Windows.Application.Current;
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var errors = new List<Exception>();
        app.Dispatcher.UnhandledException += (_, e) => { errors.Add(e.Exception); e.Handled = true; };
        Assembly assembly = typeof(SmokeCheck).Assembly;

        var report = new List<string>();
        int failures = 0;
        void Line(string text) => report.Add(text);
        void Check(bool ok, string description)
        {
            if (!ok) failures++;
            Line((ok ? "PASS " : "FAIL ") + description);
        }

        try
        {
            string version = (assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                ?? assembly.GetName().Version?.ToString() ?? "?").Split('+')[0];
            Line($"CacheCleaner {version}，{RuntimeInformation.FrameworkDescription}，" +
                $"{(Environment.Is64BitProcess ? "64" : "32")} 位进程，管理员={IsAdministrator()}");

            IntPtr context = GetThreadDpiAwarenessContext();
            Line($"DPI 感知上下文 {context}（{Describe(context)}），系统 DPI {GetDpiForSystem()}");
            // 清单申请的是 V2，但会话/兼容层可能只批到 PerMonitor：只影响高分屏缩放细节，不影响能否使用，不当发版闸门
            Line(GetAwarenessFromDpiAwarenessContext(context) == AwarenessPerMonitorV2
                ? "PASS DPI 感知是每显示器 V2"
                : $"WARN DPI 感知只到 {Describe(context)}（清单申请 V2，未被本会话批准）");

            int broken = 0;
            foreach (bool dark in new[] { false, true })
            {
                ThemeManager.Apply(dark);
                Pump(150);
                var bad = new List<string>();
                int realized = Realize(app.Resources, "app", bad);
                broken += bad.Count;
                Line($"{(dark ? "深色" : "浅色")}主题：{realized} 个资源键逐个取值，{bad.Count} 个失效");
                foreach (string item in bad.Take(5)) Line("  " + item);
            }
            Check(broken == 0, "两套主题下设计系统的资源键都能取值");

            int agentRules = AgentCatalog.CompileRules().Count();
            int artifacts = ProjectRegistry.All.Sum(type => type.Artifacts.Count);
            Line($"规则 {CleaningRules.All.Count} 条，Agent 目录 {AgentCatalog.All.Count} 个 / 编译 {agentRules} 条，项目产物 {artifacts} 项");
            Check(CleaningRules.All.Count >= 150 && AgentCatalog.All.Count >= 18 && artifacts >= 26, "内嵌规则、Agent 目录与项目产物都能加载");

            var pages = PageCatalog.FindPages(assembly);
            var missing = PageCatalog.All.Where(meta => !pages.ContainsKey(meta.Key)).Select(meta => meta.Title).ToList();
            Check(missing.Count == 0, "五个页面都已实现" + (missing.Count == 0 ? "" : "（缺：" + string.Join("、", missing) + "）"));

            AppServices services = null!;
            var navigation = new NavigationService(AppPage.Clean, key => PageCatalog.Create(pages[key], services).View);
            services = new AppServices(new CleanSession(), PageCatalog.CreateDialogService(assembly), navigation, new ToastService());

            foreach (bool dark in new[] { false, true })
            {
                ThemeManager.Apply(dark);
                string theme = dark ? "dark" : "light";
                foreach (var (page, type) in pages)
                {
                    string label = $"页面 {page}（{type.Name}）{(dark ? "深色" : "浅色")}下";
                    Window window;
                    try
                    {
                        window = Show(PageCatalog.Create(type, services).View);
                    }
                    catch (Exception ex)
                    {
                        Check(false, $"{label}无法打开：{ex.GetType().Name}: {ex.Message}");
                        continue;
                    }
                    try
                    {
                        int colors = Capture(window, Path.Combine(outputDirectory, $"smoke-{page}-{theme}.png"));
                        Check(colors > 1, $"{label}离屏加载并截图（{colors} 种颜色）");
                    }
                    catch (Exception ex)
                    {
                        Check(false, $"{label}截图失败：{ex.GetType().Name}: {ex.Message}");
                    }
                    finally { window.Close(); }
                }
                Pump(200);
            }

            var shells = assembly.GetTypes().Where(type => !type.IsAbstract && type.IsSubclassOf(typeof(Window))
                && type.GetConstructor([typeof(AppServices)]) is not null).ToList();
            Check(shells.Count > 0, "主窗口类型存在（构造函数接收 AppServices）");
            foreach (bool dark in new[] { false, true })
            {
                ThemeManager.Apply(dark);
                foreach (var type in shells)
                {
                    string label = $"主窗口 {type.Name} {(dark ? "深色" : "浅色")}下";
                    Window shell;
                    try
                    {
                        shell = (Window)Activator.CreateInstance(type, services)!;
                        shell.WindowStartupLocation = WindowStartupLocation.Manual;
                        shell.ShowActivated = false;
                        shell.ShowInTaskbar = false;
                        shell.Left = OffScreen;
                        shell.Top = OffScreen;
                        shell.Show();
                        Pump(400);
                    }
                    catch (Exception ex)
                    {
                        Check(false, $"{label}无法打开：{ex.GetType().Name}: {ex.Message}");
                        continue;
                    }
                    try
                    {
                        int colors = Capture(shell, Path.Combine(outputDirectory, $"smoke-shell-{(dark ? "dark" : "light")}.png"));
                        var root = (FrameworkElement)shell.Content;
                        Line($"主窗口 {root.ActualWidth:F0}×{root.ActualHeight:F0}，窗口 DPI {VisualTreeHelper.GetDpi(root).PixelsPerInchX:F0}");
                        Check(colors > 1, $"{label}离屏加载并截图（{colors} 种颜色）");
                        int walked = WalkFocus(shell, errors);
                        Check(walked > 0, $"{label}逐个控件走键盘焦点触发器（{walked} 个）");
                    }
                    catch (Exception ex)
                    {
                        Check(false, $"{label}截图失败：{ex.GetType().Name}: {ex.Message}");
                    }
                    finally { shell.Close(); }
                    Pump(200);
                }
            }

            foreach (Exception error in errors.Take(3)) Line("ERROR " + error.GetType().Name + ": " + error.Message);
            Check(errors.Count == 0, "全程没有未处理的界面线程异常");
        }
        catch (Exception ex)
        {
            Check(false, "自检中断：" + ex);
        }

        Line(failures == 0 ? "SMOKE_OK" : $"SMOKE_FAILED {failures}");
        File.WriteAllLines(Path.Combine(outputDirectory, "smoke-report.txt"), report);
        try { Console.Out.Write(string.Join(Environment.NewLine, report) + Environment.NewLine); }
        catch (IOException) { }
        return failures == 0 ? 0 : 1;
    }

    /// <summary>渲染成 PNG 并返回采样到的不同颜色数：整页只有一个颜色说明内容没有出来。</summary>
    private static int Capture(Window window, string path)
    {
        var root = (FrameworkElement)window.Content;
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth), (int)Math.Ceiling(root.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(root);
        int stride = bitmap.PixelWidth * 4;
        var pixels = new byte[stride * bitmap.PixelHeight];
        bitmap.CopyPixels(pixels, stride, 0);
        var colors = new HashSet<int>();
        for (int i = 0; i < pixels.Length; i += 4 * 97) colors.Add(BitConverter.ToInt32(pixels, i));

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
        return colors.Count;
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

    private static Window Show(UIElement content)
    {
        var host = new Border { Child = content };
        host.SetResourceReference(Border.BackgroundProperty, "Brush.WindowBackground");
        var window = new Window
        {
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = OffScreen,
            Top = OffScreen,
            Width = 1024,
            Height = 680,
            Content = host
        };
        window.Show();
        Pump(250);
        return window;
    }

    // 句柄是不透明值（V2 实测为 0x22），不能拿 DPI_AWARENESS_CONTEXT_* 的 -1…-5 常量去比，要问系统
    private static string Describe(IntPtr context) => GetAwarenessFromDpiAwarenessContext(context) switch
    {
        0 => "Unaware",
        1 => "SystemAware",
        2 => "PerMonitor",
        3 => "PerMonitorV2",
        4 => "UnawareGdiScaled",
        var other => "Awareness" + other
    };

    /// <summary>
    /// 逐个把键盘焦点交给窗口里的可聚焦元素。真实启动时窗口一激活，焦点就落在第一个控件上，
    /// 键盘焦点触发器随之生效；离屏窗口从不激活，这条路径必须在这里显式走到，否则焦点样式里的
    /// 资源类型错误只有用户双击快捷方式时才会暴露。
    /// </summary>
    private static int WalkFocus(Window window, List<Exception> errors)
    {
        int focused = 0;
        var root = (FrameworkElement)window.Content;
        foreach (var element in Descendants(root).OfType<UIElement>().Where(item => item.Focusable && item.IsEnabled && item.IsVisible).ToList())
        {
            try
            {
                if (element is FrameworkElement fe && !fe.IsLoaded) continue;
                element.Focus();
                Pump(15);
                focused++;
            }
            catch (Exception ex) { errors.Add(ex); }
        }
        Keyboard.ClearFocus();
        Pump(15);
        return focused;
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        yield return root;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var child in Descendants(VisualTreeHelper.GetChild(root, i))) yield return child;
    }

    private static bool IsAdministrator()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch (Exception) { return false; }
    }

    private static void Pump(int milliseconds)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetThreadDpiAwarenessContext();

    [DllImport("user32.dll")]
    private static extern int GetAwarenessFromDpiAwarenessContext(IntPtr value);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForSystem();
}
