using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CacheCleaner;

internal static class CleaningRules
{
    private static readonly object Gate = new();
    private static IReadOnlyList<CleaningRule>? _all;

    public static IReadOnlyList<CleaningRule> All
    {
        get
        {
            var cached = _all;
            if (cached != null) return cached;
            lock (Gate) return _all ??= Load();
        }
    }

    public static void Reload()
    {
        lock (Gate) _all = null;
        PathProtection.InvalidateCache();
    }

    public static CleaningRule? Find(string name) =>
        All.FirstOrDefault(r => r.Name.Equals(name, StringComparison.Ordinal));

    private static IReadOnlyList<CleaningRule> Load()
    {
        var rules = new List<CleaningRule>();

        try
        {
            using var stream = Assembly.GetExecutingAssembly()
                .GetManifestResourceStream("CacheCleaner.rules.default.json");
            if (stream != null)
            {
                var embedded = JsonSerializer.Deserialize<List<CleaningRule>>(stream, JsonOptions);
                if (embedded != null) rules.AddRange(embedded);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"解析内嵌规则失败: {ex.Message}");
        }

        var sidecars = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "rules.user.json"),
            Path.Combine(AppSettings.DataDir, "rules.user.json")
        };
        foreach (var sidecar in sidecars)
        {
            if (!File.Exists(sidecar)) continue;
            try
            {
                var userRules = JsonSerializer.Deserialize<List<CleaningRule>>(File.ReadAllText(sidecar), JsonOptions);
                if (userRules == null) continue;
                foreach (var rule in userRules)
                {
                    rules.RemoveAll(r => r.Name.Equals(rule.Name, StringComparison.Ordinal));
                    rules.Add(rule);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"解析侧车规则失败 {sidecar}: {ex.Message}");
            }
        }

        foreach (var rule in AgentCatalog.CompileRules())
        {
            rules.RemoveAll(r => r.Name.Equals(rule.Name, StringComparison.Ordinal));
            rules.Add(rule);
        }

        foreach (var rule in rules)
        {
            if (string.IsNullOrWhiteSpace(rule.Category))
                rule.Category = InferCategory(rule);
        }

        return rules;
    }

    internal static string InferCategory(CleaningRule rule)
    {
        if (rule.Clean == "reportOnly") return "只读报告";
        var n = rule.Name;
        if (n.Contains("Chrome", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Edge", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Firefox", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Brave", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Vivaldi", StringComparison.OrdinalIgnoreCase)
            || n.Contains("WebView", StringComparison.OrdinalIgnoreCase))
            return "浏览器";

        if (n.Contains("Windows", StringComparison.OrdinalIgnoreCase)
            || n.Contains("系统", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Defender", StringComparison.OrdinalIgnoreCase)
            || n.Contains("DISM", StringComparison.OrdinalIgnoreCase)
            || n.Contains("CBS", StringComparison.OrdinalIgnoreCase)
            || n.Contains("MoSetup", StringComparison.OrdinalIgnoreCase)
            || n.Contains("SIH", StringComparison.OrdinalIgnoreCase)
            || n.Contains("DNS", StringComparison.OrdinalIgnoreCase)
            || n.Contains("回收站", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Delivery", StringComparison.OrdinalIgnoreCase)
            || n.Contains("RDP", StringComparison.OrdinalIgnoreCase)
            || n.Contains("崩溃", StringComparison.OrdinalIgnoreCase)
            || n.Contains("内核", StringComparison.OrdinalIgnoreCase)
            || n.Contains("错误报告", StringComparison.OrdinalIgnoreCase)
            || n.Contains("字体", StringComparison.OrdinalIgnoreCase)
            || n.Contains("USOShared", StringComparison.OrdinalIgnoreCase)
            || n.Contains("SleepStudy", StringComparison.OrdinalIgnoreCase)
            || n.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)
            || n.Contains("AMD", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Intel", StringComparison.OrdinalIgnoreCase)
            || n.Contains("D3D", StringComparison.OrdinalIgnoreCase))
            return "系统与驱动";

        if (n.Contains("微信", StringComparison.OrdinalIgnoreCase)
            || n.Contains("腾讯", StringComparison.OrdinalIgnoreCase)
            || n.Contains("QQ", StringComparison.OrdinalIgnoreCase)
            || n.Contains("飞书", StringComparison.OrdinalIgnoreCase)
            || n.Contains("钉钉", StringComparison.OrdinalIgnoreCase)
            || n.Contains("百度", StringComparison.OrdinalIgnoreCase)
            || n.Contains("豆包", StringComparison.OrdinalIgnoreCase)
            || n.Contains("WPS", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Teams", StringComparison.OrdinalIgnoreCase)
            || n.Contains("OneDrive", StringComparison.OrdinalIgnoreCase)
            || n.Contains("bilibili", StringComparison.OrdinalIgnoreCase)
            || n.Contains("音乐", StringComparison.OrdinalIgnoreCase)
            || n.Contains("剪映", StringComparison.OrdinalIgnoreCase)
            || n.Contains("迅雷", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Steam", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Epic", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Obsidian", StringComparison.OrdinalIgnoreCase)
            || n.Contains("doc2x", StringComparison.OrdinalIgnoreCase)
            || n.Contains("软件管家", StringComparison.OrdinalIgnoreCase))
            return "常用软件";

        return "开发与AI";
    }

    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };
}

internal sealed class CleaningRule
{
    public string Name { get; set; } = "";
    public string Category { get; set; } = "";
    public BaseFolder Base { get; set; } = BaseFolder.LocalAppData;
    public string Path { get; set; } = "";
    public string Desc { get; set; } = "";
    public RiskLevel Risk { get; set; } = RiskLevel.Safe;
    public string Kind { get; set; } = "path";
    public string Clean { get; set; } = "directory";
    public List<string>? FilesPatterns { get; set; }
    public int MinAgeDays { get; set; }
    public bool Recursive { get; set; }
    public bool SkipSize { get; set; }
    public bool NeverAutoCheck { get; set; }
    public string? Command { get; set; }
    public int CommandTimeoutMs { get; set; } = 600_000;
    public List<string>? GuardProcesses { get; set; }
}
