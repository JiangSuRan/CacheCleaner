//! 安全校验：扫描与删除的唯一入口。
//!
//! 逐条移植旧版 CacheCleaner 的 `Core\PathSafety.cs`（全局拒绝表与允许子路径白名单）
//! 与 `PathProtection.cs`（reportOnly 根、agent neverTouch、LocalHistory 段、链接祖先拦截）。

use std::path::{Component, Path, PathBuf};

use cleanx_model::{CleanAction, Rule};

use crate::paths::{
    depth, has_linked_ancestor, is_clean_absolute, is_reparse, is_within_ci, norm_key,
};
use crate::sysctx::SystemCtx;

/// 校验结论。
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum Verdict {
    Allow,
    /// 拒绝原因，人类可读。
    Deny(String),
}

/// `PathSafety.cs` 的 CriticalExactOrSubtreeDeny：整体拒绝（含其子树）的路径。
fn critical_subtree_denies(ctx: &SystemCtx) -> Vec<PathBuf> {
    let windows = ctx.windows_dir.clone().unwrap_or_default();
    let sysroot = ctx.drive_root.clone().unwrap_or_default();
    let mut out = vec![
        windows.join("System32").join("config"),
        windows.join("System32").join("drivers"),
        windows.join("SysWOW64"),
        windows.join("WinSxS"),
        windows.join("Boot"),
        windows.join("Fonts"),
        windows.join("SystemApps"),
        windows.join("servicing"),
        windows.join("Registration"),
    ];
    out.extend([
        sysroot.join("Program Files"),
        sysroot.join("Program Files (x86)"),
        sysroot.join("System Volume Information"),
        sysroot.join("Recovery"),
    ]);
    out
}

/// `PathSafety.cs` 的 AllowedWindowsSubPaths。
fn allowed_windows_subpaths(ctx: &SystemCtx) -> Vec<PathBuf> {
    let windows = ctx.windows_dir.clone().unwrap_or_default();
    vec![
        windows.join("Temp"),
        windows.join("Prefetch"),
        windows.join("Minidump"),
        windows.join("LiveKernelReports"),
        windows.join("Logs"),
        windows.join("Panther"),
        windows.join("SoftwareDistribution"),
        windows.join("Memory.dmp"),
        windows.join(r"ServiceProfiles\LocalService\AppData\Local\FontCache"),
        windows.join(r"System32\SleepStudy"),
    ]
}

/// `PathSafety.cs` 的 AllowedProgramDataSubPaths。
fn allowed_programdata_subpaths(ctx: &SystemCtx) -> Vec<PathBuf> {
    let pd = ctx.program_data.clone().unwrap_or_default();
    vec![
        pd.join(r"Microsoft\Windows\WER"),
        pd.join(r"Microsoft\Windows Defender\Support"),
        pd.join(r"Microsoft\Windows Defender\Scans\History"),
        pd.join(r"Microsoft\Windows Defender\Definition Updates\Backup"),
        pd.join(r"NVIDIA Corporation\Downloader"),
        pd.join(r"NVIDIA Corporation\NV_Cache"),
        pd.join("AMD"),
        pd.join(r"USOShared\Logs"),
        pd.join(r"Chocolatey\cache"),
        pd.join(r"Thunder Network\XLLiveUD\Download"),
        pd.join(r"Anaconda3\pkgs"),
        pd.join(r"Miniconda3\pkgs"),
    ]
}

/// `PathSafety.cs` 的 AllowedDriveRootPaths。
fn allowed_drive_root_paths(ctx: &SystemCtx) -> Vec<PathBuf> {
    let sysroot = ctx.drive_root.clone().unwrap_or_default();
    vec![
        sysroot.join("$Recycle.Bin"),
        sysroot.join("NVIDIA"),
        sysroot.join("AMD"),
        sysroot.join(r"Intel\Logs"),
        sysroot.join("anaconda3"),
        sysroot.join("miniconda3"),
    ]
}

