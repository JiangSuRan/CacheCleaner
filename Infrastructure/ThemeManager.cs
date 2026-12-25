using System.Windows;
using Microsoft.Win32;

namespace CacheCleaner.Infrastructure;

internal enum AppTheme
{
    Light,
    Dark,
    System
}

internal static class ThemeManager
{
    private const string PersonalizeKey = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    private static ResourceDictionary? _light;
    private static ResourceDictionary? _dark;

    public static AppTheme Mode { get; private set; } = AppTheme.Light;
    public static bool IsDark { get; private set; }

    public static event EventHandler? Changed;

    public static void Initialize()
    {
        Mode = AppSettings.Theme switch
        {
            "Dark" => AppTheme.Dark,
            "System" => AppTheme.System,
            _ => AppTheme.Light
        };
        Apply(IsSystemDark());
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
    }

    public static void SetMode(AppTheme mode)
    {
        Mode = mode;
        AppSettings.Theme = mode.ToString();
        AppSettings.Persist();
        Apply(IsSystemDark());
    }

    internal static void Apply(bool dark)
    {
        IsDark = dark;
        var dictionaries = Application.Current.Resources.MergedDictionaries;
        var tokens = dark ? Dark() : Light();
        if (dictionaries.Count == 0 || ReferenceEquals(dictionaries[0], tokens)) return;
        dictionaries.RemoveAt(0);
        dictionaries.Insert(0, tokens);
        Changed?.Invoke(null, EventArgs.Empty);
    }

    // 带程序集名的 pack URI：从其它入口程序集（如测试夹具）加载时也能定位到主程序集内的资源
    private static ResourceDictionary Light() =>
        _light ??= new ResourceDictionary { Source = new Uri($"/{AssemblyName};component/Themes/Tokens.Light.xaml", UriKind.Relative) };

    private static ResourceDictionary Dark() =>
        _dark ??= new ResourceDictionary { Source = new Uri($"/{AssemblyName};component/Themes/Tokens.Dark.xaml", UriKind.Relative) };

    private static string AssemblyName => typeof(ThemeManager).Assembly.GetName().Name!;

    private static bool IsSystemDark()
    {
        try
        {
            return Registry.GetValue(PersonalizeKey, "AppsUseLightTheme", 1) is int value && value == 0;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
        catch (ObjectDisposedException) { return false; }
    }

    private static void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (Mode != AppTheme.System
            || e.Category is not (UserPreferenceCategory.General or UserPreferenceCategory.Color))
            return;
        Application.Current.Dispatcher.BeginInvoke(() =>
        {
            var dark = IsSystemDark();
            if (dark != IsDark) Apply(dark);
        });
    }
}
