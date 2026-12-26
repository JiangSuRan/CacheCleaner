//! 特征识别：不依赖规则清单，按目录名与内容结构找出缓存、日志和临时目录。
//!
//! 规则清单只能认出登记过的路径，新装的软件当天就会被漏掉。这里补上这一块：
//! 在应用数据区里按名字找到疑似缓存的目录，再看一眼里面的内容确认，最后按应用归组。
//!
//! 四道保险：
//! 1. 只在应用数据区（`%LOCALAPPDATA%`、`%APPDATA%`、`%LOCALLOW%`）里找，不进文档区；
//! 2. 一份“绝不当垃圾”的名单：名字不在词表里的目录不当候选，装着应用状态或数据库的目录直接排除；
//! 3. 每一条在清理之前都要再验一次，目录被改名或内容变了就跳过；
//! 4. 永远不默认勾选，由用户按应用确认。

use std::collections::{BTreeMap, BTreeSet};
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicBool, Ordering};

use cleanx_model::{CleanAction, CleaningRule, RiskLevel, Rule, RuleBase, RuleKind, RuleSource};
use rayon::prelude::*;

use crate::paths::{is_within_ci, norm_key};
use crate::safety::{self, Verdict};
use crate::scan::read_entries;
use crate::sysctx::SystemCtx;

/// 自动发现的条目归在这个分类下。
pub const CATEGORY: &str = "自动发现";

/// 自动发现的一组至少要这么大才值得占列表一行。
///
/// 本机实测：一百多组里有六十多组不到 1 MB，加起来才十几 MB，全是小软件的零星日志。
/// 它们照样能被识别，只是不进列表；日后长过了这条线自然会冒出来。
pub const MIN_LISTED_BYTES: u64 = 1024 * 1024;

/// 从应用数据区的根往下，最多找这么深。
const MAX_DEPTH: usize = 7;

/// 候选的种类。决定保留期与展示用的名字。
#[derive(Debug, Clone, Copy, PartialEq, Eq, PartialOrd, Ord)]
pub enum Kind {
    Cache,
    Log,
    Temp,
}

impl Kind {
    fn label(self) -> &'static str {
        match self {
            Kind::Cache => "缓存",
            Kind::Log => "日志",
            Kind::Temp => "临时文件",
        }
    }

    fn id_tag(self) -> &'static str {
        match self {
            Kind::Cache => "cache",
            Kind::Log => "log",
            Kind::Temp => "temp",
        }
    }
}

/// 语义明确的缓存目录名。刻意不收 `CacheStorage`、`ImageCache` 这类可能装着用户内容的名字。
const CACHE_NAMES: &[&str] = &[
    "cache",
    "caches",
    "cache2",
    "code cache",
    "gpucache",
    "gpu cache",
    "shader cache",
    "shadercache",
    "grshadercache",
    "dawncache",
    "dawngraphitecache",
    "dawnwebgpucache",
    "graphitedawncache",
    "gpupersistentcache",
    "http-cache",
    "httpcache",
    "_cacache",
    "cacheddata",
    "cachedextensionvsixs",
    "cachedconfigurations",
    "cachedprofiledata",
    "crashpad",
    "crashdumps",
    "minidumps",
    "dxcache",
    "glcache",
    "nv_cache",
];
const LOG_NAMES: &[&str] = &["log", "logs"];
const TEMP_NAMES: &[&str] = &["temp", "tmp", "squirreltemp"];

/// 目录名是否是可识别的缓存类名字，是的话是哪一种。
pub fn classify(name: &str) -> Option<Kind> {
    let name = name.trim().to_lowercase();
    let kind = if CACHE_NAMES.contains(&name.as_str()) {
        Kind::Cache
    } else if LOG_NAMES.contains(&name.as_str()) {
        Kind::Log
    } else if TEMP_NAMES.contains(&name.as_str()) {
        Kind::Temp
    } else {
        return None;
    };
    Some(kind)
}

