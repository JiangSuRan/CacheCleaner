namespace CacheCleaner;

/// <summary>空间分析位置与现有规则（可清理 / 只读）的覆盖关系分类</summary>
internal enum RuleCoverageKind
{
    /// <summary>无任何规则覆盖，用途待确认</summary>
    Uncovered,

    /// <summary>路径位于某条可清理规则之内（含路径本身即规则路径）</summary>
    CleanableSelf,

    /// <summary>路径内部存在规则覆盖的子目录</summary>
    CleanableChild,

    /// <summary>路径自身被只读规则（reportOnly / Agent neverTouch）覆盖</summary>
    ReadOnlySelf,

    /// <summary>路径内部包含只读保护的子目录</summary>
    ReadOnlyChild,

    /// <summary>路径处于受保护区域（受保护根 / Agent neverTouch），knownItems 未能解释</summary>
    ProtectedSelf,

    /// <summary>位于目录链接（reparse point）之下</summary>
    LinkedAncestor
}

/// <param name="Kind">覆盖分类</param>
/// <param name="Summary">中文摘要，可直接用于覆盖列展示</param>
/// <param name="CoveringRuleName">覆盖自身的规则名（无则 null）</param>
/// <param name="IsProtected">是否处于真实保护范围（reportOnly 规则 / Agent neverTouch）</param>
/// <param name="HasReadOnlyWithin">路径内部是否含只读保护子树（转清理时需降级为清空内容）</param>
/// <param name="CanUseExistingRule">是否已有可清理规则可直接覆盖此路径</param>
internal sealed record RuleCoverageReport(
    RuleCoverageKind Kind,
    string Summary,
    string? CoveringRuleName,
    bool IsProtected,
    bool HasReadOnlyWithin,
    bool CanUseExistingRule)
{
    public static readonly RuleCoverageReport Invalid =
        new(RuleCoverageKind.Uncovered, "路径无效", null, false, false, false);
}

/// <summary>
/// 判断占用分析里的位置被哪些现有规则覆盖（非视觉 API）。
/// 覆盖方向：自身/祖先（路径在规则路径之内）、后代（规则在路径之内）；只读与受保护原因单独细分。
/// </summary>
internal static class RuleCoverage
{
    internal static RuleCoverageReport Describe(string path, IReadOnlyList<CacheItem> knownItems)
    {
        if (string.IsNullOrWhiteSpace(path)) return RuleCoverageReport.Invalid;
        string full;
        try
        {
            if (!Path.IsPathFullyQualified(path)) return RuleCoverageReport.Invalid;
            full = Path.GetFullPath(path).TrimEnd('\\');
        }
        catch
        {
            return RuleCoverageReport.Invalid;
        }

        // 与已扫描条目的匹配口径：条目存在且路径完整
        var valid = knownItems
            .Where(k => k.Exists && Path.IsPathFullyQualified(k.Path))
            .Select(k => (Item: k, ReadOnly: k.RuleCleanMode == "reportOnly" || !CacheScanner.CanClean(k)))
            .ToList();

        bool readOnlyWithin = PathProtection.HasProtectedDescendant(full)
            || valid.Any(k => k.ReadOnly && PathProtection.IsWithin(k.Item.Path, full));

        if (PathProtection.HasLinkedAncestor(full))
            return new RuleCoverageReport(
                RuleCoverageKind.LinkedAncestor, "位于目录链接之下", null, false, readOnlyWithin, false);

        bool protectedSelf = PathProtection.IsProtected(full);

        // 自身/祖先覆盖：路径在规则路径之内；多条命中取最具体（最长路径）
        var self = valid.Where(k => PathProtection.IsWithin(full, k.Item.Path))
            .OrderByDescending(k => k.Item.Path.Length)
            .ToList();
        if (self.Count > 0)
        {
            var best = self[0];
            if (best.ReadOnly)
                return new RuleCoverageReport(
                    RuleCoverageKind.ReadOnlySelf, $"只读报告：{best.Item.Name}", best.Item.Name, protectedSelf, readOnlyWithin, false);
            if (protectedSelf)
                return new RuleCoverageReport(
                    RuleCoverageKind.ProtectedSelf,
                    $"现有规则「{best.Item.Name}」覆盖，但路径处于受保护区域", best.Item.Name, true, readOnlyWithin, false);
            return new RuleCoverageReport(
                RuleCoverageKind.CleanableSelf, $"已识别：{best.Item.Name}", best.Item.Name, false, readOnlyWithin, true);
        }

        if (protectedSelf)
            return new RuleCoverageReport(
                RuleCoverageKind.ProtectedSelf, "受保护路径（只读规则或 Agent neverTouch 覆盖）", null, true, readOnlyWithin, false);

        if (readOnlyWithin)
            return new RuleCoverageReport(
                RuleCoverageKind.ReadOnlyChild, "包含受只读保护的子目录", null, false, true, false);

        if (valid.Any(k => PathProtection.IsWithin(k.Item.Path, full)))
            return new RuleCoverageReport(
                RuleCoverageKind.CleanableChild, "部分子目录有规则", null, false, false, false);

        return new RuleCoverageReport(RuleCoverageKind.Uncovered, "用途待确认", null, false, false, false);
    }
}
