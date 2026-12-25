namespace CacheCleaner.Presentation.SpaceAnalysis;

/// <summary>树图的一个矩形块：Key 对应输入项，坐标与尺寸与视口同单位。</summary>
internal sealed record TreemapTile(string Key, double X, double Y, double Width, double Height, double Weight);

/// <summary>
/// squarified 树图布局（Bruls/Huizing/van Wijk）：纯函数、结果确定。
/// 输出块互不重叠、并集恰为整个视口；权重 ≤0（及 NaN/∞）的项不参与布局。
/// </summary>
internal static class TreemapLayout
{
    internal static IReadOnlyList<TreemapTile> Layout(IReadOnlyList<(string Key, double Weight)>? items, double width, double height)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count == 0 || width <= 0 || height <= 0) return [];

        var ordered = items
            .Select((item, index) => (item.Key, item.Weight, index))
            .Where(it => it.Weight > 0 && !double.IsNaN(it.Weight) && !double.IsInfinity(it.Weight))
            .OrderByDescending(it => it.Weight)
            .ThenBy(it => it.Key, StringComparer.Ordinal)
            .ThenBy(it => it.index)
            .ToList();
        if (ordered.Count == 0) return [];

        double totalWeight = ordered.Sum(it => it.Weight);
        double totalArea = width * height;
        var pending = ordered
            .Select(it => new Node(it.Key, it.Weight, it.Weight / totalWeight * totalArea))
            .ToList();

        var tiles = new List<TreemapTile>(pending.Count);
        double x = 0, y = 0, w = width, h = height;
        var row = new List<Node>();

        while (pending.Count > 0)
        {
            var candidate = pending[0];
            if (row.Count == 0)
            {
                row.Add(candidate);
                pending.RemoveAt(0);
                continue;
            }
            double side = Math.Min(w, h);
            double before = WorstRatio(row, side);
            row.Add(candidate);
            if (WorstRatio(row, side) <= before)
            {
                pending.RemoveAt(0);
                continue;
            }
            row.RemoveAt(row.Count - 1);
            (x, y, w, h) = PlaceRow(row, x, y, w, h, finalRow: false, tiles);
            row.Clear();
        }
        if (row.Count > 0) PlaceRow(row, x, y, w, h, finalRow: true, tiles);
        return tiles;
    }

    /// <summary>行内最大长宽比（经典 worst 公式：a·σ²/s² 与其倒数取大）。</summary>
    private static double WorstRatio(List<Node> row, double side)
    {
        double areaSum = row.Sum(n => n.Area);
        double worst = 1;
        foreach (var n in row)
        {
            double d = n.Area * side * side / (areaSum * areaSum);
            if (d < 1) d = 1 / d;
            if (d > worst) worst = d;
        }
        return worst;
    }

    /// <summary>
    /// 把一行摆进剩余矩形：行占满较短边，块沿该边堆叠；返回推进后的剩余矩形。
    /// 末行（末块）吃掉全部剩余长度，浮点误差不留下缝。
    /// </summary>
    private static (double X, double Y, double W, double H) PlaceRow(
        List<Node> row, double x, double y, double w, double h, bool finalRow, List<TreemapTile> tiles)
    {
        double side = Math.Min(w, h);
        double rowArea = row.Sum(n => n.Area);
        double thickness = rowArea / side;
        if (finalRow) thickness = h <= w ? w : h;

        if (h <= w)
        {
            // 行是占满剩余高度的纵向条带，块沿 Y 堆叠，行向 X 推进
            double cy = y;
            for (int i = 0; i < row.Count; i++)
            {
                double len = i == row.Count - 1 ? y + h - cy : row[i].Area / thickness;
                tiles.Add(new TreemapTile(row[i].Key, x, cy, thickness, len, row[i].Weight));
                cy += len;
            }
            return (x + thickness, y, w - thickness, h);
        }

        // 行是占满剩余宽度的横向条带，块沿 X 排列，行向 Y 推进
        double cx = x;
        for (int i = 0; i < row.Count; i++)
        {
            double len = i == row.Count - 1 ? x + w - cx : row[i].Area / thickness;
            tiles.Add(new TreemapTile(row[i].Key, cx, y, len, thickness, row[i].Weight));
            cx += len;
        }
        return (x, y + thickness, w, h - thickness);
    }

    private sealed record Node(string Key, double Weight, double Area);
}
