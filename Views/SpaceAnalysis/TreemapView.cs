using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using CacheCleaner.Infrastructure;
using CacheCleaner.Presentation;
using CacheCleaner.Presentation.SpaceAnalysis;
using CacheCleaner.Views.Pages;

namespace CacheCleaner.Views.SpaceAnalysis;

/// <summary>树图块悬停提示的数据。</summary>
public sealed class TreemapHint
{
    public required string Title { get; init; }
    public required string Path { get; init; }
    public required string Detail { get; init; }
}

/// <summary>
/// 占用树图：块来自 SpaceExplorer.TreemapTiles，大块各用一个元素（悬停描边、提示、单击下钻），
/// 过小的块只画底色。块间留 1 个物理像素的缝（外边缘不留），标签只在块足够大时出现。
/// </summary>
public sealed class TreemapView : Canvas
{
    public static readonly DependencyProperty TipTemplateProperty = DependencyProperty.Register(
        nameof(TipTemplate), typeof(DataTemplate), typeof(TreemapView));

    private const string NeutralKey = "Brush.DataNeutral";
    private const string DarkInkKey = "Brush.Inverted";
    private const string LightInkKey = "Brush.OnInverted";
    private const string OutlineKey = "Brush.TextPrimary";
    private const string MonoFontKey = "FontFamily.Mono";
    private const string CaptionSizeKey = "FontSize.Caption";

    private static readonly string[] PaletteKeys =
    [
        "Brush.DataBlue", "Brush.DataOrange", "Brush.DataPurple", "Brush.DataGreen", "Brush.DataPink",
        "Brush.DataCyan", "Brush.DataRed", "Brush.DataIndigo", "Brush.DataBrown"
    ];

    // 以下尺寸单位均为物理像素
    private const double Gap = 1;
    private const double MinTile = 3;
    private const double NameMinWidth = 60;
    private const double NameMinHeight = 28;
    private const double SizeMinHeight = 46;
    private const int MaxTiles = 800;

    private static readonly TimeSpan ViewportDelay = TimeSpan.FromMilliseconds(120);
    private static readonly Thickness TilePadding = new(7, 5, 7, 5);
    private static readonly Thickness SizeLineMargin = new(0, 2, 0, 0);

    private readonly DispatcherTimer _viewportTimer;
    private readonly List<(Rect Bounds, Brush Fill)> _underlay = [];
    private SpaceExplorer? _model;
    private Brush _outline = Brushes.Transparent;

    public TreemapView()
    {
        ClipToBounds = true;
        UseLayoutRounding = true;
        _viewportTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = ViewportDelay };
        _viewportTimer.Tick += OnViewportTimer;
        SizeChanged += OnSizeChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public DataTemplate? TipTemplate
    {
        get => (DataTemplate?)GetValue(TipTemplateProperty);
        set => SetValue(TipTemplateProperty, value);
    }

    internal SpaceExplorer? Model
    {
        get => _model;
        set
        {
            if (ReferenceEquals(_model, value)) return;
            if (_model is not null) _model.PropertyChanged -= OnModelPropertyChanged;
            _model = value;
            if (_model is not null) _model.PropertyChanged += OnModelPropertyChanged;
            Rebuild();
        }
    }

