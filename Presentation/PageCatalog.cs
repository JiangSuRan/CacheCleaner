using System.Reflection;
using System.Windows;
using CacheCleaner.Presentation.Dialogs;
using CacheCleaner.Presentation.Navigation;

namespace CacheCleaner.Presentation;

/// <summary>每个页面构造时拿到的共享服务。</summary>
public sealed record AppServices(CleanSession Clean, IDialogService Dialogs, INavigationService Navigation, IToastService Toast)
{
    /// <summary>取某个页面当前的视图元素供外壳显示；页面还没创建时为 null（测试里可以不提供）。</summary>
    public Func<AppPage, UIElement?>? ResolveView { get; init; }
}

/// <summary>导航项元数据，以及按特性发现页面与对话框实现的入口。</summary>
public static class PageCatalog
{
    public static readonly IReadOnlyList<PageMeta> All =
    [
        new(AppPage.Clean, "清理"),
        new(AppPage.SpaceAnalysis, "空间分析"),
        new(AppPage.Duplicates, "重复文件"),
        new(AppPage.Growth, "增长诊断"),
        new(AppPage.Settings, "设置")
    ];

    public static PageMeta Meta(AppPage page) => All.First(m => m.Key == page);

    /// <summary>找出程序集里带 [AppPage] 的页面视图类型；某个页面还没有实现时结果里就没有它的键。</summary>
    public static IReadOnlyDictionary<AppPage, Type> FindPages(Assembly assembly)
    {
        var found = new Dictionary<AppPage, Type>();
        foreach (var type in assembly.GetTypes())
        {
            if (type.IsAbstract || !typeof(IAppPage).IsAssignableFrom(type)) continue;
            var attribute = type.GetCustomAttribute<AppPageAttribute>();
            if (attribute is null)
                throw new InvalidOperationException($"{type.FullName} 实现了 IAppPage，但缺少 [AppPage]");
            if (found.TryGetValue(attribute.Page, out var existing))
                throw new InvalidOperationException($"页面 {attribute.Page} 被重复实现：{existing.Name} 与 {type.Name}");
            found[attribute.Page] = type;
        }
        return found;
    }

    public static IAppPage Create(Type pageType, AppServices services) =>
        (IAppPage)(Activator.CreateInstance(pageType, services)
            ?? throw new InvalidOperationException($"无法创建页面 {pageType.Name}"));

    /// <summary>程序集里第一个真实的 IDialogService 实现（替身 NullDialogService 不算）；没有则返回替身。</summary>
    public static IDialogService CreateDialogService(Assembly assembly)
    {
        var type = assembly.GetTypes().FirstOrDefault(t =>
            !t.IsAbstract && !t.IsInterface && t != typeof(NullDialogService) && typeof(IDialogService).IsAssignableFrom(t));
        return type is null ? new NullDialogService() : (IDialogService)Activator.CreateInstance(type)!;
    }
}
