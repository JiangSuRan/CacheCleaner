using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace CacheCleaner.Infrastructure;

/// <summary>
/// 让原生窗口标题栏跟随浅色/深色主题：DWM immersive dark mode。
/// 用法：窗口 SourceInitialized 后调用 <see cref="Attach"/>（DialogWindow 已内置），
/// 之后由 ThemeManager.Changed 自动刷新。只改标题栏明暗，不动布局。
/// </summary>
internal static class WindowTheme
{
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private static readonly List<Window> Attached = new();

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);

    public static void Attach(Window window)
    {
        if (Attached.Contains(window)) return;
        Attached.Add(window);
        window.Closed += (_, _) => Attached.Remove(window);
        ThemeManager.Changed += (_, _) => Apply(window);
        Apply(window);
    }

    private static void Apply(Window window)
    {
        if (PresentationSource.FromVisual(window) is not HwndSource source) return;
        var flag = ThemeManager.IsDark ? 1 : 0;
        DwmSetWindowAttribute(source.Handle, DWMWA_USE_IMMERSIVE_DARK_MODE, ref flag, sizeof(int));
    }
}