    internal event Action<SpaceEntryRow>? TileActivated;

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        _viewportTimer.Stop();
        _viewportTimer.Start();
    }

    private void OnViewportTimer(object? sender, EventArgs e)
    {
        _viewportTimer.Stop();
        PushViewport();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ThemeManager.Changed += OnThemeChanged;
        PushViewport();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        ThemeManager.Changed -= OnThemeChanged;
        _viewportTimer.Stop();
    }

    private void OnThemeChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.CheckAccess()) Rebuild();
        else Dispatcher.BeginInvoke(Rebuild);
    }

    private void OnModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SpaceExplorer.TreemapTiles)) Rebuild();
    }

    private void PushViewport()
    {
        _model?.SetViewport(ActualWidth, ActualHeight);
    }

    private void Rebuild()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(Rebuild);
            return;
        }

        Children.Clear();
        _underlay.Clear();
        var model = _model;
        if (model is null) return;

        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        double sx = dpi.DpiScaleX, sy = dpi.DpiScaleY;
        Brush[] palette = PaletteKeys.Select(Resolve).ToArray();
        Brush neutral = Resolve(NeutralKey);
        Brush darkInk = Resolve(DarkInkKey);
        Brush lightInk = Resolve(LightInkKey);
        _outline = Resolve(OutlineKey);
        Brush[] inks = palette.Select(fill => InkFor(fill, darkInk, lightInk)).ToArray();
        Brush neutralInk = InkFor(neutral, darkInk, lightInk);
        FontFamily? mono = TryFindResource(MonoFontKey) as FontFamily;

        var rows = new Dictionary<string, SpaceEntryRow>(StringComparer.OrdinalIgnoreCase);
        foreach (SpaceEntryRow row in model.Children) rows[row.Path] = row;

        List<TreemapTile> tiles = model.TreemapTiles.ToList();
        var elementTiles = new HashSet<TreemapTile>(tiles
            .Where(t => t.Width * sx >= MinTile && t.Height * sy >= MinTile)
            .OrderByDescending(t => t.Width * t.Height)
            .Take(MaxTiles));

        int color = 0;
        foreach (TreemapTile tile in tiles)
        {
            if (!rows.TryGetValue(tile.Key, out SpaceEntryRow? row)) continue;
            double x0 = Math.Round(tile.X * sx), y0 = Math.Round(tile.Y * sy);
            double x1 = Math.Round((tile.X + tile.Width) * sx), y1 = Math.Round((tile.Y + tile.Height) * sy);
            if (x1 <= x0 || y1 <= y0) continue;

            bool sized = x1 - x0 >= MinTile && y1 - y0 >= MinTile;
            double left = sized && x0 > 0 ? x0 + Gap : x0;
            double top = sized && y0 > 0 ? y0 + Gap : y0;
            if (x1 <= left || y1 <= top) continue;

            Brush fill = row.IsFile ? neutral : palette[color++ % palette.Length];
            Brush ink = row.IsFile ? neutralInk : inks[(color - 1) % inks.Length];
            var bounds = new Rect(left / sx, top / sy, (x1 - left) / sx, (y1 - top) / sy);

            if (elementTiles.Contains(tile))
            {
                Border element = BuildTile(row, fill, ink, mono, bounds.Width * sx, bounds.Height * sx);
                SetLeft(element, bounds.X);
                SetTop(element, bounds.Y);
                Children.Add(element);
            }
            else
            {
                _underlay.Add((bounds, fill));
            }
        }

        InvalidateVisual();
    }

    private Border BuildTile(SpaceEntryRow row, Brush fill, Brush ink, FontFamily? mono, double pixelWidth, double pixelHeight)
    {
        string size = SizeFormat.Adaptive(row.Bytes);
        var tile = new Border
        {
            Background = fill,
            BorderBrush = Brushes.Transparent,
            BorderThickness = new Thickness(1),
            Padding = TilePadding,
            UseLayoutRounding = true,
            SnapsToDevicePixels = true,
            Tag = row
        };

        if (pixelWidth >= NameMinWidth && pixelHeight >= NameMinHeight)
        {
            var panel = new StackPanel();
            TextBlock name = Label(row.Name, FontWeights.Medium);
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            panel.Children.Add(name);
            if (pixelWidth >= NameMinWidth && pixelHeight >= SizeMinHeight && mono is not null)
            {
                TextBlock bytes = Label(size, FontWeights.Normal);
                bytes.FontFamily = mono;
                bytes.Margin = SizeLineMargin;
                bytes.TextTrimming = TextTrimming.CharacterEllipsis;
                panel.Children.Add(bytes);
            }
            tile.Child = panel;
        }

        string detail = $"{size} · 占上级目录 {AnalysisFormat.Percent(row.ShareInParent)} · {row.StaleText}";
        tile.ToolTip = new ToolTip
        {
            Content = new TreemapHint
            {
                Title = row.Name,
                Path = row.Path,
                Detail = row.IsFile ? $"{detail}（文件合计，不能进入）" : $"{detail} · 单击进入"
            },
            ContentTemplate = TipTemplate
        };
        ToolTipService.SetInitialShowDelay(tile, 350);
        ToolTipService.SetShowDuration(tile, 20000);
        tile.MouseEnter += (_, _) => tile.BorderBrush = _outline;
        tile.MouseLeave += (_, _) => tile.BorderBrush = Brushes.Transparent;
        tile.MouseLeftButtonUp += (_, e) =>
        {
            Activate(row);
            e.Handled = true;
        };
        if (!row.IsFile) tile.Cursor = Cursors.Hand;
        AutomationProperties.SetName(tile, $"{row.Name}，{size}");
        return tile;

        TextBlock Label(string text, FontWeight weight)
        {
            var label = new TextBlock
            {
                Text = text,
                Foreground = ink,
                FontWeight = weight,
                LineHeight = 16,
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight
            };
            label.SetResourceReference(TextBlock.FontSizeProperty, CaptionSizeKey);
            return label;
        }
    }

    private void Activate(SpaceEntryRow row)
    {
        if (_model is null) return;
        if (!row.IsFile) _model.NavigateInto(row);
        TileActivated?.Invoke(row);
    }

    private Brush Resolve(string key) => TryFindResource(key) as Brush ?? Brushes.Transparent;

    private static Brush InkFor(Brush fill, Brush darkInk, Brush lightInk) =>
        Contrast(fill, darkInk) >= Contrast(fill, lightInk) ? darkInk : lightInk;

    private static double Contrast(Brush first, Brush second)
    {
        if (first is not SolidColorBrush a || second is not SolidColorBrush b) return 1;
        double la = Luminance(a.Color), lb = Luminance(b.Color);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private static double Luminance(System.Windows.Media.Color color)
    {
        static double Channel(byte value)
        {
            double s = value / 255.0;
            return s <= 0.03928 ? s / 40392 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(color.R) + 0.7152 * Channel(color.G) + 0.0722 * Channel(color.B);
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        foreach ((Rect bounds, Brush fill) in _underlay) dc.DrawRectangle(fill, null, bounds);
    }
}