/// 这些目录里不会有可丢弃的缓存，或者太敏感，识别时直接绕开，不进去。
const PRUNE: &[&str] = &[
    // 开发环境与工程内容
    "node_modules",
    "venv",
    ".venv",
    "site-packages",
    "__pycache__",
    "vendor",
    "pkgs",
    "win-library",
    ".git",
    ".svn",
    ".hg",
    // 随应用打包的程序文件。里面纵然有叫 logs、cache 的子目录，装的也是程序自带的资源
    "_internal",
    "lib",
    "libs",
    "lib64",
    "include",
    "share",
    "bin",
    "sbin",
    // 系统与应用的敏感区
    "systemappdata",
    "tokenbroker",
    "extensions",
    "skins",
    "locales",
    "application data",
    "history",
    "localhistory",
];

/// 候选目录里出现这些名字的子目录，说明它装的是应用状态而不是缓存。
const USER_DATA_DIRS: &[&str] = &[
    "local storage",
    "session storage",
    "indexeddb",
    "file system",
    "databases",
    "sync data",
    "localhistory",
    "backups",
    "sessions",
];

/// 候选目录里出现这些扩展名的文件就直接排除。真正的缓存不会把自己的数据放进数据库。
const DATABASE_EXTS: &[&str] = &["db", "sqlite", "sqlite3", "mdb", "accdb", "db-wal", "db-shm"];

/// 候选目录里出现这些文档类型也直接排除。
const DOCUMENT_EXTS: &[&str] = &[
    "doc", "docx", "xls", "xlsx", "ppt", "pptx", "pdf", "one", "psd", "ai", "indd", "blend",
    "kra", "odt", "ods", "odp", "rtf", "epub", "mobi", "dwg", "vsd", "pub",
];

/// 程序与源码文件。缓存或日志目录里出现它们，说明这是随应用打包的程序资源。
/// 本机实测：某个应用自带的 AWS SDK 里有个 `data\logs` 子目录，R 包 mboost 自带一个 `cache` 示例数据目录。
const PROGRAM_EXTS: &[&str] = &[
    "dll", "exe", "sys", "ocx", "py", "pyd", "js", "mjs", "cjs", "ts", "jar", "class", "r",
    "rda", "rds", "rdata", "rb", "pl", "sh", "bat", "cmd", "ps1", "vbs", "html", "htm", "xhtml",
    "css", "so", "dylib", "ipynb", "php", "lua",
];

/// 结构化的数据与配置文件。缓存目录里它们占了两成以上，说明装的是状态而不是缓存。
/// 本机实测：LibreOffice 的扩展注册表数据库就放在一个叫 `cache` 的目录里。
const DATA_EXTS: &[&str] = &[
    "json", "xml", "csv", "tsv", "sql", "yaml", "yml", "toml", "ini", "cfg", "plist", "reg",
];

/// 像日志的文件至少得占这么多。
const LOG_SHARE_PERCENT: u64 = 80;
/// 缓存目录里结构化数据文件至多占这么多。
const DATA_SHARE_PERCENT: u64 = 20;

/// 这些厂商目录下面才是各个应用，按第二层归组，比如 `Google\Chrome` 归到 Chrome。
const UMBRELLA: &[&str] = &[
    "google",
    "microsoft",
    "tencent",
    "adobe",
    "mozilla",
    "bravesoftware",
    "opera software",
    "jetbrains",
    "kingsoft",
    "netease",
    "baidu",
    "sogou",
    "xunlei",
];

fn lower_name(path: &Path) -> String {
    path.file_name()
        .map(|name| name.to_string_lossy().to_lowercase())
        .unwrap_or_default()
}

fn display_name(path: &Path) -> String {
    path.file_name()
        .map(|name| name.to_string_lossy().into_owned())
        .unwrap_or_default()
}

/// 应用数据区的三个根。
pub fn roots(ctx: &SystemCtx) -> Vec<PathBuf> {
    [RuleBase::LocalAppData, RuleBase::AppData, RuleBase::LocalLow]
        .into_iter()
        .filter_map(|base| ctx.base(base).cloned())
        .collect()
}