/// Chromium 类可再生缓存目录名（`PathProtection.IsRegenerableCacheInsideProtected`）。
const CACHE_DIR_NAMES: [&str; 6] = [
    "cachestorage",
    "cache",
    "code cache",
    "gpucache",
    "dawncache",
    "scriptcache",
];

/// reportOnly 用户数据根内仍放行的可再生缓存子目录。
fn is_regenerable_cache_inside_protected(full: &Path) -> bool {
    let segments: Vec<String> = norm_key(full).split('\\').map(str::to_string).collect();
    for i in 1..segments.len() {
        if !CACHE_DIR_NAMES.contains(&segments[i].as_str()) {
            continue;
        }
        for segment in &segments[..i] {
            if matches!(
                segment.as_str(),
                "webstorage" | "profile_explorer" | "service worker"
            ) {
                return true;
            }
        }
    }
    false
}

/// 收集全局保护根：reportOnly 规则的目标 + agent neverTouch 的绝对路径。
pub fn collect_protected_roots(rules: &[Rule]) -> Vec<PathBuf> {
    let mut out = Vec::new();
    for rule in rules {
        if rule.spec.clean == CleanAction::ReportOnly {
            out.extend(rule.targets.iter().cloned());
        }
        out.extend(rule.never_touch.iter().cloned());
    }
    out
}

/// 结构不变量检查。返回 Some(原因) 表示拒绝。
fn structural_check(rule: &Rule, target: &Path, ctx: &SystemCtx) -> Option<String> {
    if !is_clean_absolute(target) {
        return Some("不是不带 . 或 .. 的绝对路径".to_string());
    }
    let key = norm_key(target);
    if key.len() <= 3 {
        return Some("盘符根目录".to_string());
    }
    // 不是任何基址目录自身
    let bases: Vec<PathBuf> = [
        ctx.local_app_data.clone(),
        ctx.app_data.clone(),
        ctx.local_low.clone(),
        ctx.user_profile.clone(),
        ctx.windows_dir.clone(),
        ctx.program_data.clone(),
        ctx.drive_root.clone(),
    ]
    .into_iter()
    .flatten()
    .collect();
    if bases.iter().any(|base| norm_key(base) == key) {
        return Some("基址目录本身".to_string());
    }
    // 个人文件夹（桌面、文档、下载……）的根目录只允许“只删匹配文件”的规则当作目标。
    // 一条“删目录内容”的规则若指向桌面本身，会清空整个桌面。
    let is_folder_root = ctx
        .known_folders
        .iter()
        .any(|(_, dir)| norm_key(dir) == key);
    if is_folder_root && rule.spec.clean != CleanAction::Files {
        return Some("个人文件夹的根目录本身".to_string());
    }
    // 距盘根至少三级；显式允许白名单（回收站、驱动解压残留等）不受此限制
    if depth(target) < 3 {
        let whitelisted = allowed_drive_root_paths(ctx)
            .iter()
            .chain(allowed_windows_subpaths(ctx).iter())
            .chain(allowed_programdata_subpaths(ctx).iter())
            .any(|allowed| is_within_ci(target, allowed));
        if !whitelisted {
            return Some("距盘根不足三级".to_string());
        }
    }
    None
}

fn has_local_history_segment(path: &Path) -> bool {
    path.components().any(|component| {
        matches!(component, Component::Normal(name) if name.to_string_lossy().eq_ignore_ascii_case("localhistory"))
    })
}

/// 小写键 `key` 是否等于 `root` 或位于其之下。
fn key_within(key: &str, root: &str) -> bool {
    key == root || key.strip_prefix(root).is_some_and(|rest| rest.starts_with('\\'))
}

/// 保护根的小写键，供逐文件计量时反复比对。
pub fn protected_keys(ctx: &SystemCtx) -> Vec<String> {
    ctx.protected_roots.iter().map(|root| norm_key(root)).collect()
}

