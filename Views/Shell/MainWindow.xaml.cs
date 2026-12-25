using System.Diagnostics;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using CacheCleaner.Controls;
using CacheCleaner.Infrastructure;
using CacheCleaner.Presentation;
using CacheCleaner.Presentation.Dialogs;
using CacheCleaner.Presentation.Navigation;

namespace CacheCleaner.Views.Shell;

/// <summary>
/// 应用壳：顶栏、五项侧栏和内容纸。页面本身不在这里 new，全部经导航服务创建，
/// 外壳只负责把导航服务给出的视图放进内容纸，并在离开被拦截时提示原因。
/// </summary>
public sealed partial class MainWindow : Window
{
    private static readonly Dictionary<AppPage, string> NavIcons = new()
    {
        [AppPage.Clean] = Icons.Clean,
        [AppPage.SpaceAnalysis] = Icons.FolderOpen,
        [AppPage.Duplicates] = Icons.Duplicates,
        [AppPage.Growth] = Icons.Growth,
        [AppPage.Settings] = Icons.Settings
    };

    private readonly AppServices _services;
    private readonly Dictionary<AppPage, RadioButton> _items = [];
    private UIElement? _shown;
    private TextBlock? _placeholder;
    private bool _syncing;

    public MainWindow(AppServices services)
    {
        _services = services;
        InitializeComponent();
        SetResourceReference(StyleProperty, "Window.Base");
        SourceInitialized += (_, _) => WindowTheme.Attach(this);

        // 对话框都挂在本窗口下，关掉主窗口时不会留下孤儿对话框
        if (services.Dialogs is IOwnedDialogService owned) owned.Owner = this;

        BuildNavigation();
        LoadIllustration();
        ApplyIllustration(null, EventArgs.Empty);
        AppSettings.IllustrationChanged += ApplyIllustration;
        ThemeManager.Changed += ApplyIllustration;
        PreviewBadge.DataContext = services.Clean;
        services.Clean.PropertyChanged += OnSessionChanged;
        services.Navigation.Navigated += OnNavigated;
        services.Navigation.Blocked += OnBlocked;
        services.Toast.Shown += OnToast;
        Closed += OnClosed;
        UpdateDrive();
        Loaded += OnLoaded;
    }

