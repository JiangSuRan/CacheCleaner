//! 特征识别的回归测试。应用数据区是临时目录里搭出来的替身，绝不扫描真实路径。
//!
//! 里面的“名字对、内容不对”几组，都是在本机只读实扫时真碰到过的误报。

mod common;

use std::collections::{BTreeMap, BTreeSet};
use std::path::{Path, PathBuf};
use std::sync::atomic::AtomicBool;
use std::sync::Mutex;

use cleanx_core::discover::{self, classify, Kind, CATEGORY};
use cleanx_core::paths::norm_key;
use cleanx_core::sysctx::SystemCtx;
use cleanx_model::{DeleteMode, ItemStatus, Rule, RuleBase, RuleSource, RiskLevel, ScanOptions};

use common::*;

const MB: usize = 1024 * 1024;

fn options() -> ScanOptions {
    ScanOptions {
        temp_retention_days: 1,
        ..ScanOptions::default()
    }
}

fn find<'a>(rules: &'a [Rule], name: &str) -> Option<&'a Rule> {
    rules.iter().find(|rule| rule.spec.name == name)
}

fn names(rules: &[Rule]) -> Vec<String> {
    let mut names: Vec<String> = rules.iter().map(|rule| rule.spec.name.clone()).collect();
    names.sort();
    names
}

fn has_target(rules: &[Rule], path: &Path) -> bool {
    let key = norm_key(path);
    rules
        .iter()
        .any(|rule| rule.targets.iter().any(|target| norm_key(target) == key))
}

/// 在临时目录里搭一片应用数据区：几个应用、几种缓存、几处不该碰的东西。
/// 自动发现的条目要满 1 MB 才进列表，所以该出现的那几个都写得比 1 MB 大一点。
fn layout(root: &Path) -> SystemCtx {
    let ctx = SystemCtx::fake(root);
    let local = ctx.base(RuleBase::LocalAppData).unwrap();
    let roaming = ctx.base(RuleBase::AppData).unwrap();

    // AcmeApp：结构完整的 Chromium 式缓存、有新有旧的日志、临时文件
    write_file(&local.join(r"AcmeApp\Cache\index"), 10);
    write_file(&local.join(r"AcmeApp\Cache\f_0123456789abcdef"), 2 * MB);
    write_file(&local.join(r"AcmeApp\Cache\data_0"), 50);
    write_file(&local.join(r"AcmeApp\logs\app.log"), MB + 200);
    age_file(&local.join(r"AcmeApp\logs\app.log"), 3);
    write_file(&local.join(r"AcmeApp\logs\today.log"), 20);
    write_file(&local.join(r"AcmeApp\Temp\old.tmp"), MB + 300);
    age_file(&local.join(r"AcmeApp\Temp\old.tmp"), 5);

    // 装着数据库、文档、浏览器用户数据的缓存目录，空缓存：都该被排除
    write_file(&local.join(r"AcmeApp\state\user.db"), 40);
    write_file(&local.join(r"DbApp\Cache\sessions.db"), 30);
    write_file(&local.join(r"DocsApp\Cache\report.docx"), 60);
    write_file(&local.join(r"StateApp\Cache\Local Storage\data.ldb"), 35);
    std::fs::create_dir_all(local.join(r"EmptyApp\Cache\nested")).unwrap();

    // 名字对、内容不对。
    // 某个应用自带的 SDK 里有个 data\logs；R 包自带一个 cache 示例数据目录。
    write_file(
        &local.join(r"BundleApp\_internal\botocore\data\logs\endpoint-rule-set-1.json.gz"),
        3 * MB,
    );
    write_file(&local.join(r"Rpkg\win-library\4.5\mboost\cache\bodyfat_benchmarks.rda"), 2 * MB);
    // 随应用打包的脚本混在缓存目录里
    write_file(&local.join(r"ProgApp\cache\helper.py"), 2 * MB);
    write_file(&local.join(r"ProgApp\cache\f_0123456789abcdef"), 10);
    // 扩展注册表数据库放在一个叫 cache 的目录里
    write_file(&local.join(r"Lo\4\user\uno_packages\cache\registry\backenddb.xml"), 2 * MB);
    // 叫日志目录，里面却近一半是待上报的状态文件
    write_file(&local.join(r"MixedApp\logs\clearcut_offline_queue.json"), MB + 5);
    write_file(&local.join(r"MixedApp\logs\a.log"), 5);
    write_file(&local.join(r"MixedApp\logs\b.log"), 5);
    // 用户留的备份：搬去 D 盘之前的数据，里面的日志再像垃圾也不动
    write_file(
        &local.join(r"Kept\My Data.before-D-move-20261025\logs\shell.log"),
        3 * MB,
    );
    // 像日志的日志：轮转出来的、没扩展名的、扩展名里带 log 的
    write_file(&local.join(r"Rotated\logs\main.log"), MB);
    write_file(&local.join(r"Rotated\logs\main.log.1"), 10);
    write_file(&local.join(r"Rotated\logs\CMLog_134415278964"), 10);
    write_file(&local.join(r"Rotated\logs\netmain-0.alaudalog"), 10);

    // 厂商目录下面的应用按第二层归组；用户数据不是缓存
    write_file(&local.join(r"Google\Chrome\User Data\Default\Cache\index"), 5);
    write_file(
        &local.join(r"Google\Chrome\User Data\Default\Cache\f_abcdef0123456789"),
        MB + 400,
    );
    write_file(
        &local.join(r"Google\Chrome\User Data\Default\Code Cache\js\index"),
        5,
    );
    write_file(
        &local.join(r"Google\Chrome\User Data\Default\Code Cache\js\0123456789abcdef0123456789abcdef"),
        80,
    );
    write_file(
        &local.join(r"Google\Chrome\User Data\Default\Local Storage\leveldb\data.ldb"),
        70,
    );
    // 系统组件的数据区、本地历史：绕开，不进去
    write_file(&local.join(r"Microsoft\Windows\Caches\index"), 5);
    write_file(&local.join(r"Microsoft\Windows\Caches\f_0000000000000000"), 999);
    // 不到 1 MB：识别得出，但不进列表
    write_file(&local.join(r"Microsoft\Edge\User Data\Default\Cache\data_0"), 130);
    write_file(&local.join(r"Code\User\History\abc\doc.txt"), 80);

    // UWP 应用按包名族归组
    write_file(
        &local.join(r"Packages\OpenAI.Codex_8weky\LocalCache\Local\Codex\Logs\a.log"),
        70,
    );
    age_file(
        &local.join(r"Packages\OpenAI.Codex_8weky\LocalCache\Local\Codex\Logs\a.log"),
        2,
    );

    // 日志全是今天的：识别得出，但扫描时不该占一行
    write_file(&local.join(r"QuietApp\logs\today.log"), 30);

    // 漫游区
    write_file(&roaming.join(r"Cursor\Cache\index"), 4);
    write_file(&roaming.join(r"Cursor\Cache\data_1"), 120);
    ctx
}

