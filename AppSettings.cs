using System.Diagnostics;
using System.Text.Json;

namespace CacheCleaner;

internal static class AppSettings
{
    public static bool PreviewMode { get; set; }
    public static int TempRetentionDays { get; set; } = 1;
    public static bool EnableRebootDelete { get; set; }
    public static bool EnableWinapp2 { get; set; } = true;
    public static HashSet<string> CheckedNames { get; } = new(StringComparer.Ordinal);
    public static HashSet<string> ExcludedPaths { get; } = new(StringComparer.OrdinalIgnoreCase);
    public static bool HasCheckedSnapshot { get; private set; }

    internal static readonly HashSet<string> NeverAutoCheckNames = new(StringComparer.Ordinal)
    {
        "Windows 组件存储 (WinSxS)",
        "系统还原点（卷影副本）",
        "WSL/Docker 虚拟磁盘",
        "Docker 未使用数据",
        "Windows 升级残留"
    };

    internal static string DataDir => Path.Combine(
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
            HasCheckedSnapshot = dto.HasCheckedSnapshot;
            TempRetentionDays = dto.TempRetentionDays is >= 0 and <= 365 ? dto.TempRetentionDays.Value : 1;
            EnableRebootDelete = dto.EnableRebootDelete ?? false;
            EnableWinapp2 = dto.EnableWinapp2 ?? true;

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
        HasCheckedSnapshot = true;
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
                ExcludedPaths.ToList());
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
        List<string>? ExcludedPaths = null);
}
