using System.Diagnostics;
using Microsoft.Win32;

namespace CacheCleaner;

internal sealed record Winapp2FileKey(string DirectoryPath, string Pattern, bool Recursive, bool RemoveSelf);

internal sealed class Winapp2Rule
{
    public required string Name { get; init; }
    public string Section { get; init; } = "Winapp2";
    public bool DefaultSelected { get; init; }
    public string? Warning { get; init; }
    public List<Winapp2FileKey> FileKeys { get; } = [];
    public List<string> ExcludePatterns { get; } = [];
    public List<string> DetectFiles { get; } = [];
    public List<string> DetectRegKeys { get; } = [];
}

internal static class Winapp2Importer
{
    internal static string UserWinapp2Path => Path.Combine(AppSettings.DataDir, "winapp2.ini");
    internal static string LocalWinapp2Path => Path.Combine(AppContext.BaseDirectory, "winapp2.ini");

    internal static string? FindActiveFile()
    {
        if (File.Exists(UserWinapp2Path)) return UserWinapp2Path;
        if (File.Exists(LocalWinapp2Path)) return LocalWinapp2Path;
        return null;
    }

    internal static int ImportFromFile(string sourcePath)
    {
        if (!File.Exists(sourcePath)) throw new FileNotFoundException("找不到指定的 Winapp2.ini 文件。", sourcePath);
        var parsed = ParseFile(sourcePath);
        Directory.CreateDirectory(AppSettings.DataDir);
        File.Copy(sourcePath, UserWinapp2Path, overwrite: true);
        return parsed.Count;
    }

    internal static List<Winapp2Rule> LoadActiveRules()
    {
        if (!AppSettings.EnableWinapp2) return [];
        var file = FindActiveFile();
        if (file == null) return [];
        try { return ParseFile(file); }
        catch (Exception ex)
        {
            Debug.WriteLine($"解析 Winapp2.ini 失败: {ex.Message}");
            return [];
        }
    }

    internal static List<Winapp2Rule> ParseFile(string filePath) => ParseLines(File.ReadLines(filePath));

    internal static List<Winapp2Rule> ParseLines(IEnumerable<string> lines)
    {
        var rules = new List<Winapp2Rule>();
        var envMap = BuildEnvMap();

        string? currentName = null;
        string currentSection = "Winapp2";
        bool currentDefault = false;
        string? currentWarning = null;
        var fileKeys = new List<Winapp2FileKey>();
        var excludes = new List<string>();
        var detectFiles = new List<string>();
        var detectRegs = new List<string>();

        void Flush()
        {
            if (string.IsNullOrWhiteSpace(currentName) || fileKeys.Count == 0) return;
            var r = new Winapp2Rule
            {
                Name = currentName.TrimEnd('*').Trim(),
                Section = currentSection,
                DefaultSelected = currentDefault && string.IsNullOrWhiteSpace(currentWarning),
                Warning = currentWarning
            };
            r.FileKeys.AddRange(fileKeys);
            r.ExcludePatterns.AddRange(excludes);
            r.DetectFiles.AddRange(detectFiles);
            r.DetectRegKeys.AddRange(detectRegs);
            rules.Add(r);
        }

        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line[0] == ';') continue;

            if (line[0] == '[' && line[^1] == ']')
            {
                Flush();
                currentName = line[1..^1].Trim();
                currentSection = "Winapp2";
                currentDefault = false;
                currentWarning = null;
                fileKeys.Clear();
                excludes.Clear();
                detectFiles.Clear();
                detectRegs.Clear();
                continue;
            }

            int eq = line.IndexOf('=');
            if (eq <= 0) continue;
            var key = line[..eq].Trim();
            var value = line[(eq + 1)..].Trim();