fn run_discover(ctx: &SystemCtx) -> Vec<Rule> {
    discover::discover(ctx, &[], &BTreeSet::new(), &AtomicBool::new(false), 4)
}

const EXPECTED_GROUPS: [&str; 9] = [
    "AcmeApp 的临时文件",
    "AcmeApp 的日志",
    "AcmeApp 的缓存",
    "Chrome 的缓存",
    "Cursor 的缓存",
    "Edge 的缓存",
    "OpenAI.Codex 的日志",
    "QuietApp 的日志",
    "Rotated 的日志",
];

// ---------- 名字词表 ----------

#[test]
fn only_unambiguous_cache_names_are_classified() {
    // 守的是：词表只收语义明确的名字。CacheStorage、ImageCache 这类可能装着用户内容的不收。
    assert_eq!(classify("Code Cache"), Some(Kind::Cache));
    assert_eq!(classify("GPUCache"), Some(Kind::Cache));
    assert_eq!(classify("shaderCache"), Some(Kind::Cache));
    assert_eq!(classify("_cacache"), Some(Kind::Cache));
    assert_eq!(classify("Logs"), Some(Kind::Log));
    assert_eq!(classify("SquirrelTemp"), Some(Kind::Temp));
    assert_eq!(classify("Cache"), Some(Kind::Cache));
    assert_eq!(classify("CacheStorage"), None);
    assert_eq!(classify("ImageCache"), None);
    assert_eq!(classify("History"), None);
    assert_eq!(classify("IndexedDB"), None);
    assert_eq!(classify("UserData"), None);
}

// ---------- 发现与归组 ----------