/// `PathProtection.IsProtected`：路径命中任一保护根（可再生缓存例外）。
fn is_protected(full: &Path, protected_roots: &[PathBuf]) -> bool {
    // 先看是否真有保护根命中，再看可再生缓存的例外：例外只会把“命中”改回“不命中”。
    if protected_roots.is_empty() {
        return false;
    }
    let key = norm_key(full);
    protected_roots.iter().any(|root| key_within(&key, &norm_key(root)))
        && !is_regenerable_cache_inside_protected(full)
}

/// 同 [`is_protected_path`]，但保护根已预先规范化。计量时要对每个文件查一次，
/// 保护根有几十个，逐个规范化会让大目录的计量慢上好几倍。
pub fn is_protected_keyed(full: &Path, keys: &[String]) -> bool {
    has_local_history_segment(full)
        || (keys.iter().any(|root| key_within(&norm_key(full), root))
            && !is_regenerable_cache_inside_protected(full))
}

/// 路径是否属于受保护的用户数据：含 LocalHistory 段，或落在保护根之下（可再生缓存例外）。
/// 计量与删除都对每一个文件、每一个子目录调用它，保护因此下沉到条目一级。
pub fn is_protected_path(path: &Path, ctx: &SystemCtx) -> bool {
    has_local_history_segment(path) || is_protected(path, &ctx.protected_roots)
}

/// `dir` 之下是否存在保护根。有则不能把这个目录整体删除或送回收站。
pub fn has_protected_descendant(dir: &Path, ctx: &SystemCtx) -> bool {
    ctx.protected_roots.iter().any(|root| is_within_ci(root, dir))
}

/// 扫描“仅报告”规则时的轻量校验。只读计量不删除，不需要完整的清理校验。
pub fn check_measure_target(target: &Path) -> Verdict {
    if !is_clean_absolute(target) {
        return Verdict::Deny("不是不带 . 或 .. 的绝对路径".to_string());
    }
    if norm_key(target).len() <= 3 {
        return Verdict::Deny("盘符根目录".to_string());
    }
    Verdict::Allow
}

