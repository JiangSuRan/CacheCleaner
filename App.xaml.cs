using System.Reflection;
using System.Windows;
using CacheCleaner.Infrastructure;
using CacheCleaner.Presentation;
using CacheCleaner.Presentation.Dialogs;
using CacheCleaner.Presentation.Navigation;

namespace CacheCleaner;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        AppSettings.Load();
        ThemeManager.Initialize();

        string[] args = e.Args;
        if (args.Length > 0 && args[0] == "--smoke")
        {
            // 发布产物自检：离屏建出全部页面，不扫描、不清理、不保存设置
            int code = SmokeCheck.Run(args.Length > 1 ? args[1] : Path.Combine(Path.GetTempPath(), "cachecleaner-smoke"));
            Shutdown(code);
            return;
        }

        if (args.Contains("--gallery"))
        {
            new Views.Dev.DesignGallery().Show();
            return;
        }

        // 回归测试与截图夹具同样用 new App() 起宿主并带自己的开关，这时不建主窗口
        if (args.Length > 0) return;

        AppServices services = Compose();
        var window = new Views.Shell.MainWindow(services);
        window.Closing += (_, _) => AppSettings.Persist();
        window.Show();
        MainWindow = window;
    }

    /// <summary>把清理会话、对话框、导航和提示接起来；页面在这里创建，外壳只拿视图去显示。</summary>
    private static AppServices Compose()
    {
        Assembly assembly = typeof(App).Assembly;
        var pages = PageCatalog.FindPages(assembly);
        var views = new Dictionary<AppPage, UIElement>();
        AppServices services = null!;
        var navigation = new NavigationService(AppPage.Clean, key =>
        {
            var page = PageCatalog.Create(pages[key], services);
            views[key] = page.View;
            return page.ViewModel;
        });
        var session = new CleanSession();
        IDialogService dialogs = PageCatalog.CreateDialogService(assembly);
        SessionDialogs.Attach(session, dialogs);
        services = new AppServices(session, dialogs, navigation, new ToastService())
        {
            ResolveView = key => views.GetValueOrDefault(key)
        };
        return services;
    }
}