#[test]
fn discovers_caches_logs_and_temp_and_groups_by_app() {
    let root = temp_root("discover-groups");
    let ctx = layout(&root);
    let rules = run_discover(&ctx);
    assert_eq!(names(&rules), EXPECTED_GROUPS);

    // 厂商目录下的应用按第二层归组，同一个应用的几处缓存合成一条
    let chrome = find(&rules, "Chrome 的缓存").expect("应识别出 Chrome 的缓存");
    assert_eq!(chrome.targets.len(), 2, "Cache 与 Code Cache 应归到同一条");
    assert_eq!(chrome.source, RuleSource::Discovered);
    assert_eq!(chrome.spec.category, CATEGORY);
    assert_eq!(chrome.spec.risk, RiskLevel::Warn);
    assert!(chrome.spec.never_auto_check, "自动发现的条目永远不默认勾选");
    assert!(chrome.id.starts_with("auto:cache:"));
    assert_eq!(chrome.spec.guard_processes, vec!["Chrome".to_string()]);
    let evidence = chrome.spec.class.as_deref().unwrap_or_default();
    assert!(evidence.contains("2 处"), "依据要写明几处：{evidence}");
    assert!(evidence.contains("Chromium"), "结构校验过的要写明：{evidence}");

    // UWP 按包名族归组，去掉发布者哈希
    assert!(find(&rules, "OpenAI.Codex 的日志").is_some());
    // Edge 在 Microsoft 这个厂商目录下，但要和被绕开的 Microsoft\Windows 区分开
    assert!(find(&rules, "Edge 的缓存").is_some());
    std::fs::remove_dir_all(&root).ok();
}

#[test]
fn dirs_whose_content_does_not_match_their_name_are_left_alone() {
    // 守的是：名字叫 cache、logs 不代表里面是缓存、日志。本机实扫时这几种都真出现过。
    let root = temp_root("discover-rejects");
    let ctx = layout(&root);
    let rules = run_discover(&ctx);
    let local = ctx.base(RuleBase::LocalAppData).unwrap();
    for path in [
        local.join(r"AcmeApp\state"),
        local.join(r"DbApp\Cache"),
        local.join(r"DocsApp\Cache"),
        local.join(r"StateApp\Cache"),
        local.join(r"EmptyApp\Cache"),
        // 随应用打包的 SDK 数据、R 包自带的示例数据
        local.join(r"BundleApp"),
        local.join(r"BundleApp\_internal\botocore\data\logs"),
        local.join(r"Rpkg"),
        local.join(r"Rpkg\win-library\4.5\mboost\cache"),
        // 混着脚本的缓存目录、注册表数据库、混杂着状态文件的日志目录
        local.join(r"ProgApp\cache"),
        local.join(r"Lo"),
        local.join(r"Lo\4\user\uno_packages\cache"),
        local.join(r"MixedApp\logs"),
        // 用户留的备份
        local.join(r"Kept"),
        local.join(r"Kept\My Data.before-D-move-20261025\logs"),
        // 系统组件的数据区、本地历史
        local.join(r"Microsoft\Windows\Caches"),
        local.join(r"Code\User\History"),
    ] {
        assert!(!has_target(&rules, &path), "不该把 {} 当成缓存", path.display());
    }
    // 内容确实像日志的照常识别
    assert!(find(&rules, "Rotated 的日志").is_some(), "{:?}", names(&rules));
    std::fs::remove_dir_all(&root).ok();
}

#[test]
fn targets_covered_by_rules_excluded_or_protected_are_skipped() {
    // 守的是：同一个目录不能既在规则里又在自动发现里出现；用户排除的和受保护的也不该冒出来。
    let root = temp_root("discover-covered");
    let ctx = layout(&root);
    let local = ctx.base(RuleBase::LocalAppData).unwrap().clone();
    let acme_cache = local.join(r"AcmeApp\Cache");
    let mut covered = BTreeSet::new();
    covered.insert(norm_key(&acme_cache));
    // 规则覆盖的是它的上一级：它之下的一切都算已覆盖
    let cursor = ctx.base(RuleBase::AppData).unwrap().join("Cursor");
    covered.insert(norm_key(&cursor));

    let rules = discover::discover(&ctx, &[], &covered, &AtomicBool::new(false), 4);
    assert!(find(&rules, "AcmeApp 的缓存").is_none(), "规则已覆盖的缓存不该再出现");
    assert!(find(&rules, "Cursor 的缓存").is_none(), "规则覆盖其上级目录时，里面的缓存也算已覆盖");
    assert!(find(&rules, "AcmeApp 的日志").is_some(), "没被覆盖的照常识别");

    let excluded = vec![local.join("Google")];
    let rules = discover::discover(&ctx, &excluded, &BTreeSet::new(), &AtomicBool::new(false), 4);
    assert!(find(&rules, "Chrome 的缓存").is_none(), "用户排除的应用不该出现");
    assert!(find(&rules, "AcmeApp 的缓存").is_some());

    let mut ctx = ctx;
    ctx.protected_roots = vec![local.join("AcmeApp")];
    let rules = run_discover(&ctx);
    assert!(
        names(&rules).iter().all(|name| !name.starts_with("AcmeApp")),
        "受保护的应用不该出现：{:?}",
        names(&rules)
    );
    std::fs::remove_dir_all(&root).ok();
}

