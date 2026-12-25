using System;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace CacheCleaner.Controls;

/// <summary>
/// 轻提示（Toast）：反色小条，出现在宿主元素底部内边 16px 处，约 4 秒自动淡出。
/// 只用于无后果的确认（已复制、已保存）。宿主必须有 AdornerLayer（任意已挂到窗口上的元素即可）。
/// </summary>
public static class Toast
{
    public static void Show(FrameworkElement host, string message, int seconds = 4)
    {
        var layer = AdornerLayer.GetAdornerLayer(host);
        if (layer is null) return;

        var text = new TextBlock
        {
            Text = message,
            Style = (Style)(Application.Current.TryFindResource("TextBlock.BodyMedium") ?? host.FindResource("TextBlock.BodyMedium")),
            VerticalAlignment = VerticalAlignment.Center
        };
        var border = new Border
        {
            Child = text,
            Style = (Style)(Application.Current.TryFindResource("Toast") ?? host.FindResource("Toast")),
            Opacity = 0
        };
        var adorner = new BottomCenterAdorner(host, border);
        layer.Add(adorner);

        var fade = new DoubleAnimation(1, new Duration(TimeSpan.FromMilliseconds(125))) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        border.BeginAnimation(UIElement.OpacityProperty, fade);

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            var outFade = new DoubleAnimation(0, new Duration(TimeSpan.FromMilliseconds(125)));
            outFade.Completed += (_, _) => layer.Remove(adorner);
            border.BeginAnimation(UIElement.OpacityProperty, outFade);
        };
        timer.Start();
    }

    /// <summary>把一个元素钉在宿主底部居中、离底 16px 的位置。</summary>
    private sealed class BottomCenterAdorner : Adorner
    {
        private readonly FrameworkElement _child;

        public BottomCenterAdorner(UIElement adorned, FrameworkElement child) : base(adorned)
        {
            _child = child;
            AddVisualChild(child);
        }

        protected override int VisualChildrenCount => 1;

        protected override Visual GetVisualChild(int index) => _child;

        protected override Size MeasureOverride(Size constraint)
        {
            _child.Measure(constraint);
            return constraint;
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            double x = (finalSize.Width - _child.DesiredSize.Width) / 2;
            double y = finalSize.Height - _child.DesiredSize.Height - 16;
            _child.Arrange(new Rect(Math.Max(x, 0), Math.Max(y, 0), _child.DesiredSize.Width, _child.DesiredSize.Height));
            return finalSize;
        }
    }
}
