using System.Text.Json;
using CacheCleaner;

/// <summary>
/// 覆盖面补盲区规则套件（--rules）：校验 rules.default.json 新增条目的解析、唯一性、
/// 路径安全（PathSafety/PathProtection）与勾选约束（warn 必带 neverAutoCheck）。
/// 全程只读校验，不触发任何真实清理。
/// </summary>
internal sealed class RulesSuite : ITestSuite
{
    public string Key => "rules";

    /// <summary>本次补盲区新增的规则名（与 rules.default.json 末尾追加条目一一对应）。</summary>
    private static readonly string[] NewRuleNames =
    [
        "豆包更新安装包",
        "豆包沙箱镜像",
        "豆包沙箱下载缓存",
        "豆包输入法更新包",
        "Antigravity 更新安装包",
        "Netcatty 更新安装包",
        "小绿鲸更新安装包",
        "Google 更新器 CRX 缓存",
        "GreenCore 旧浏览器内核压缩包",
        "Office 加载项缓存 (Wef)",
        "Office 加载项包缓存 (SolutionPackages)",
        "Office 文件缓存 (OfficeFileCache)",
        "Windows RE 更新日志",
        "Windows 用户字体缓存",
        "GDI+ 字体缓存",
        "uv Python 托管解释器",
        "uv 工具环境",
        "Rust 工具链",
        "Keras 模型与数据缓存",
        "celltypist 模型缓存",
        "Codex 沙箱运行时",
        "TinyTeX 发行版",
        "NVIDIA NGX 模型",
        "用户级安装包缓存"
    ];

    public int Run(string[] args)
    {
        var assembly = typeof(CleaningRules).Assembly;
        using var stream = assembly.GetManifestResourceStream("CacheCleaner.rules.default.json");
        Check.True(stream != null, "内嵌 rules.default.json 资源存在");
        var rules = JsonSerializer.Deserialize<List<CleaningRule>>(stream!, CleaningRules.JsonOptions);
        Check.True(rules is { Count: > 0 }, "rules.default.json 可被 CleaningRule 模型完整解析");
        Check.True(rules!.Count >= 150, $"内嵌规则库规模 {rules.Count} 条 ≥ 150（补盲区后基线）");

        var byName = new Dictionary<string, CleaningRule>(StringComparer.Ordinal);
        foreach (var rule in rules)
        {
            Check.True(!string.IsNullOrWhiteSpace(rule.Name), "规则名非空");
            Check.True(byName.TryAdd(rule.Name, rule), $"内嵌规则名唯一：{rule.Name}");
            Check.True(rule.Clean is "directory" or "files" or "reportOnly" or "command", $"清理方式合法：{rule.Name}");
            Check.True(!string.IsNullOrWhiteSpace(rule.Desc), $"规则有中文说明：{rule.Name}");
            if (rule.Kind != "special")
                Check.True(!string.IsNullOrWhiteSpace(rule.Path), $"非 special 规则有路径：{rule.Name}");
            if (rule.Clean == "command")
                Check.True(!string.IsNullOrWhiteSpace(rule.Command), $"command 规则有命令：{rule.Name}");
        }

        var ctx = new ScanContext();
        foreach (var name in NewRuleNames)
        {
            Check.True(byName.TryGetValue(name, out var rule), $"新增规则存在：{name}");
            var newRule = rule!;
            if (newRule.Clean == "reportOnly")
            {
                // 只读报告不执行清理：无需通过执行层安全校验，但必须保持 warn 提示级
                Check.True(newRule.Risk == RiskLevel.Warn, $"reportOnly 新规则为 warn：{name}");
                continue;
            }

            Check.True(newRule.Risk is RiskLevel.Safe or RiskLevel.Warn, $"新增可清理规则风险级别合法：{name}");
            if (newRule.Risk == RiskLevel.Warn)
                Check.True(newRule.NeverAutoCheck, $"warn 新规则必须 neverAutoCheck：{name}");

            string root = newRule.Base switch
            {
                BaseFolder.LocalAppData => ctx.LocalAppData,
                BaseFolder.AppData => ctx.AppData,
                BaseFolder.LocalLow => ctx.LocalLow,
                BaseFolder.Windows => ctx.WindowsDir,
                BaseFolder.UserProfile => ctx.UserProfile,
                BaseFolder.ProgramData => ctx.ProgramData,
                _ => Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\"
            };
            string resolved = Path.Combine(root, newRule.Path);
            Check.True(PathSafety.IsSafeToClean(resolved, allowCrossDrive: false),
                $"新增规则解析路径通过 PathSafety：{name} -> {resolved}");
            Check.True(!PathProtection.IsProtected(resolved), $"新增可清理规则未被保护层拦截：{name}");
            foreach (var guard in newRule.GuardProcesses ?? [])
                Check.True(!string.IsNullOrWhiteSpace(guard), $"守卫进程名非空：{name} / {guard}");
        }

        // 真实加载管线：内嵌 + 侧车 + AgentCatalog 合并后仍无重名，且不丢内嵌规则
        var all = CleaningRules.All;
        var allNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var merged in all)
            Check.True(allNames.Add(merged.Name), $"合并加载后规则名唯一：{merged.Name}");
        Check.True(all.Count >= rules.Count, $"合并加载规则数 {all.Count} ≥ 内嵌 {rules.Count}");

        Console.WriteLine($"RULES_OK 内嵌 {rules.Count} 条，新增 {NewRuleNames.Length} 条全部通过校验");
        return 0;
    }
}