#[test]
fn ids_are_stable_between_runs() {
    // 守的是：界面勾选的是 id。两次识别必须给出同一个 id，否则勾选的东西清理时找不到。
    let root = temp_root("discover-ids");
    let ctx = layout(&root);
    let first: Vec<String> = run_discover(&ctx).into_iter().map(|rule| rule.id).collect();
    let second: Vec<String> = run_discover(&ctx).into_iter().map(|rule| rule.id).collect();
    assert_eq!(first, second);
    assert_eq!(first.len(), EXPECTED_GROUPS.len());
    std::fs::remove_dir_all(&root).ok();
}

// ---------- 扫描 ----------

#[test]
fn scan_lists_discovered_items_unchecked_with_evidence_and_retention() {
    // 守的是：自动发现的条目不默认勾选；依据要展示给用户；日志只清一天前的，临时文件套用保留天数。
    let root = temp_root("discover-scan");
    let ctx = layout(&root);
    let rules = run_discover(&ctx);
    let (report, _) = scan(&rules, &ctx, options());

    for stat in &report.stats {
        assert!(!stat.default_checked, "{} 不该默认勾选", stat.name);
        assert!(stat.never_auto_check, "{} 不该参与全选", stat.name);
        assert_eq!(stat.category, CATEGORY);
        assert!(stat.reason.contains("识别到"), "说明里要有识别依据：{}", stat.reason);
    }

    let logs = report.find(&find(&rules, "AcmeApp 的日志").unwrap().id).expect("AcmeApp 的日志应在报告里");
    assert_eq!(logs.size, (MB + 200) as u64, "今天的日志 (20 字节) 要保留");
    assert_eq!(logs.kept_size, 20);
    assert!(logs.reason.contains("只清理 1 天前的文件"), "{}", logs.reason);

    let temp = report.find(&find(&rules, "AcmeApp 的临时文件").unwrap().id).unwrap();
    assert_eq!(temp.size, (MB + 300) as u64);

    let cache = report.find(&find(&rules, "AcmeApp 的缓存").unwrap().id).unwrap();
    assert_eq!(cache.size, (2 * MB + 60) as u64, "10 + 2MB + 50");
    assert!(cache.selectable);

    // 日志全是今天的：识别得出，但不值得占一行，也不算“未找到”
    assert!(report.find(&find(&rules, "QuietApp 的日志").unwrap().id).is_none());
    assert_eq!(report.not_found, 0);
    std::fs::remove_dir_all(&root).ok();
}

#[test]
fn small_groups_are_found_but_do_not_clutter_the_list() {
    // 守的是：一百多组里大半不到 1 MB，全列出来是噪音。识别得出，但不进列表。
    let root = temp_root("discover-small");
    let ctx = layout(&root);
    let rules = run_discover(&ctx);
    assert!(find(&rules, "Edge 的缓存").is_some(), "识别本身不做体积门槛");
    let (report, _) = scan(&rules, &ctx, options());
    assert!(report.find(&find(&rules, "Edge 的缓存").unwrap().id).is_none());
    assert!(report.find(&find(&rules, "Cursor 的缓存").unwrap().id).is_none());
    assert!(report.find(&find(&rules, "AcmeApp 的缓存").unwrap().id).is_some(), "过了线的照常列出");
    assert_eq!(report.not_found, 0, "因为太小没列出的不算“未找到”");
    std::fs::remove_dir_all(&root).ok();
}

#[test]
fn discovered_items_are_blocked_while_their_app_is_running() {
    // 守的是：应用正开着的时候清它的缓存会出问题，和明确规则的进程守卫一样要拦住。
    let root = temp_root("discover-guard");
    let mut ctx = layout(&root);
    ctx.processes.insert("chrome".to_string());
    let rules = run_discover(&ctx);
    let (report, _) = scan(&rules, &ctx, options());
    let chrome = report.find(&find(&rules, "Chrome 的缓存").unwrap().id).unwrap();
    assert!(!chrome.selectable);
    assert!(!chrome.default_checked);
    assert_eq!(chrome.blocked.as_deref(), Some("Chrome 正在运行，已跳过"));
    std::fs::remove_dir_all(&root).ok();
}