/// 安全校验唯一入口。扫描计量与删除执行都必须先经过这里。
pub fn check_target(rule: &Rule, target: &Path, excluded: &[PathBuf], ctx: &SystemCtx) -> Verdict {
    // 1. 用户排除列表
    if excluded.iter().any(|ex| is_within_ci(target, ex)) {
        return Verdict::Deny("命中用户排除列表".to_string());
    }
    // 4. 结构不变量
    if let Some(reason) = structural_check(rule, target, ctx) {
        return Verdict::Deny(reason);
    }
    // 2a. agent neverTouch
    if rule.never_touch.iter().any(|root| is_within_ci(target, root)) {
        return Verdict::Deny("agent 保护的路径（neverTouch）".to_string());
    }
    // 2b. LocalHistory 段
    if has_local_history_segment(target) {
        return Verdict::Deny("路径包含 LocalHistory 段".to_string());
    }
    // 2c. 任一祖先是链接或联接点，绝不跟随
    if has_linked_ancestor(target) {
        return Verdict::Deny("祖先目录包含链接或联接点".to_string());
    }
    if is_reparse(target) {
        return Verdict::Deny("目标本身是链接或联接点".to_string());
    }
    // 3. 全局硬拒绝（先于允许白名单，与 C# 顺序一致）
    let windows = match &ctx.windows_dir {
        Some(dir) => dir.clone(),
        None => return Verdict::Deny("无法定位 Windows 目录".to_string()),
    };
    let users_root = ctx
        .drive_root
        .clone()
        .unwrap_or_default()
        .join("Users");
    let key = norm_key(target);
    let mut winsxs_exact_command = false;
    if key == norm_key(&windows)
        || ctx
            .program_data
            .as_ref()
            .map(|pd| key == norm_key(pd))
            .unwrap_or(false)
        || key == norm_key(&users_root)
    {
        return Verdict::Deny("系统关键目录".to_string());
    }
    for denied in critical_subtree_denies(ctx) {
        if is_within_ci(target, &denied) {
            // WinSxS 根本身：仅 exact 匹配且规则是命令式（DISM）时放行，
            // 子目录与仿冒路径一律不放宽（移植 IsWinSxsRootPath 语义）。
            if norm_key(&denied) == norm_key(&windows.join("WinSxS"))
                && key == norm_key(&windows.join("WinSxS"))
                && rule.spec.clean == CleanAction::Command
            {
                // 放行给 DISM 命令，文件级删除仍然拒绝。
                winsxs_exact_command = true;
            } else {
                return Verdict::Deny("系统关键子树".to_string());
            }
        }
    }
    if is_within_ci(target, &windows.join("System32"))
        && !is_within_ci(target, &windows.join(r"System32\SleepStudy"))
    {
        return Verdict::Deny("System32 子树".to_string());
    }
    // WinSxS 根 exact 匹配 + 命令式：直接放行（DISM 专用），不走后续白名单
    if winsxs_exact_command {
        return Verdict::Allow;
    }
    // 保护根（reportOnly 目标 + neverTouch，全局），可再生缓存例外
    if is_protected(target, &ctx.protected_roots) {
        return Verdict::Deny("仅报告的保护路径".to_string());
    }
    // 允许白名单
    for base in [&ctx.user_profile, &ctx.local_app_data, &ctx.app_data]
        .into_iter()
        .flatten()
    {
        // 严格在基址之下（不含基址自身；基址自身已在结构检查拒绝）
        if norm_key(base) != key && is_within_ci(target, base) {
            return Verdict::Allow;
        }
    }
    if is_within_ci(target, &users_root) && depth(target) >= 4 {
        return Verdict::Allow;
    }
    for allowed in allowed_windows_subpaths(ctx) {
        if is_within_ci(target, &allowed) {
            return Verdict::Allow;
        }
    }
    for allowed in allowed_programdata_subpaths(ctx) {
        if is_within_ci(target, &allowed) {
            return Verdict::Allow;
        }
    }
    for allowed in allowed_drive_root_paths(ctx) {
        if is_within_ci(target, &allowed) {
            return Verdict::Allow;
        }
    }
    Verdict::Deny("不在任何允许范围内".to_string())
}

#[cfg(test)]
pub(crate) mod testing {
    use crate::sysctx::SystemCtx;
    use cleanx_model::RuleBase;

