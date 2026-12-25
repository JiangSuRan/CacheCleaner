using System.Diagnostics;
using System.Text.Json;

namespace CacheCleaner;

internal static class AppSettings
{
    public static bool PreviewMode { get; set; }
    public static int TempRetentionDays { get; set; } = 1;
    public static bool EnableRebootDelete { get; set; }
    public static bool EnableWinapp2 { get; set; } = true;
    /// <summary>界面主题：Light、Dark 或 System（跟随系统）。</summary>
    public static string Theme { get; set; } = "Light";
    public static HashSet<string> CheckedNames { get; } = new(StringComparer.Ordinal);
    public static HashSet<string> ExcludedPaths { get; } = new(StringComparer.OrdinalIgnoreCase);
    public static bool HasCheckedSnapshot { get; private set; }
    /// <summary>内容纸底层显示二次元插画（用户指定的外观，默认开）。深浅色下浓度由主窗口决定。</summary>
    public static bool ShowIllustration { get; private set; } = true;
    public static event EventHandler? IllustrationChanged;

    public static void SetIllustration(bool show)
    {
        if (show == ShowIllustration) return;
        ShowIllustration = show;
        Persist();
        IllustrationChanged?.Invoke(null, EventArgs.Empty);
    }

    internal static readonly HashSet<string> NeverAutoCheckNames = new(StringComparer.Ordinal)
    {
        "Windows 组件存储 (WinSxS)",
        "系统还原点（卷影副本）",
        "WSL/Docker 虚拟磁盘",
        "Docker 未使用数据"
    };

    /// <summary>测试夹具用：把设置目录指到临时位置，避免读写真实的 settings.json。</summary>
    internal static string? DataDirOverride { get; set; }

    internal static string DataDir => DataDirOverride ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "CacheCleaner");

    private static string FilePath => Path.Combine(DataDir, "settings.json");

    public static void Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return;
            var dto = JsonSerializer.Deserialize<SettingsDto>(File.ReadAllText(FilePath));
            if (dto == null) return;

            PreviewMode = dto.PreviewMode;
            // 空快照不是用户的勾选习惯：有一次在什么都没勾时保存，就会让以后每次扫描都不自动勾选任何项，
            // 连「安全」级也不勾，清理按钮永远无事可做。空列表一律视作没有快照，回到按风险等级默认勾选。
            HasCheckedSnapshot = dto.HasCheckedSnapshot && dto.CheckedNames is { Count: > 0 };
            TempRetentionDays = dto.TempRetentionDays is >= 0 and <= 365 ? dto.TempRetentionDays.Value : 1;
            EnableRebootDelete = dto.EnableRebootDelete ?? false;
            EnableWinapp2 = dto.EnableWinapp2 ?? true;
            Theme = dto.Theme is "Light" or "Dark" or "System" ? dto.Theme : "Light";
            ShowIllustration = dto.ShowIllustration ?? true;

            CheckedNames.Clear();
            if (dto.CheckedNames != null)
            {
                foreach (var name in dto.CheckedNames)
                {
                    if (!string.IsNullOrWhiteSpace(name) && !NeverAutoCheckNames.Contains(name))
                        CheckedNames.Add(name);
                }
            }

            ExcludedPaths.Clear();
            if (dto.ExcludedPaths != null)
            {
                foreach (var p in dto.ExcludedPaths)
                {
                    if (!string.IsNullOrWhiteSpace(p))
                        ExcludedPaths.Add(NormalizePath(p));
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"读取设置失败: {ex.Message}");
        }
    }

    public static void Save(bool previewMode, IEnumerable<string> checkedNames)
    {
        PreviewMode = previewMode;
        CheckedNames.Clear();
        foreach (var name in checkedNames)
        {
            if (!string.IsNullOrWhiteSpace(name) && !NeverAutoCheckNames.Contains(name))
                CheckedNames.Add(name);
        }
        HasCheckedSnapshot = CheckedNames.Count > 0;
        Persist();
    }

    public static void Persist()
    {
        try
        {
            Directory.CreateDirectory(DataDir);
            var dto = new SettingsDto(
                PreviewMode,
                HasCheckedSnapshot,
                CheckedNames.ToList(),
                TempRetentionDays,
                EnableRebootDelete,
                EnableWinapp2,
                ExcludedPaths.ToList(),
                Theme,
                ShowIllustration);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(dto, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"保存设置失败: {ex.Message}");
        }
    }

    public static bool IsExcluded(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || ExcludedPaths.Count == 0) return false;
        try
        {
            var full = NormalizePath(path);
            foreach (var ex in ExcludedPaths)
            {
                if (full.Equals(ex, StringComparison.OrdinalIgnoreCase)
                    || full.StartsWith(ex + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        catch { }
        return false;
    }

    public static void AddExclusion(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        ExcludedPaths.Add(NormalizePath(path));
        Persist();
    }

    public static void RemoveExclusion(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        ExcludedPaths.Remove(NormalizePath(path));
        Persist();
    }

    private static string NormalizePath(string path)
    {
        try { return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar); }
        catch { return path.TrimEnd(Path.DirectorySeparatorChar); }
    }

    private sealed record SettingsDto(
        bool PreviewMode,
        bool HasCheckedSnapshot,
        List<string>? CheckedNames,
        int? TempRetentionDays = null,
        bool? EnableRebootDelete = null,
        bool? EnableWinapp2 = null,
        List<string>? ExcludedPaths = null,
        string? Theme = null,
        bool? ShowIllustration = null);
}
