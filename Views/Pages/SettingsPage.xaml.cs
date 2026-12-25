using System.Windows;
using System.Windows.Controls;
using CacheCleaner.Presentation;
using CacheCleaner.Presentation.Navigation;
using CacheCleaner.Presentation.Settings;

namespace CacheCleaner.Views;

[AppPage(AppPage.Settings)]
public partial class SettingsPage : UserControl, IAppPage
{
    private bool _themeReady;

    public SettingsPage(AppServices services)
    {
        Model = new SettingsPageModel(services);
        InitializeComponent();
        DataContext = Model;
        ThemeList.SelectedIndex = Model.ThemeIndex;
        _themeReady = true;
        IsVisibleChanged += OnIsVisibleChanged;
    }

    internal SettingsPageModel Model { get; }

    public object ViewModel => Model;
    public UIElement View => this;

    private void OnThemeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_themeReady) Model.SetTheme(ThemeList.SelectedIndex);
    }

    // 外壳复用页面实例时，回来这里要看到别处已经保存的改动。
    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible && !Model.IsDirty) Model.Reload();
    }
}