    /// 测试用假环境：temp 下的 user、windows、programData、盘根替身。
    pub fn fake_ctx(root: &std::path::Path) -> SystemCtx {
        let mut ctx = SystemCtx::default();
        ctx.set_base(RuleBase::UserProfile, root.join("Users\\alice"));
        ctx.set_base(RuleBase::LocalAppData, root.join("Users\\alice\\AppData\\Local"));
        ctx.set_base(RuleBase::AppData, root.join("Users\\alice\\AppData\\Roaming"));
        ctx.set_base(RuleBase::LocalLow, root.join("Users\\alice\\AppData\\LocalLow"));
        ctx.set_base(RuleBase::Windows, root.join("Windows"));
        ctx.set_base(RuleBase::ProgramData, root.join("ProgramData"));
        ctx.set_base(RuleBase::DriveRoot, root.to_path_buf());
        ctx
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use cleanx_model::{CleaningRule, RiskLevel, RuleBase, RuleKind, RuleSource};

    fn base_spec() -> CleaningRule {
        CleaningRule {
            name: "测试规则".into(),
            category: "测试".into(),
            base: Some(RuleBase::LocalAppData),
            path: Some("foo".into()),
            desc: String::new(),
            risk: RiskLevel::Safe,
            kind: RuleKind::Path,
            clean: CleanAction::Directory,
            files_patterns: vec![],
            min_age_days: None,
            recursive: false,
            skip_size: false,
            never_auto_check: false,
            command: None,
            command_timeout_ms: None,
            guard_processes: vec![],
            class: None,
        }
    }

    fn rule_with(ctx: &SystemCtx, base: RuleBase, rel: &str) -> (Rule, PathBuf) {
        let mut spec = base_spec();
        spec.base = Some(base);
        spec.path = Some(rel.into());
        let target = ctx.base(base).unwrap().join(rel);
        (
            Rule {
                id: "builtin:1".into(),
                spec,
                source: RuleSource::Builtin,
                targets: vec![target.clone()],
                never_touch: vec![],
                needs_admin: false,
            },
            target,
        )
    }

    #[test]
    fn allows_under_user_profile_but_not_base_itself() {
        let root = std::env::temp_dir().join(format!("cleanx-safety-{}", std::process::id()));
        std::fs::create_dir_all(&root).unwrap();
        let ctx = testing::fake_ctx(&root);
        let (rule, target) = rule_with(&ctx, RuleBase::LocalAppData, r"foo\bar");
        assert_eq!(check_target(&rule, &target, &[], &ctx), Verdict::Allow);
        // 基址自身
        let local = ctx.base(RuleBase::LocalAppData).unwrap().clone();
        assert!(matches!(
            check_target(&rule, &local, &[], &ctx),
            Verdict::Deny(_)
        ));
        std::fs::remove_dir_all(&root).ok();
    }

    #[test]
    fn denies_critical_system_paths() {
        let root = std::env::temp_dir().join(format!("cleanx-safety2-{}", std::process::id()));
        std::fs::create_dir_all(&root).unwrap();
        let ctx = testing::fake_ctx(&root);
        let cases = [
            (RuleBase::Windows, r"System32\config"),
            (RuleBase::Windows, r"System32\drivers"),
            (RuleBase::Windows, r"SysWOW64\ anything"),
            (RuleBase::Windows, r"WinSxS"),
            (RuleBase::Windows, r"Boot"),
            (RuleBase::Windows, r"Fonts"),
            (RuleBase::Windows, r"SystemApps"),
            (RuleBase::Windows, r"servicing"),
            (RuleBase::Windows, r"Registration"),
            (RuleBase::DriveRoot, r"Program Files"),
            (RuleBase::DriveRoot, r"Program Files (x86)"),
            (RuleBase::DriveRoot, r"System Volume Information"),
            (RuleBase::DriveRoot, r"Recovery"),
            (RuleBase::DriveRoot, r"Users"),
            (RuleBase::Windows, r"System32"),
        ];
        for (base, rel) in cases {
            let (rule, target) = rule_with(&ctx, base, rel);
            assert!(
                matches!(check_target(&rule, &target, &[], &ctx), Verdict::Deny(_)),
                "应拒绝 {rel}"
            );
        }
        std::fs::remove_dir_all(&root).ok();
    }

    #[test]
    fn denies_system32_but_allows_sleepstudy_and_windows_temp() {
        let root = std::env::temp_dir().join(format!("cleanx-safety3-{}", std::process::id()));
        std::fs::create_dir_all(&root).unwrap();
        let ctx = testing::fake_ctx(&root);
        // System32 深处
        let (rule, target) = rule_with(&ctx, RuleBase::Windows, r"System32\wbem\x");
        assert!(matches!(
            check_target(&rule, &target, &[], &ctx),
            Verdict::Deny(_)
        ));
        // SleepStudy 例外
        let (rule, target) = rule_with(&ctx, RuleBase::Windows, r"System32\SleepStudy");
        assert_eq!(check_target(&rule, &target, &[], &ctx), Verdict::Allow);
        // Windows\Temp 例外
        let (rule, target) = rule_with(&ctx, RuleBase::Windows, r"Temp");
        assert_eq!(check_target(&rule, &target, &[], &ctx), Verdict::Allow);
        // Windows 其它位置
        let (rule, target) = rule_with(&ctx, RuleBase::Windows, r"SomethingElse");
        assert!(matches!(
            check_target(&rule, &target, &[], &ctx),
            Verdict::Deny(_)
        ));
        std::fs::remove_dir_all(&root).ok();
    }

    #[test]
    fn allows_programdata_and_drive_root_whitelists() {
        let root = std::env::temp_dir().join(format!("cleanx-safety4-{}", std::process::id()));
        std::fs::create_dir_all(&root).unwrap();
        let ctx = testing::fake_ctx(&root);
        let cases = [
            (RuleBase::ProgramData, r"Microsoft\Windows\WER"),
            (RuleBase::ProgramData, r"Chocolatey\cache"),
            (RuleBase::ProgramData, r"USOShared\Logs"),
            (RuleBase::DriveRoot, r"$Recycle.Bin\S-1-5-18"),
            (RuleBase::DriveRoot, r"NVIDIA"),
            (RuleBase::DriveRoot, r"Intel\Logs"),
        ];
        for (base, rel) in cases {
            let (rule, target) = rule_with(&ctx, base, rel);
            assert_eq!(
                check_target(&rule, &target, &[], &ctx),
                Verdict::Allow,
                "应放行 {rel}"
            );
        }
        // ProgramData 其它位置拒绝
        let (rule, target) = rule_with(&ctx, RuleBase::ProgramData, r"Random\Thing");
        assert!(matches!(
            check_target(&rule, &target, &[], &ctx),
            Verdict::Deny(_)
        ));
        std::fs::remove_dir_all(&root).ok();
    }

    #[test]
    fn denies_excluded_localhistory_and_never_touch() {
        let root = std::env::temp_dir().join(format!("cleanx-safety5-{}", std::process::id()));
        std::fs::create_dir_all(&root).unwrap();
        let ctx = testing::fake_ctx(&root);
        // 排除列表
        let (rule, target) = rule_with(&ctx, RuleBase::LocalAppData, r"foo\bar");
        let excluded = vec![ctx.base(RuleBase::LocalAppData).unwrap().join("foo")];
        assert!(matches!(
            check_target(&rule, &target, &excluded, &ctx),
            Verdict::Deny(_)
        ));
        // LocalHistory 段
        let (rule, target) = rule_with(&ctx, RuleBase::LocalAppData, r"foo\LocalHistory\x");
        assert!(matches!(
            check_target(&rule, &target, &[], &ctx),
            Verdict::Deny(_)
        ));
        // neverTouch
        let (mut rule, target) = rule_with(&ctx, RuleBase::LocalAppData, r"foo\config");
        rule.never_touch = vec![ctx.base(RuleBase::LocalAppData).unwrap().join("foo\\config")];
        assert!(matches!(
            check_target(&rule, &target, &[], &ctx),
            Verdict::Deny(_)
        ));
        // 结构：相对路径
        let (rule, _) = rule_with(&ctx, RuleBase::LocalAppData, r"foo");
        assert!(matches!(
            check_target(&rule, Path::new(r"foo\bar"), &[], &ctx),
            Verdict::Deny(_)
        ));
        // 结构：.. 段
        assert!(matches!(
            check_target(&rule, &ctx.base(RuleBase::LocalAppData).unwrap().join(r"..\x"), &[], &ctx),
            Verdict::Deny(_)
        ));
        std::fs::remove_dir_all(&root).ok();
    }

    #[test]
    fn denies_linked_ancestor_with_real_junction() {
        let root = std::env::temp_dir().join(format!("cleanx-safety6-{}", std::process::id()));
        let base = root.join("Users\\alice");
        std::fs::create_dir_all(&base).unwrap();
        let real = base.join("real");
        std::fs::create_dir_all(&real).unwrap();
        let link = base.join("link");
        let output = std::process::Command::new("cmd")
            .args(["/C", "mklink", "/J"])
            .arg(&link)
            .arg(&real)
            .output()
            .expect("mklink 应可用");
        if !output.status.success() {
            // 联接点创建失败（权限等）则跳过本测试
            std::fs::remove_dir_all(&root).ok();
            return;
        }
        let ctx = testing::fake_ctx(&root);
        let mut spec = base_spec();
        spec.base = Some(RuleBase::UserProfile);
        spec.path = Some("link\\inner".into());
        let rule = Rule {
            id: "builtin:2".into(),
            spec,
            source: RuleSource::Builtin,
            targets: vec![base.join("link\\inner")],
            never_touch: vec![],
            needs_admin: false,
        };
        let verdict = check_target(&rule, &base.join("link\\inner"), &[], &ctx);
        assert!(matches!(verdict, Verdict::Deny(_)));
        // 清理联接点（只删联接点本身，不动 real）
        let _ = std::fs::remove_dir(&link);
        std::fs::remove_dir_all(&root).ok();
    }

    #[test]
    fn denies_report_only_protected_root_but_allows_regenerable_cache() {
        let root = std::env::temp_dir().join(format!("cleanx-safety7-{}", std::process::id()));
        std::fs::create_dir_all(&root).unwrap();
        let mut ctx = testing::fake_ctx(&root);
        let mut spec = base_spec();
        spec.clean = CleanAction::ReportOnly;
        spec.base = Some(RuleBase::AppData);
        spec.path = Some(r"Positron\WebStorage".into());
        let protected_root = ctx.base(RuleBase::AppData).unwrap().join(r"Positron\WebStorage");
        let mut rule = Rule {
            id: "builtin:3".into(),
            spec,
            source: RuleSource::Builtin,
            targets: vec![protected_root.clone()],
            never_touch: vec![],
            needs_admin: false,
        };
        ctx.protected_roots = vec![protected_root.clone()];
        // reportOnly 目标自身：结构检查放过、保护根拒绝
        assert!(matches!(
            check_target(&rule, &protected_root, &[], &ctx),
            Verdict::Deny(_)
        ));
        // 其下的用户状态拒绝
        let user_state = protected_root.join("IndexedDB");
        assert!(matches!(
            check_target(&rule, &user_state, &[], &ctx),
            Verdict::Deny(_)
        ));
        // 但明确的可再生缓存放行
        let cache = protected_root.join(r"Service Worker\CacheStorage");
        rule.never_touch.clear();
        assert_eq!(check_target(&rule, &cache, &[], &ctx), Verdict::Allow);
        std::fs::remove_dir_all(&root).ok();
    }

    #[test]
    fn winsxs_command_exact_match_allowed_but_child_denied() {
        let root = std::env::temp_dir().join(format!("cleanx-safety8-{}", std::process::id()));
        std::fs::create_dir_all(&root).unwrap();
        let ctx = testing::fake_ctx(&root);
        let mut spec = base_spec();
        spec.clean = CleanAction::Command;
        spec.command = Some("Dism /Online /Cleanup-Image /StartComponentCleanup".into());
        spec.base = Some(RuleBase::Windows);
        spec.path = Some(r"WinSxS".into());
        let winsxs = ctx.base(RuleBase::Windows).unwrap().join("WinSxS");
        let rule = Rule {
            id: "builtin:4".into(),
            spec,
            source: RuleSource::Builtin,
            targets: vec![winsxs.clone()],
            never_touch: vec![],
            needs_admin: true,
        };
        assert_eq!(check_target(&rule, &winsxs, &[], &ctx), Verdict::Allow);
        // 非 command 规则即使 exact 也不放行
        let mut file_rule = rule.clone();
        file_rule.spec.clean = CleanAction::Directory;
        assert!(matches!(check_target(&file_rule, &winsxs, &[], &ctx), Verdict::Deny(_)));
        // 子目录仍是关键子树
        let child = winsxs.join("amd64");
        assert!(matches!(
            check_target(&rule, &child, &[], &ctx),
            Verdict::Deny(_)
        ));
        std::fs::remove_dir_all(&root).ok();
    }
}