/// 一个应用：用来归组、起名字、做进程守卫。
#[derive(Debug, Clone)]
struct App {
    /// 稳定的键：相对应用数据区根的小写路径。
    key: String,
    display: String,
}

impl App {
    fn new(key: String, display: String) -> Self {
        Self { key, display }
    }
}

struct Candidate {
    path: PathBuf,
    kind: Kind,
    app: App,
}

/// 候选目录内容的核对结果。
#[derive(Debug, Clone, Copy)]
pub(crate) struct Verified {
    pub size: u64,
    /// 内部结构与 Chromium 系缓存一致：有索引文件，也有哈希命名的数据块。
    pub structured: bool,
}

#[derive(Debug, PartialEq, Eq)]
enum Reject {
    UserData,
    Database,
    Document,
    Program,
    /// 名字像日志目录，里面的文件却大半不像日志。
    NotLogLike,
    /// 名字像缓存目录，里面却大半是结构化的数据与配置。
    NotCacheLike,
    Empty,
}

/// 一个文件属于哪一类：日志、结构化数据、程序文件，还是其它（哈希命名的数据块、图片、转储等）。
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
enum Class {
    Log,
    Data,
    Program,
    Other,
}

fn extension_of(path: &Path) -> String {
    path.extension()
        .map(|ext| ext.to_string_lossy().to_lowercase())
        .unwrap_or_default()
}

/// 像不像日志文件：常见的日志扩展名、名字里带 log 的（`.alaudalog`、`.xlog`、`xxx.alog.cache`）、
/// 轮转出来的旧文件（`main.log.1`、`cv_debug.log.old`），或者干脆没有扩展名。
fn is_log_file(name: &str, ext: &str) -> bool {
    const LOG_EXTS: &[&str] = &[
        "log", "txt", "jsonl", "ndjson", "etl", "etlx", "odl", "dmp", "trace", "out", "err",
        "tmp", "old", "bak",
    ];
    if LOG_EXTS.contains(&ext) {
        return true;
    }
    let stem = name.strip_suffix(&format!(".{ext}")).unwrap_or(name);
    ext.contains("log") || stem.contains("log") || ext.is_empty()
}

fn class_of(name: &str, ext: &str) -> Class {
    if PROGRAM_EXTS.contains(&ext) {
        Class::Program
    } else if is_log_file(name, ext) {
        Class::Log
    } else if DATA_EXTS.contains(&ext) {
        Class::Data
    } else {
        Class::Other
    }
}

/// Chromium 缓存里数据块的名字：`f_` 加 16 位十六进制、`data_` 加序号，或者干脆就是一长串十六进制。
fn is_blob_name(name: &str) -> bool {
    let hex = |text: &str| !text.is_empty() && text.chars().all(|ch| ch.is_ascii_hexdigit());
    name.strip_prefix("f_").map_or(false, |rest| rest.len() == 16 && hex(rest))
        || name
            .strip_prefix("data_")
            .map_or(false, |rest| rest.chars().all(|ch| ch.is_ascii_digit()))
        || (name.len() >= 16 && hex(name))
}