            if (key.Equals("Section", StringComparison.OrdinalIgnoreCase))
                currentSection = value;
            else if (key.Equals("Default", StringComparison.OrdinalIgnoreCase))
                currentDefault = value.Equals("True", StringComparison.OrdinalIgnoreCase);
            else if (key.Equals("Warning", StringComparison.OrdinalIgnoreCase))
                currentWarning = value;
            else if (key.StartsWith("DetectFile", StringComparison.OrdinalIgnoreCase))
            {
                var expanded = ExpandWinapp2Vars(value, envMap);
                if (!string.IsNullOrWhiteSpace(expanded)) detectFiles.Add(expanded);
            }
            else if (key.StartsWith("Detect", StringComparison.OrdinalIgnoreCase)
                     && !key.StartsWith("DetectOS", StringComparison.OrdinalIgnoreCase))
            {
                detectRegs.Add(value);
            }
            else if (key.StartsWith("FileKey", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var fk in ParseFileKey(value, envMap))
                    fileKeys.Add(fk);
            }
            else if (key.StartsWith("ExcludeKey", StringComparison.OrdinalIgnoreCase))
            {
                var ex = ParseExcludeKey(value, envMap);
                if (!string.IsNullOrWhiteSpace(ex)) excludes.Add(ex);
            }
        }

        Flush();
        return rules;
    }

    internal static bool IsDetected(Winapp2Rule rule)
    {
        if (rule.DetectFiles.Count == 0 && rule.DetectRegKeys.Count == 0) return true;

        foreach (var df in rule.DetectFiles)
        {
            if (df.Contains('*') || df.Contains('?'))
            {
                var dir = Path.GetDirectoryName(df);
                var pat = Path.GetFileName(df);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                {
                    try
                    {
                        if (Directory.EnumerateFileSystemEntries(dir, pat).Any())
                            return true;
                    }
                    catch { }
                }
            }
            else if (Directory.Exists(df) || File.Exists(df))
            {
                return true;
            }
        }

        foreach (var reg in rule.DetectRegKeys)
        {
            if (RegistryKeyExists(reg)) return true;
        }

        return false;
    }

    internal static List<CacheItem> ScanActive(
        HashSet<string> knownPaths,
        IProgress<(int current, int total, string name)>? progress,
        ref int current,
        ref int total,
        CancellationToken ct)
    {
        var rules = LoadActiveRules();
        if (rules.Count == 0) return [];

        var items = new List<CacheItem>();
        foreach (var rule in rules)
        {
            ct.ThrowIfCancellationRequested();
            if (!IsDetected(rule)) continue;

            var validKeys = new List<Winapp2FileKey>();
            long totalBytes = 0;

            foreach (var fk in rule.FileKeys)
            {
                ct.ThrowIfCancellationRequested();
                foreach (var dir in ExpandWildcardDirs(fk.DirectoryPath))
                {
                    if (!Directory.Exists(dir)) continue;
                    string norm;
                    try { norm = Path.GetFullPath(dir).TrimEnd('\\'); }
                    catch { continue; }
                    if (knownPaths.Contains(norm)) continue;
                    if (!PathSafety.IsSafeToClean(norm, allowCrossDrive: false)) continue;
                    if (AppSettings.IsExcluded(norm)) continue;

                    var (bytes, _) = FileCleaner.MeasureFilesFiltered(
                        norm, fk.Pattern, fk.Recursive, null, ct, rule.ExcludePatterns);
                    if (bytes > 0)
                    {
                        totalBytes += bytes;
                        validKeys.Add(fk with { DirectoryPath = norm });
                    }
                }
            }

            if (totalBytes < 1024 * 1024 || validKeys.Count == 0) continue;

            var resolvedRule = new Winapp2Rule
            {
                Name = rule.Name,
                Section = rule.Section,
                DefaultSelected = rule.DefaultSelected,
                Warning = rule.Warning
            };
            resolvedRule.FileKeys.AddRange(validKeys);
            resolvedRule.ExcludePatterns.AddRange(rule.ExcludePatterns);

            total++;
            current++;
            progress?.Report((current, total, $"[Winapp2] {rule.Name}"));
            items.Add(new CacheItem
            {
                Name = $"[Winapp2] {rule.Name}",
                Category = "Winapp2 社区",
                Path = validKeys[0].DirectoryPath,
                Desc = string.IsNullOrWhiteSpace(rule.Warning)
                    ? $"Winapp2 规则（{rule.Section}，匹配 {validKeys.Count} 个位置）"
                    : $"Winapp2 警告：{rule.Warning}",
                Risk = string.IsNullOrWhiteSpace(rule.Warning) && rule.DefaultSelected ? RiskLevel.Safe : RiskLevel.Warn,
                Exists = true,
                SizeBytes = totalBytes,
                RuleCleanMode = "winapp2",
                Winapp2 = resolvedRule
            });
        }
        return items;
    }

    internal static CleanResult Clean(Winapp2Rule rule, CancellationToken ct, IProgress<string>? progress)
    {
        CleanResult total = default;
        foreach (var fk in rule.FileKeys)
        {
            ct.ThrowIfCancellationRequested();
            if (!Directory.Exists(fk.DirectoryPath)) continue;
            if (!PathSafety.IsSafeToClean(fk.DirectoryPath, allowCrossDrive: false)) continue;
            if (AppSettings.IsExcluded(fk.DirectoryPath)) continue;

            total += FileCleaner.CleanFiltered(
                fk.DirectoryPath, fk.Pattern, fk.Recursive, null, fk.Recursive || fk.RemoveSelf,
                ct, progress, rule.ExcludePatterns);

            if (fk.RemoveSelf && !CacheScanner.DryRun && Directory.Exists(fk.DirectoryPath))
            {
                try
                {
                    if (!Directory.EnumerateFileSystemEntries(fk.DirectoryPath).Any())
                        Directory.Delete(fk.DirectoryPath, false);
                }
                catch { }
            }
        }
        return total;
    }

    private static IEnumerable<Winapp2FileKey> ParseFileKey(string raw, Dictionary<string, string> envMap)
    {
        var parts = raw.Split('|', StringSplitOptions.TrimEntries);
        if (parts.Length < 2) yield break;

        var dir = ExpandWinapp2Vars(parts[0], envMap).TrimEnd('\\');
        if (string.IsNullOrWhiteSpace(dir)) yield break;

        bool recursive = false;
        bool removeSelf = false;
        for (int i = 2; i < parts.Length; i++)
        {
            if (parts[i].Equals("RECURSE", StringComparison.OrdinalIgnoreCase)) recursive = true;
            else if (parts[i].Equals("REMOVESELF", StringComparison.OrdinalIgnoreCase)) { recursive = true; removeSelf = true; }
        }

        foreach (var pat in parts[1].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (pat.Equals("*.*", StringComparison.Ordinal))
                yield return new Winapp2FileKey(dir, "*", recursive, removeSelf);
            else
                yield return new Winapp2FileKey(dir, pat, recursive, removeSelf);
        }
    }

    private static string? ParseExcludeKey(string raw, Dictionary<string, string> envMap)
    {
        var parts = raw.Split('|', StringSplitOptions.TrimEntries);
        if (parts.Length < 2) return null;
        if (parts[0].Equals("REG", StringComparison.OrdinalIgnoreCase)) return null;
        if (parts.Length >= 3)
        {
            var dir = ExpandWinapp2Vars(parts[1], envMap).TrimEnd('\\');
            var pat = parts[2];
            return string.IsNullOrEmpty(dir) ? pat : Path.Combine(dir, pat);
        }
        return ExpandWinapp2Vars(parts[1], envMap);
    }

    private static IEnumerable<string> ExpandWildcardDirs(string dir)
    {
        if (!dir.Contains('*') && !dir.Contains('?'))
        {
            yield return dir;
            yield break;
        }
        var segments = dir.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length < 2) yield break;
        var current = new List<string> { segments[0] + "\\" };
        for (int i = 1; i < segments.Length; i++)
        {
            var seg = segments[i];
            var next = new List<string>();
            foreach (var baseDir in current)
            {
                if (!Directory.Exists(baseDir)) continue;
                if (seg.Contains('*') || seg.Contains('?'))
                {
                    try
                    {
                        foreach (var sub in Directory.EnumerateDirectories(baseDir, seg))
                            next.Add(sub);
                    }
                    catch { }
                }
                else
                {
                    var candidate = Path.Combine(baseDir, seg);
                    if (Directory.Exists(candidate)) next.Add(candidate);
                }
                if (next.Count >= 64) break;
            }
            current = next;
            if (current.Count == 0) yield break;
        }
        foreach (var c in current) yield return c;
    }

    private static bool RegistryKeyExists(string fullPath)
    {
        int slash = fullPath.IndexOf('\\');
        if (slash <= 0) return false;
        var hiveName = fullPath[..slash].ToUpperInvariant();
        var subPath = fullPath[(slash + 1)..];
        var root = hiveName switch
        {
            "HKCU" or "HKEY_CURRENT_USER" => Registry.CurrentUser,
            "HKLM" or "HKEY_LOCAL_MACHINE" => Registry.LocalMachine,
            "HKCR" or "HKEY_CLASSES_ROOT" => Registry.ClassesRoot,
            "HKU" or "HKEY_USERS" => Registry.Users,
            _ => null
        };
        if (root == null) return false;
        try
        {
            using var k = root.OpenSubKey(subPath, writable: false);
            return k != null;
        }
        catch { return false; }
    }

    private static Dictionary<string, string> BuildEnvMap()
    {
        var userProfile = Environment.GetEnvironmentVariable("USERPROFILE")
            ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["LocalAppData"] = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            ["AppData"] = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            ["UserProfile"] = userProfile,
            ["LocalLow"] = Path.Combine(userProfile, "AppData", "LocalLow"),
            ["ProgramData"] = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            ["CommonAppData"] = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            ["WinDir"] = Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            ["SystemRoot"] = Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            ["SystemDrive"] = CacheScanner.SysRoot.TrimEnd('\\'),
            ["Temp"] = Path.GetTempPath().TrimEnd('\\'),
            ["Tmp"] = Path.GetTempPath().TrimEnd('\\'),
            ["Documents"] = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            ["Public"] = Path.Combine(CacheScanner.SysRoot, "Users", "Public"),
            ["ProgramFiles"] = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            ["CommonProgramFiles"] = Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles)
        };
    }

    private static string ExpandWinapp2Vars(string input, Dictionary<string, string> envMap)
    {
        if (!input.Contains('%')) return input;
        var result = input;
        foreach (var (k, v) in envMap)
            result = result.Replace($"%{k}%", v, StringComparison.OrdinalIgnoreCase);
        return result;
    }
}