// ---------- 清理 ----------

fn approved(rule: &Rule, targets: &[PathBuf]) -> BTreeMap<String, Vec<PathBuf>> {
    let mut map = BTreeMap::new();
    map.insert(rule.id.clone(), targets.to_vec());
    map
}

#[test]
fn clean_removes_only_approved_cache_contents_and_keeps_the_folders() {
    // 守的是：用户勾的是“当时看到的那几个目录”。只删这些目录的内部，目录本身和应用目录都不动。
    let root = temp_root("discover-clean");
    let ctx = layout(&root);
    let rules = run_discover(&ctx);
    let chrome = find(&rules, "Chrome 的缓存").unwrap();
    let local = ctx.base(RuleBase::LocalAppData).unwrap();
    let cache = local.join(r"Google\Chrome\User Data\Default\Cache");
    let code_cache = local.join(r"Google\Chrome\User Data\Default\Code Cache");

    let mut request = request(&[&chrome.id], DeleteMode::RecycleBin, false);
    request.options = options();
    request.approved_targets = approved(chrome, &[cache.clone()]);

    let stash = root.join("stash");
    std::fs::create_dir_all(&stash).unwrap();
    let sent = Mutex::new(Vec::new());
    let (report, _) = clean(&rules, &ctx, &request, &stash_recycle(&stash, &sent));

    let item = &report.items[0];
    assert_eq!(item.status, ItemStatus::Cleaned, "{:?}", item.notes);
    assert_eq!(item.bytes_freed, (MB + 405) as u64, "index (5) + 数据块 (1MB+400)");
    // 目录本身保留，里面的东西没了
    assert!(cache.is_dir(), "缓存目录本身不该被删");
    assert_eq!(std::fs::read_dir(&cache).unwrap().count(), 0);
    // 不在已确认名单里的 Code Cache 一个字节都不动
    assert!(code_cache.join(r"js\index").is_file(), "没勾选的目录不该被动");
    assert!(code_cache.join(r"js\0123456789abcdef0123456789abcdef").is_file());
    // 应用目录的其它东西都在
    assert!(local.join(r"Google\Chrome\User Data\Default\Local Storage\leveldb\data.ldb").is_file());
    let sent = sent.lock().unwrap().clone();
    assert!(
        sent.iter().all(|path| norm_key(path).starts_with(&norm_key(&cache))),
        "送走的必须都在已确认的目录里：{sent:?}"
    );
    std::fs::remove_dir_all(&root).ok();
}

#[test]
fn clean_refuses_targets_missing_from_the_approved_list() {
    // 守的是：扫描之后新冒出来的缓存目录不在用户看到的名单里，不能因为同一个 id 就顺手删掉。
    let root = temp_root("discover-unapproved");
    let ctx = layout(&root);
    let rules = run_discover(&ctx);
    let chrome = find(&rules, "Chrome 的缓存").unwrap();

    let mut request = request(&[&chrome.id], DeleteMode::RecycleBin, false);
    request.options = options();
    request.approved_targets = approved(chrome, &[]);

    let (report, _) = clean(&rules, &ctx, &request, &no_recycle);
    let item = &report.items[0];
    assert_eq!(item.status, ItemStatus::Skipped);
    assert_eq!(item.files_deleted, 0);
    assert!(item.notes.iter().any(|note| note.contains("不在已确认的名单里")), "{:?}", item.notes);
    let local = ctx.base(RuleBase::LocalAppData).unwrap();
    assert!(local.join(r"Google\Chrome\User Data\Default\Cache\index").is_file());
    std::fs::remove_dir_all(&root).ok();
}

#[test]
fn clean_skips_a_target_that_stopped_looking_like_cache() {
    // 守的是：从扫描到清理之间目录内容可能变了。混进数据库的目录在动手前要再看出来并跳过。
    let root = temp_root("discover-changed");
    let ctx = layout(&root);
    let rules = run_discover(&ctx);
    let acme = find(&rules, "AcmeApp 的缓存").unwrap();
    let cache = ctx.base(RuleBase::LocalAppData).unwrap().join(r"AcmeApp\Cache");

    let mut request = request(&[&acme.id], DeleteMode::RecycleBin, false);
    request.options = options();
    request.approved_targets = approved(acme, &[cache.clone()]);

    // 扫描之后，这个目录里多了一个数据库
    write_file(&cache.join("sessions.db"), 30);

    let (report, _) = clean(&rules, &ctx, &request, &no_recycle);
    let item = &report.items[0];
    assert_eq!(item.files_deleted, 0, "{:?}", item.notes);
    assert!(item.notes.iter().any(|note| note.contains("已不像缓存目录")), "{:?}", item.notes);
    assert!(cache.join("index").is_file());
    std::fs::remove_dir_all(&root).ok();
}