/// 核对一个候选目录的内容。目录名对得上只是第一步，里面的东西也得像那么回事：
/// 装着应用状态、数据库、文档或程序文件的一律排除；日志目录里得大半是日志，缓存目录里不能大半是配置数据。
fn verify(dir: &Path, kind: Kind) -> Result<Verified, Reject> {
    let mut files = 0u64;
    let mut size = 0u64;
    let mut loglike = 0u64;
    let mut data = 0u64;
    let mut has_index = false;
    let mut has_blobs = false;
    let mut unreadable = false;
    let mut stack = vec![dir.to_path_buf()];
    while let Some(current) = stack.pop() {
        for entry in read_entries(&current, &mut unreadable) {
            if entry.reparse {
                continue;
            }
            if entry.is_dir {
                let name = lower_name(&entry.path);
                if USER_DATA_DIRS.contains(&name.as_str()) {
                    return Err(Reject::UserData);
                }
                has_index |= name.starts_with("index-dir");
                stack.push(entry.path);
                continue;
            }
            let ext = extension_of(&entry.path);
            if DATABASE_EXTS.contains(&ext.as_str()) {
                return Err(Reject::Database);
            }
            if DOCUMENT_EXTS.contains(&ext.as_str()) {
                return Err(Reject::Document);
            }
            let name = lower_name(&entry.path);
            match class_of(&name, &ext) {
                Class::Program => return Err(Reject::Program),
                Class::Log => loglike += 1,
                Class::Data => data += 1,
                Class::Other => {}
            }
            files += 1;
            size += entry.len;
            has_index |= name == "index" || name == "the-real-index";
            has_blobs |= is_blob_name(&name);
        }
    }
    if files == 0 {
        return Err(Reject::Empty);
    }
    if kind == Kind::Log {
        if loglike * 100 < files * LOG_SHARE_PERCENT {
            return Err(Reject::NotLogLike);
        }
    } else if data * 100 > files * DATA_SHARE_PERCENT {
        return Err(Reject::NotCacheLike);
    }
    Ok(Verified {
        size,
        structured: has_index && has_blobs,
    })
}

/// 候选是否已经被某条规则覆盖。与规则目标相同、在它之下，或者规则目标在它之下，都算覆盖。
fn is_covered(candidate: &Path, covered: &BTreeSet<String>) -> bool {
    let key = norm_key(candidate);
    covered.iter().any(|target| {
        key == target.as_str()
            || key.starts_with(&format!("{target}\\"))
            || target.starts_with(&format!("{key}\\"))
    })
}

fn is_excluded(path: &Path, excluded: &[PathBuf]) -> bool {
    excluded.iter().any(|excluded| is_within_ci(path, excluded))
}

fn is_pruned(name: &str) -> bool {
    name.starts_with('.') || PRUNE.contains(&name) || looks_like_backup(name)
}

/// 目录名像一份备份或旧副本：`Claude Science.before-D-move-20261025`、`config.bak`、`User Data - copy`。
/// 这些是用户有意留下来的东西，里面的日志和缓存再像垃圾也不去动。
fn looks_like_backup(name: &str) -> bool {
    const MARKERS: &[&str] = &[
        "backup", "back-up", ".bak", ".old", "-old", "old-", ".prev", "before-", ".before",
        "-copy", " copy", "snapshot",
    ];
    MARKERS.iter().any(|marker| name.contains(marker))
}

/// 从一个应用的起始目录往下找候选。命中一个就不再深入，命中目录里面的东西整体算它的。
fn walk(
    dir: &Path,
    depth: usize,
    app: &App,
    out: &mut Vec<Candidate>,
    ctx: &SystemCtx,
    excluded: &[PathBuf],
    covered: &BTreeSet<String>,
    cancel: &AtomicBool,
) {
    if depth > MAX_DEPTH || cancel.load(Ordering::Relaxed) {
        return;
    }
    let mut unreadable = false;
    for entry in read_entries(dir, &mut unreadable) {
        if entry.reparse || !entry.is_dir {
            continue;
        }
        if is_excluded(&entry.path, excluded) || safety::is_protected_path(&entry.path, ctx) {
            continue;
        }
        let name = lower_name(&entry.path);
        if is_pruned(&name) {
            continue;
        }
        // 系统组件自己的数据区太敏感，里面的可清理项都由明确的规则负责。
        if name == "windows" && lower_name(dir) == "microsoft" {
            continue;
        }
        if let Some(kind) = classify(&name) {
            if !is_covered(&entry.path, covered) {
                out.push(Candidate {
                    path: entry.path.clone(),
                    kind,
                    app: app.clone(),
                });
            }
            continue;
        }
        walk(&entry.path, depth + 1, app, out, ctx, excluded, covered, cancel);
    }
}