    /// <summary>
    /// 原素材是圆角图标，四角是黑色；裁到圆角以内（左右各去 14%，上下各去 11%），避免黑角铺进窗口。
    /// </summary>
    private void LoadIllustration()
    {
        try
        {
            var source = new BitmapImage(new Uri("pack://application:,,,/Assets/theme-bg.png"));
            int x = (int)(source.PixelWidth * 0.14), y = (int)(source.PixelHeight * 0.11);
            int w = (int)(source.PixelWidth * 0.72), h = (int)(source.PixelHeight * 0.78);
            IllustrationImage.Source = new CroppedBitmap(source, new Int32Rect(x, y, w, h));
        }
        catch (Exception ex)
        {
            // 图缺失不是致命问题：内容纸退回纯色
            Debug.WriteLine($"插画加载失败: {ex.Message}");
            Illustration.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>
    /// 插画铺满整窗；顶栏 / 侧栏 / 内容纸改为半透明压在上面，浓度按主题取：
    /// 浅色下薄纱取窗口底色，深色下白蓝插画压得更淡、纱更厚，保证文字对比度。
    /// 关闭插画时把三块表面的本地画刷清掉，回到样式里的不透明底色。
    /// </summary>
    private void ApplyIllustration(object? sender, EventArgs e)
    {
        bool visible = AppSettings.ShowIllustration;
        Illustration.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        foreach (var surface in new Border[] { TopBar, SideNav, Sheet }) surface.ClearValue(BorderBackgroundProperty());

        if (!visible) return;
        bool dark = ThemeManager.IsDark;
        IllustrationImage.Opacity = dark ? 0.34 : IllustrationOpacity;
        var frame = FindResource("Brush.WindowBackground") as SolidColorBrush;
        var sheet = FindResource("Brush.Surface") as SolidColorBrush;
        if (frame is null || sheet is null) return;

        Color f = frame.Color, s = sheet.Color;
        byte a(byte alpha) => (byte)(dark ? Math.Min(255, alpha + 60) : alpha);
        Veil0.Color = Color.FromArgb(a(0x9E), f.R, f.G, f.B);
        Veil1.Color = Color.FromArgb(a(0x80), f.R, f.G, f.B);
        Veil2.Color = Color.FromArgb(a(0x52), f.R, f.G, f.B);
        Veil3.Color = Color.FromArgb(a(0x40), f.R, f.G, f.B);

        TopBar.Background = new SolidColorBrush(Color.FromArgb(a(0xA8), f.R, f.G, f.B));
        SideNav.Background = new SolidColorBrush(Color.FromArgb(a(0x80), f.R, f.G, f.B));
        Sheet.Background = new SolidColorBrush(Color.FromArgb(a(0xD8), s.R, s.G, s.B));
    }

    private static DependencyProperty BorderBackgroundProperty() => Border.BackgroundProperty;

    /// <summary>浅色主题下插画的浓度（0–1）。想更醒目就调大，嫌干扰列表就调小。</summary>
    private const double IllustrationOpacity = 0.62;

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        INavigationService navigation = _services.Navigation;
        // 起始页就是当前页，普通导航会直接返回；具体的导航服务能强制建出这一页
        bool opened = navigation is NavigationService real
            ? await real.OpenAsync(navigation.Current)
            : await navigation.NavigateAsync(navigation.Current);
        if (!opened) SyncSelection();
    }

    private void BuildNavigation()
    {
        var style = (Style)Application.Current.FindResource("Nav.Item");
        foreach (var meta in PageCatalog.All)
        {
            var item = new RadioButton
            {
                Style = style,
                GroupName = "shell",
                Tag = NavIcons[meta.Key],          // 模板把 Tag 当图标字形显示
                CommandParameter = meta.Key,      // 页面键放这里，Tag 不能再放枚举（会用图标字体渲染成豆腐块）
                Content = meta.Title
            };
            AutomationProperties.SetName(item, meta.Title);
            item.Checked += OnNavItemChecked;
            NavPanel.Children.Add(item);
            _items[meta.Key] = item;
        }
        VersionText.Text = "v" + (typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "");
    }

    private async void OnNavItemChecked(object sender, RoutedEventArgs e)
    {
        if (_syncing || sender is not RadioButton { CommandParameter: AppPage page }) return;
        if (!await _services.Navigation.NavigateAsync(page)) SyncSelection();
    }

    private void OnNavigated(object? sender, AppPage page)
    {
        Show(_services.ResolveView?.Invoke(page));
        SyncSelection();
    }

    private void OnBlocked(object? sender, NavigationBlockedEventArgs e)
    {
        // 原因是空的表示用户自己取消了离开，不用再提示
        if (e.Reason is { } reason) Toast.Show(Sheet, reason, 5);
        SyncSelection();
    }

    private void OnToast(object? sender, ToastMessage message) => Toast.Show(Sheet, message.Text);

    private void OnSessionChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(CleanSession.Drive)) return;
        if (Dispatcher.CheckAccess()) UpdateDrive();
        else Dispatcher.BeginInvoke(UpdateDrive);
    }

    private void SyncSelection()
    {
        AppPage current = _services.Navigation.Current;
        _syncing = true;
        foreach (var (page, item) in _items) item.IsChecked = page == current;
        _syncing = false;
    }

    private void Show(UIElement? view)
    {
        if (ReferenceEquals(view, _shown)) return;
        _shown = view;
        if (view is null && _placeholder is null)
        {
            _placeholder = new TextBlock
            {
                Text = "这个页面还没有实现",
                Style = (Style)Application.Current.FindResource("TextBlock.Caption"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
        }
        Host.Content = view ?? _placeholder;
    }

    private void UpdateDrive()
    {
        string root = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.System)) ?? "";
        string label = root.TrimEnd(Path.DirectorySeparatorChar) + " 盘";
        DriveSnapshot? drive = _services.Clean.Drive;
        DriveText.Text = drive is null ? label : $"{label} · {SizeFormat.Adaptive(drive.FreeBytes)} 可用";
    }

    private void OnAbout(object sender, RoutedEventArgs e) => _services.Dialogs.ShowAbout();

    private void OnClosed(object? sender, EventArgs e)
    {
        // 测试会拿同一组服务反复建窗关窗，事件必须退订干净
        _services.Clean.PropertyChanged -= OnSessionChanged;
        _services.Navigation.Navigated -= OnNavigated;
        _services.Navigation.Blocked -= OnBlocked;
        _services.Toast.Shown -= OnToast;
    }
}