#[test]
fn discovered_logs_only_lose_files_older_than_a_day() {
    let root = temp_root("discover-clean-logs");
    let ctx = layout(&root);
    let rules = run_discover(&ctx);
    let logs = find(&rules, "AcmeApp 的日志").unwrap();
    let dir = ctx.base(RuleBase::LocalAppData).unwrap().join(r"AcmeApp\logs");

    let mut request = request(&[&logs.id], DeleteMode::Permanent, false);
    request.options = options();
    request.approved_targets = approved(logs, &[dir.clone()]);

    // 永久删除、带保留期：走逐项处理，不触达回收站
    let (report, _) = clean(&rules, &ctx, &request, &no_recycle);
    let item = &report.items[0];
    assert_eq!(item.status, ItemStatus::Cleaned, "{:?}", item.notes);
    assert!(!dir.join("app.log").exists(), "三天前的日志应被清掉");
    assert!(dir.join("today.log").is_file(), "今天的日志要保留");
    assert!(dir.is_dir(), "日志目录本身保留");
    std::fs::remove_dir_all(&root).ok();
}

// ---------- 清理前的校验 ----------

#[test]
fn check_target_denies_renamed_moved_or_sensitive_paths() {
    // 守的是：清理前的校验不认扫描结果，只认眼前这个路径。名字变了、挪出去了、混进敏感目录，都要拒绝。
    let root = temp_root("discover-check");
    let ctx = layout(&root);
    let rules = run_discover(&ctx);
    let acme = find(&rules, "AcmeApp 的缓存").unwrap();
    let cache = ctx.base(RuleBase::LocalAppData).unwrap().join(r"AcmeApp\Cache");
    assert_eq!(
        discover::check_target(acme, &cache, &[], &ctx),
        cleanx_core::safety::Verdict::Allow
    );

    let deny = |path: &Path, excluded: &[PathBuf]| {
        matches!(
            discover::check_target(acme, path, excluded, &ctx),
            cleanx_core::safety::Verdict::Deny(_)
        )
    };
    // 目录名改了
    assert!(deny(&cache.parent().unwrap().join("UserData"), &[]));
    // 挪到应用数据区外面
    assert!(deny(&root.join(r"Elsewhere\Cache"), &[]));
    // 应用数据区的根下一级就叫 Cache：太浅，不是应用自己的缓存
    assert!(deny(&ctx.base(RuleBase::LocalAppData).unwrap().join("Cache"), &[]));
    // 路径里混进了敏感目录、程序目录，或者是在用户的备份里
    let local = ctx.base(RuleBase::LocalAppData).unwrap();
    assert!(deny(&local.join(r"X\.git\Cache"), &[]));
    assert!(deny(&local.join(r"X\_internal\botocore\data\logs"), &[]));
    assert!(deny(&local.join(r"Kept\My Data.before-D-move-20261025\Cache"), &[]));
    // 用户排除的
    assert!(deny(&cache, &[cache.parent().unwrap().to_path_buf()]));
    // 即便规则清单之外，通用的安全校验照样要过：不是绝对路径
    assert!(deny(Path::new(r"AcmeApp\Cache"), &[]));
    std::fs::remove_dir_all(&root).ok();
}

#[test]
fn a_brand_new_app_with_no_rule_for_it_is_still_found() {
    // 这正是整套特征识别要解决的事：旧工具只认清单，新装的软件当天就被漏掉。
    let root = temp_root("discover-new-app");
    let cache = root.join(r"Users\alice\AppData\Local\NewApp\Cache");
    write_file(&cache.join("index"), 3);
    write_file(&cache.join("f_1111111111111111"), 9);

    // 规则清单是空的：没有任何一条规则登记过 NewApp
    let ctx = SystemCtx::fake(&root);
    let rules = run_discover(&ctx);
    assert_eq!(names(&rules), vec!["NewApp 的缓存".to_string()]);
    assert!(cache.join("index").is_file(), "识别是只读的");
    std::fs::remove_dir_all(&root).ok();
}