/// 列出每个应用的起始目录。应用数据区根下的第一层通常是一个应用；
/// 厂商目录和 UWP 的 `Packages` 再往下一层才是。
fn app_starts(roots: &[PathBuf], excluded: &[PathBuf]) -> Vec<(App, PathBuf)> {
    let mut starts = Vec::new();
    let mut unreadable = false;
    for root in roots {
        for entry in read_entries(root, &mut unreadable) {
            if entry.reparse || !entry.is_dir {
                continue;
            }
            let name = lower_name(&entry.path);
            // 根下直接叫 Temp、Cache 的目录不是应用：Temp 由规则负责，其它的根下也不该有。
            if is_pruned(&name) || classify(&name).is_some() || is_excluded(&entry.path, excluded) {
                continue;
            }
            if name == "packages" {
                // UWP 应用：按包名族归组，去掉发布者哈希那一段。
                for package in read_entries(&entry.path, &mut unreadable) {
                    if package.reparse || !package.is_dir {
                        continue;
                    }
                    let raw = display_name(&package.path);
                    let family = raw.split('_').next().unwrap_or(&raw).to_string();
                    let key = format!("packages\\{}", family.to_lowercase());
                    starts.push((App::new(key, family), package.path));
                }
            } else if UMBRELLA.contains(&name.as_str()) {
                for app in read_entries(&entry.path, &mut unreadable) {
                    if app.reparse || !app.is_dir {
                        continue;
                    }
                    let app_name = lower_name(&app.path);
                    // 系统组件自己的数据区太敏感，里面的可清理项都由明确的规则负责。
                    if is_pruned(&app_name) || (name == "microsoft" && app_name == "windows") {
                        continue;
                    }
                    let key = format!("{name}\\{app_name}");
                    starts.push((App::new(key, display_name(&app.path)), app.path));
                }
            } else {
                let key = name.clone();
                starts.push((App::new(key, display_name(&entry.path)), entry.path));
            }
        }
    }
    starts
}

struct Group {
    app: App,
    kind: Kind,
    targets: Vec<PathBuf>,
    structured: usize,
}

/// 64 位 FNV-1a。只为得到稳定的编号，不做安全用途。
fn fnv1a(text: &str) -> u64 {
    let mut hash: u64 = 0xcbf2_9ce4_8422_2325;
    for byte in text.bytes() {
        hash ^= u64::from(byte);
        hash = hash.wrapping_mul(0x0000_0100_0000_01b3);
    }
    hash
}

fn build_rule(group: Group) -> Rule {
    let count = group.targets.len();
    let label = group.kind.label();
    let evidence = if group.structured > 0 {
        format!(
            "识别到 {count} 处{label}目录，其中 {} 处的内部结构与 Chromium 系缓存一致",
            group.structured
        )
    } else {
        format!("识别到 {count} 处{label}目录，按目录名判断，未做结构校验")
    };
    Rule {
        id: format!("auto:{}:{:016x}", group.kind.id_tag(), fnv1a(&group.app.key)),
        spec: CleaningRule {
            name: format!("{} 的{}", group.app.display, label),
            category: CATEGORY.to_string(),
            base: None,
            path: None,
            desc: format!(
                "按目录名与内容特征识别出的{label}，不在规则清单里。只清理这些目录的内部，不碰应用目录本身。"
            ),
            risk: RiskLevel::Warn,
            kind: RuleKind::Path,
            clean: CleanAction::Directory,
            files_patterns: Vec::new(),
            // 日志只清一天前的，避开正在写的文件。
            min_age_days: (group.kind == Kind::Log).then_some(1),
            recursive: false,
            skip_size: false,
            never_auto_check: true,
            command: None,
            command_timeout_ms: None,
            guard_processes: vec![group.app.display.clone()],
            class: Some(evidence),
        },
        source: RuleSource::Discovered,
        targets: group.targets,
        never_touch: Vec::new(),
        needs_admin: false,
    }
}

