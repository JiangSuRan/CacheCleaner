using System.Diagnostics;

namespace CacheCleaner;

internal static class ChromiumAutoScanner
{
    private const long MinProfileCacheSize = 5L * 1024 * 1024;
    private const long MinUserDataReportSize = 100L * 1024 * 1024;

    private static readonly HashSet<string> ChromiumCacheDirNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Cache", "Code Cache", "GPUCache",
        "DawnCache", "DawnWebGPUCache", "DawnGraphiteCache", "GraphiteDawnCache",
        "GrShaderCache", "ShaderCache",
        "gecko_cache", "extensions_crx_cache", "component_crx_cache",
        "CachedData", "CachedExtensionVSIXs",
        "CacheStorage", "ScriptCache",
        "Crashpad",
        "OnDeviceHeadSuggestModel", "OptGuideOnDeviceModel",
        "OptimizationGuidePredictionModels", "WasmTtsEngine", "hyphen-data"
    };

    private static readonly HashSet<string> UserDataDirNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "IndexedDB", "Local Storage", "Session Storage", "WebStorage",
        "Database", "databases", "blob_storage", "users", "aha"
    };

    private static readonly Dictionary<string, (string Label, string Category, string[] Guards, bool RootOnly)> KnownAppMap =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["Code"] = ("VS Code", "开发与AI", ["Code"], false),
            ["Cursor"] = ("Cursor", "开发与AI", ["Cursor"], false),
            ["Trae CN"] = ("Trae CN", "开发与AI", ["Trae CN"], false),
            ["Trae"] = ("Trae", "开发与AI", ["Trae"], false),
            ["Qoder"] = ("Qoder", "开发与AI", ["Qoder"], false),
            ["Positron"] = ("Positron", "开发与AI", ["Positron"], false),
            ["CherryStudio"] = ("CherryStudio", "开发与AI", ["Cherry Studio", "CherryStudio"], false),
            ["Claude"] = ("Claude Desktop", "开发与AI", ["Claude"], false),
            ["Windsurf"] = ("Windsurf", "开发与AI", ["Windsurf"], false),
            ["ZCode"] = ("ZCode", "开发与AI", ["ZCode"], false),
            ["Antigravity"] = ("Antigravity", "开发与AI", ["Antigravity"], false),
            ["LarkShell"] = ("飞书", "常用软件", ["LarkShell", "Feishu"], true),
            ["Feishu"] = ("飞书", "常用软件", ["Feishu", "LarkShell"], true),
            ["discord"] = ("Discord", "常用软件", ["Discord"], false),
            ["Slack"] = ("Slack", "常用软件", ["slack"], false),
            ["Notion"] = ("Notion", "常用软件", ["Notion"], false),
            ["Postman"] = ("Postman", "开发与AI", ["Postman"], false),
            ["obsidian"] = ("Obsidian", "常用软件", ["Obsidian"], false),
            ["bilibili"] = ("bilibili", "常用软件", ["bilibili"], false),
            ["SodaMusic"] = ("汽水音乐", "常用软件", ["SodaMusic"], false),
            ["Spotify"] = ("Spotify", "常用软件", ["Spotify"], false),
            ["Doubao"] = ("豆包", "常用软件", ["Doubao"], false),
            ["DingTalk"] = ("钉钉", "常用软件", ["DingTalk"], true),
            ["Tencent"] = ("腾讯", "常用软件", ["Weixin", "WeChat", "QQ"], true),
            ["Microsoft"] = ("Microsoft", "系统与驱动", [], true)
        };

    private static readonly HashSet<string> SkipTopDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft", "Packages", "Temp", "Programs", "Google", "Mozilla",
        "BraveSoftware", "Vivaldi", "Doubao", "Tencent", "Adobe", "JetBrains",
        "CacheCleaner", "Comms", "ConnectedDevicesPlatform", "D3DSCache",
        "ElevatedDiagnostics", "NVIDIA", "AMD", "Intel", "NuGet", "pip",
        "npm-cache", "pnpm", "pnpm-cache", "uv", "Yarn", "CrashDumps",
        "SquirrelTemp", "Publishers", "PeerDistRepub", "VirtualStore"
    };

    internal static void ScanBrowsers(
        List<CacheItem> items,
        ScanContext ctx,
        IProgress<(int current, int total, string name)>? progress,
        ref int current,
        ref int total,
        CancellationToken ct)
    {
        var browsers = new (string RelRoot, string Label, string[] Guards)[]
        {
            (@"Microsoft\Edge", "Edge", ["msedge"]),
            (@"Google\Chrome", "Chrome", ["chrome"]),
            (@"BraveSoftware\Brave-Browser", "Brave", ["brave"]),
            (@"Vivaldi", "Vivaldi", ["vivaldi"]),
            (@"Opera Software\Opera Stable", "Opera", ["opera"]),
            (@"Arc", "Arc", ["Arc"])
        };

        foreach (var (relRoot, label, guards) in browsers)
        {
            ct.ThrowIfCancellationRequested();
            var userDataDir = Path.Combine(ctx.LocalAppData, relRoot, "User Data");
            if (!Directory.Exists(userDataDir))
            {
                userDataDir = Path.Combine(ctx.AppData, relRoot);
                if (!Directory.Exists(userDataDir)) continue;
            }

            try
            {
                ScanChromiumCacheSubDirs(items, userDataDir, label, "浏览器", guards,
                    progress, ref current, ref total, ct, onlyRootLevel: true);

                foreach (var profileDir in Directory.GetDirectories(userDataDir))
                {
                    ct.ThrowIfCancellationRequested();
                    var profileName = Path.GetFileName(profileDir);
                    if (!profileName.Equals("Default", StringComparison.OrdinalIgnoreCase)
                        && !profileName.StartsWith("Profile ", StringComparison.OrdinalIgnoreCase))
                        continue;
                    ScanChromiumCacheSubDirs(items, profileDir, $"{label} {profileName}", "浏览器", guards,
                        progress, ref current, ref total, ct);
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { Debug.WriteLine($"扫描 {label} 多 Profile 缓存失败: {ex.Message}"); }
        }
    }

    internal static void ScanDoubao(
        List<CacheItem> items,
        ScanContext ctx,
        IProgress<(int current, int total, string name)>? progress,
        ref int current,
        ref int total,
        CancellationToken ct)
    {
        var userDataDir = Path.Combine(ctx.LocalAppData, "Doubao", "User Data");
        if (!Directory.Exists(userDataDir)) return;
        string[] guards = ["Doubao"];

        try
        {
            ScanChromiumCacheSubDirs(items, userDataDir, "豆包", "常用软件", guards,
                progress, ref current, ref total, ct, onlyRootLevel: true);

            var hotFixDir = Path.Combine(userDataDir, "hot_fix");
            if (Directory.Exists(hotFixDir))
                AddProfileCacheItem(items, hotFixDir, "豆包", "hot_fix", "常用软件", guards, progress, ref current, ref total);

            foreach (var profileDir in Directory.GetDirectories(userDataDir))
            {
                ct.ThrowIfCancellationRequested();
                var profileName = Path.GetFileName(profileDir);
                if (profileName is "Guest Profile" or "System Profile") continue;
                ScanChromiumCacheSubDirs(items, profileDir, $"豆包 {profileName}", "常用软件", guards,
                    progress, ref current, ref total, ct);
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { Debug.WriteLine($"扫描豆包缓存失败: {ex.Message}"); }
    }

    internal static void ScanAllElectronAndWebView2(
        List<CacheItem> items,
        ScanContext ctx,
        IProgress<(int current, int total, string name)>? progress,
        ref int current,
        ref int total,
        CancellationToken ct)
    {
        ScanAppDataRoot(items, ctx.AppData, progress, ref current, ref total, ct);
        ScanAppDataRoot(items, ctx.LocalAppData, progress, ref current, ref total, ct);
        ScanWebView2Caches(items, ctx, progress, ref current, ref total, ct);
        ScanWebStorageCaches(items, ctx, progress, ref current, ref total, ct);
        ScanLarkProfileCaches(items, ctx, progress, ref current, ref total, ct);
        ScanCodexWebCaches(items, ctx, progress, ref current, ref total, ct);
    }

    /// <summary>
    /// Electron 应用的 WebStorage 按来源分目录（WebStorage\&lt;origin&gt;\CacheStorage）。
    /// 整棵 WebStorage 常被 reportOnly 规则当用户数据保护，导致其中 1GB 级的 HTTP/Service Worker 缓存漏掉；
    /// 这里只把每个来源下的 CacheStorage 等明确缓存目录列为可清理项。
    /// </summary>
    private static void ScanWebStorageCaches(
        List<CacheItem> items,
        ScanContext ctx,
        IProgress<(int current, int total, string name)>? progress,
        ref int current,
        ref int total,
        CancellationToken ct)
    {
        if (!Directory.Exists(ctx.AppData)) return;
        try
        {
            foreach (var app in Directory.GetDirectories(ctx.AppData))
            {
                ct.ThrowIfCancellationRequested();
                var appName = Path.GetFileName(app);
                var webStorage = Path.Combine(app, "WebStorage");
                if (!Directory.Exists(webStorage)) continue;
                string label = KnownAppMap.TryGetValue(appName, out var known)
                    ? $"{known.Label} WebStorage"
                    : $"{appName} WebStorage";
                string category = KnownAppMap.TryGetValue(appName, out var known2) ? known2.Category : "开发与AI";
                string[] guards = KnownAppMap.TryGetValue(appName, out var known3) ? known3.Guards : [appName];
                foreach (var origin in Directory.GetDirectories(webStorage))
                {
                    ct.ThrowIfCancellationRequested();
                    var originName = Path.GetFileName(origin);
                    foreach (var cacheName in new[] { "CacheStorage", "Cache", "Code Cache", "GPUCache", "ScriptCache" })
                    {
                        var dir = Path.Combine(origin, cacheName);
                        if (!Directory.Exists(dir) || AppSettings.IsExcluded(dir) || PathProtection.IsProtected(dir)) continue;
                        AddProfileCacheItem(items, dir, $"{label} {originName}", cacheName, category, guards, progress, ref current, ref total);
                    }
                }
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { Debug.WriteLine($"扫描 WebStorage 缓存失败: {ex.Message}"); }
    }

    /// <summary>飞书 aha 的 profile_explorer 里有 Service Worker CacheStorage 与缓存目录（1GB 级），此前整棵 users 目录被跳过。</summary>
    private static void ScanLarkProfileCaches(
        List<CacheItem> items,
        ScanContext ctx,
        IProgress<(int current, int total, string name)>? progress,
        ref int current,
        ref int total,
        CancellationToken ct)
    {
        var users = Path.Combine(ctx.AppData, "LarkShell", "aha", "users");
        if (!Directory.Exists(users)) return;
        try
        {
            foreach (var user in Directory.GetDirectories(users))
            {
                ct.ThrowIfCancellationRequested();
                var profile = Path.Combine(user, "profile_explorer");
                if (!Directory.Exists(profile)) continue;
                // profile_explorer 整体被 reportOnly 保护；PathProtection 只放行其中明确的 CacheStorage/Cache 子目录
                ScanChromiumCacheSubDirs(items, profile, "飞书 profile_explorer", "常用软件", ["LarkShell", "Feishu"], progress, ref current, ref total, ct);
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { Debug.WriteLine($"扫描飞书 profile_explorer 缓存失败: {ex.Message}"); }
    }

    /// <summary>Codex 桌面版打包在 UWP 容器里（Packages\OpenAI.Codex_*），其网页界面缓存位于 LocalCache\Roaming\Codex\web。</summary>
    private static void ScanCodexWebCaches(
        List<CacheItem> items,
        ScanContext ctx,
        IProgress<(int current, int total, string name)>? progress,
        ref int current,
        ref int total,
        CancellationToken ct)
    {
        var packages = Path.Combine(ctx.LocalAppData, "Packages");
        if (!Directory.Exists(packages)) return;
        try
        {
            foreach (var pkg in Directory.GetDirectories(packages, "OpenAI.Codex_*"))
            {
                ct.ThrowIfCancellationRequested();
                var web = Path.Combine(pkg, "LocalCache", "Roaming", "Codex", "web");
                if (!Directory.Exists(web)) continue;
                foreach (var variant in Directory.GetDirectories(web))
                {
                    ct.ThrowIfCancellationRequested();
                    foreach (var profile in Directory.GetDirectories(variant))
                    {
                        var name = Path.GetFileName(profile);
                        if (!name.Equals("Default", StringComparison.OrdinalIgnoreCase) && !name.StartsWith("Profile ", StringComparison.OrdinalIgnoreCase)) continue;
                        ScanChromiumCacheSubDirs(items, profile, "Codex 网页界面", "开发与AI", ["Codex"], progress, ref current, ref total, ct);
                    }
                }
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { Debug.WriteLine($"扫描 Codex 网页缓存失败: {ex.Message}"); }
    }

    private static void ScanAppDataRoot(
        List<CacheItem> items,
        string root,
        IProgress<(int current, int total, string name)>? progress,
        ref int current,
        ref int total,
        CancellationToken ct)
    {
        if (!Directory.Exists(root)) return;
        DirectoryInfo[] appDirs;
        try { appDirs = new DirectoryInfo(root).GetDirectories(); }
        catch { return; }

        foreach (var appDir in appDirs)
        {
            ct.ThrowIfCancellationRequested();
            if ((appDir.Attributes & FileAttributes.ReparsePoint) != 0) continue;
            var dirName = appDir.Name;
            if (SkipTopDirs.Contains(dirName)) continue;
            if (dirName.EndsWith("-updater", StringComparison.OrdinalIgnoreCase)) continue;
            if (PathProtection.IsProtected(appDir.FullName)) continue;

            string label = dirName;
            string category = "常用软件";
            string[] guards = [dirName];
            bool rootOnly = false;

            if (KnownAppMap.TryGetValue(dirName, out var known))
            {
                label = known.Label;
                category = known.Category;
                guards = known.Guards;
                rootOnly = known.RootOnly;
            }
            else if (!LooksLikeChromiumApp(appDir.FullName))
            {
                continue;
            }

            ScanChromiumCacheSubDirs(items, appDir.FullName, label, category, guards,
                progress, ref current, ref total, ct, onlyRootLevel: rootOnly);

            var nestedUserData = Path.Combine(appDir.FullName, "User Data");
            if (!rootOnly && Directory.Exists(nestedUserData) && !PathProtection.HasLinkedAncestor(nestedUserData))
            {
                ScanChromiumCacheSubDirs(items, nestedUserData, label, category, guards,
                    progress, ref current, ref total, ct, onlyRootLevel: true);
                var def = Path.Combine(nestedUserData, "Default");
                if (Directory.Exists(def))
                    ScanChromiumCacheSubDirs(items, def, label, category, guards,
                        progress, ref current, ref total, ct);
            }
        }
    }

    private static void ScanWebView2Caches(
        List<CacheItem> items,
        ScanContext ctx,
        IProgress<(int current, int total, string name)>? progress,
        ref int current,
        ref int total,
        CancellationToken ct)
    {
        var msDir = Path.Combine(ctx.LocalAppData, "Microsoft");
        if (!Directory.Exists(msDir)) return;

        try
        {
            foreach (var app in Directory.GetDirectories(msDir))
            {
                ct.ThrowIfCancellationRequested();
                var appName = Path.GetFileName(app);
                if (appName.Equals("Edge", StringComparison.OrdinalIgnoreCase)
                    || appName.Equals("Windows", StringComparison.OrdinalIgnoreCase))
                    continue;
                var eb = Path.Combine(app, "EBWebView");
                if (!Directory.Exists(eb)) continue;
                var def = Path.Combine(eb, "Default");
                if (Directory.Exists(def))
                    ScanChromiumCacheSubDirs(items, def, $"{appName} WebView2", "浏览器", [appName],
                        progress, ref current, ref total, ct);
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { }
    }

    internal static void ScanSquirrelOldVersions(
        List<CacheItem> items,
        ScanContext ctx,
        IProgress<(int current, int total, string name)>? progress,
        ref int current,
        ref int total,
        CancellationToken ct)
    {
        if (!Directory.Exists(ctx.LocalAppData)) return;
        string[] knownVendors = ["Discord", "Slack", "Postman", "WhatsApp", "Notion", "Linear"];
        foreach (var vendor in knownVendors)
        {
            ct.ThrowIfCancellationRequested();
            var root = Path.Combine(ctx.LocalAppData, vendor);
            if (!Directory.Exists(root)) continue;
            try
            {
                var versions = new DirectoryInfo(root).GetDirectories("app-*")
                    .Select(d => (Dir: d, Ver: Version.TryParse(d.Name["app-".Length..], out var v) ? v : null))
                    .Where(t => t.Ver != null)
                    .OrderByDescending(t => t.Ver)
                    .ToList();
                if (versions.Count <= 1) continue;

                long oldSize = 0;
                for (int i = 1; i < versions.Count; i++) oldSize += CacheScanner.SumFiles(versions[i].Dir.FullName);
                if (oldSize < MinProfileCacheSize) continue;

                total++;
                current++;
                progress?.Report((current, total, $"{vendor} 旧版本"));
                items.Add(new CacheItem
                {
                    Name = $"{vendor} 旧版本",
                    Category = "常用软件",
                    Path = root,
                    Desc = $"Squirrel 自更新遗留的 {versions.Count - 1} 个旧版本目录（按版本号保留最新）",
                    Risk = RiskLevel.Safe,
                    Exists = true,
                    SizeBytes = oldSize,
                    GuardProcesses = [vendor],
                    RuleCleanMode = "keepNewestSemver"
                });
            }
            catch (OperationCanceledException) { throw; }
            catch { }
        }
    }

    private static bool LooksLikeChromiumApp(string appRoot)
    {
        return Directory.Exists(Path.Combine(appRoot, "Cache"))
            || Directory.Exists(Path.Combine(appRoot, "Code Cache"))
            || Directory.Exists(Path.Combine(appRoot, "GPUCache"))
            || Directory.Exists(Path.Combine(appRoot, "DawnCache"))
            || Directory.Exists(Path.Combine(appRoot, "CachedData"))
            || Directory.Exists(Path.Combine(appRoot, "User Data", "Default", "Cache"));
    }

    internal static void ScanChromiumCacheSubDirs(
        List<CacheItem> items,
        string parentDir,
        string label,
        string category,
        string[] guards,
        IProgress<(int current, int total, string name)>? progress,
        ref int current,
        ref int total,
        CancellationToken ct,
        bool onlyRootLevel = false)
    {
        try
        {
            foreach (var subDir in Directory.GetDirectories(parentDir))
            {
                ct.ThrowIfCancellationRequested();
                var subName = Path.GetFileName(subDir);
                if (AppSettings.IsExcluded(subDir) || PathProtection.HasLinkedAncestor(subDir)) continue;

                if (ChromiumCacheDirNames.Contains(subName))
                {
                    if (!PathProtection.IsProtected(subDir))
                        AddProfileCacheItem(items, subDir, label, subName, category, guards, progress, ref current, ref total);
                    continue;
                }

                if (UserDataDirNames.Contains(subName))
                {
                    AddUserDataReportItem(items, subDir, label, subName, progress, ref current, ref total);
                    continue;
                }

                if (!onlyRootLevel && subName.Equals("Service Worker", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var swSub in Directory.GetDirectories(subDir))
                    {
                        ct.ThrowIfCancellationRequested();
                        var swName = Path.GetFileName(swSub);
                        if (ChromiumCacheDirNames.Contains(swName) && !PathProtection.IsProtected(swSub))
                            AddProfileCacheItem(items, swSub, label, swName, category, guards, progress, ref current, ref total);
                    }
                }
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { Debug.WriteLine($"扫描 {label} 缓存子目录失败: {ex.Message}"); }
    }

    private static void AddProfileCacheItem(
        List<CacheItem> items,
        string cacheDir,
        string label,
        string dirName,
        string category,
        string[] guards,
        IProgress<(int current, int total, string name)>? progress,
        ref int current,
        ref int total)
    {
        long size = CacheScanner.SumFiles(cacheDir);
        if (size < MinProfileCacheSize) return;

        total++;
        current++;
        var itemName = $"{label} {CacheDirSuffix(dirName)}";
        progress?.Report((current, total, itemName));
        items.Add(new CacheItem
        {
            Name = itemName,
            Category = category,
            Path = cacheDir,
            Desc = guards.Length > 0
                ? $"应用缓存子目录，清理后自动重建，不影响登录状态（守卫进程：{string.Join("/", guards)}）"
                : "应用缓存子目录，清理后自动重建，不影响登录状态",
            Risk = RiskLevel.Safe,
            Exists = true,
            SizeBytes = size,
            GuardProcesses = [.. guards]
        });
    }

    private static void AddUserDataReportItem(
        List<CacheItem> items,
        string dataDir,
        string label,
        string dirName,
        IProgress<(int current, int total, string name)>? progress,
        ref int current,
        ref int total)
    {
        long size = CacheScanner.SumFiles(dataDir);
        if (size < MinUserDataReportSize) return;

        total++;
        current++;
        progress?.Report((current, total, $"{label} {dirName}"));
        items.Add(new CacheItem
        {
            Name = $"{label} {dirName}（用户数据）",
            Category = "只读报告",
            Path = dataDir,
            Desc = "应用数据目录，含登录态/账号文档等用户数据，只读报告不清理；确认不需要后可手动删除",
            Risk = RiskLevel.Warn,
            Exists = true,
            SizeBytes = size,
            RuleCleanMode = "reportOnly"
        });
    }

    private static string CacheDirSuffix(string dirName) => dirName.ToLowerInvariant() switch
    {
        "cache" => "缓存",
        "code cache" => "代码缓存",
        "gpucache" or "dawncache" or "dawnwebgpucache" or "dawngraphitecache" or "graphitedawncache" => "GPU 缓存",
        "cachestorage" => "SW 缓存",
        "scriptcache" => "SW 脚本缓存",
        "grshadercache" or "shadercache" => "着色器缓存",
        "gecko_cache" => "Gecko 缓存",
        "extensions_crx_cache" or "component_crx_cache" or "cachedextensionvsixs" => "扩展包缓存",
        "cacheddata" => "数据缓存",
        "crashpad" => "崩溃转储",
        "ondeviceheadsuggestmodel" or "optguideondevicemodel" or "optimizationguidepredictionmodels" => "内置AI模型",
        "wasmttsengine" or "hyphen-data" => "组件缓存",
        "hot_fix" => "热更新缓存",
        _ => "缓存"
    };
}