/// 找出规则清单之外的缓存，按“应用 + 种类”归成一条条可以直接扫描和清理的规则。
///
/// `covered` 是已有规则目标的规范化键；候选与它们重叠时跳过，避免同一个目录出现两次。
/// `threads` 是并行度，上限 8，与扫描一致。
pub fn discover(
    ctx: &SystemCtx,
    excluded: &[PathBuf],
    covered: &BTreeSet<String>,
    cancel: &AtomicBool,
    threads: usize,
) -> Vec<Rule> {
    let roots = roots(ctx);
    let starts = app_starts(&roots, excluded);
    if starts.is_empty() {
        return Vec::new();
    }
    let pool = rayon::ThreadPoolBuilder::new()
        .num_threads(threads.clamp(1, 8))
        .build()
        .unwrap_or_else(|_| rayon::ThreadPoolBuilder::new().build().expect("rayon 线程池"));

    pool.install(|| {
        // 每个应用一个任务，各自往下找候选。
        let candidates: Vec<Candidate> = starts
            .par_iter()
            .flat_map_iter(|(app, start)| {
                let mut found = Vec::new();
                walk(start, 1, app, &mut found, ctx, excluded, covered, cancel);
                found
            })
            .collect();

        // 逐个候选看内容：装着应用状态、数据库或文档的在这里被排除。
        let verified: Vec<(Candidate, Verified)> = candidates
            .into_par_iter()
            .filter_map(|candidate| {
                verify(&candidate.path, candidate.kind)
                    .ok()
                    .filter(|verified| verified.size > 0)
                    .map(|verified| (candidate, verified))
            })
            .collect();

        // 按“应用 + 种类”归组。
        let mut groups: BTreeMap<(String, Kind), Group> = BTreeMap::new();
        for (candidate, verified) in verified {
            let group = groups
                .entry((candidate.app.key.clone(), candidate.kind))
                .or_insert_with(|| Group {
                    app: candidate.app.clone(),
                    kind: candidate.kind,
                    targets: Vec::new(),
                    structured: 0,
                });
            group.targets.push(candidate.path);
            group.structured += usize::from(verified.structured);
        }

        groups.into_values().map(build_rule).collect()
    })
}

/// 清理前的额外校验：目标必须仍在应用数据区内、离根至少两级、目录名仍对得上缓存词表，
/// 从根到它之间的每一段都不能是敏感目录。之后再走通用的安全校验。
pub fn check_target(rule: &Rule, target: &Path, excluded: &[PathBuf], ctx: &SystemCtx) -> Verdict {
    let name = lower_name(target);
    if classify(&name).is_none() {
        return Verdict::Deny("目录名不再是可识别的缓存".to_string());
    }
    if is_excluded(target, excluded) {
        return Verdict::Deny("命中用户排除列表".to_string());
    }
    let roots = roots(ctx);
    let Some(root) = roots.iter().find(|root| is_within_ci(target, root)) else {
        return Verdict::Deny("不在应用数据区内".to_string());
    };
    let target_key = norm_key(target);
    let root_key = norm_key(root);
    if target_key == root_key {
        return Verdict::Deny("应用数据区的根目录本身".to_string());
    }
    let between = target_key
        .strip_prefix(&format!("{root_key}\\"))
        .unwrap_or_default();
    let segments: Vec<&str> = between.split('\\').collect();
    if segments.len() < 2 {
        return Verdict::Deny("离应用数据区的根太近".to_string());
    }
    if segments.iter().any(|segment| is_pruned(segment)) {
        return Verdict::Deny("路径里有敏感目录".to_string());
    }
    safety::check_target(rule, target, excluded, ctx)
}

/// 删除前再看一眼：目录名还认得出来，内容仍然像那种东西。空目录也算通过，反正没东西可删。
pub fn still_junk(target: &Path) -> bool {
    let Some(kind) = classify(&lower_name(target)) else {
        return false;
    };
    matches!(verify(target, kind), Ok(_) | Err(Reject::Empty))
}
