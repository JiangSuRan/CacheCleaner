//! 扫描：规则级并行、严格只读。预览演算复用这里的计量，保证两边口径一致。

use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicBool, AtomicU32, Ordering};
use std::sync::Arc;
use std::time::{Duration, Instant, SystemTime};

use cleanx_model::settings::default_threads;
use cleanx_model::{
    CleanAction, FileSample, Rule, RuleSource, RuleStat, ScanEvent, ScanOptions, ScanReport,
};

use crate::paths::is_reparse_meta;
use crate::safety;
use crate::sysctx::SystemCtx;
use crate::specials::{
    base_stat, cutoff_for, finalize_samples, join_reason, min_age_days, push_sample, scan_special,
};

/// 扫描一次的全部依赖。
pub struct ScanRun<'a> {
    pub ctx: &'a SystemCtx,
    pub options: &'a ScanOptions,
    pub tx: crossbeam_channel::Sender<ScanEvent>,
    pub cancel: &'a AtomicBool,
}

enum Outcome {
    Stat(Box<RuleStat>),
    /// 目标不存在。
    NotFound,
    /// 目标在，但这次没有值得展示的内容（比如识别出来却是空的缓存目录）。不计入“未找到”。
    Skip,
}

/// 实际并行度：0 用缺省值，上限 8。
pub(crate) fn effective_threads(options: &ScanOptions) -> usize {
    if options.threads == 0 {
        default_threads()
    } else {
        options.threads.clamp(1, 8)
    }
}

/// 进度事件节流：同一来源每 100 毫秒最多一条。
pub(crate) struct Throttle {
    last: Option<Instant>,
}

impl Throttle {
    pub(crate) fn new() -> Self {
        Self { last: None }
    }

    pub(crate) fn due(&mut self) -> bool {
        let now = Instant::now();
        let due = self
            .last
            .map_or(true, |last| now.duration_since(last) >= Duration::from_millis(100));
        if due {
            self.last = Some(now);
        }
        due
    }
}

/// 执行扫描。`Finished` 事件由调用方（lib.rs）保证恰好发一次。
pub fn run_scan(rules: Vec<Rule>, run: ScanRun) -> ScanReport {
    let started = Instant::now();
    let started_at = cleanx_model::now_unix_ms();
    let total = rules.len();
    let not_found = Arc::new(AtomicU32::new(0));
    let incomplete_count = Arc::new(AtomicU32::new(0));
    let pool = rayon::ThreadPoolBuilder::new()
        .num_threads(effective_threads(run.options).max(1))
        .build()
        .unwrap_or_else(|_| rayon::ThreadPoolBuilder::new().build().expect("rayon 线程池"));

    let results: Vec<Option<RuleStat>> = pool.install(|| {
        use rayon::prelude::*;
        rules
            .par_iter()
            .enumerate()
            .map(|(index, rule)| {
                if run.cancel.load(Ordering::Relaxed) {
                    return None;
                }
                let _ = run.tx.send(ScanEvent::RuleStarted {
                    rule_id: rule.id.clone(),
                    name: rule.spec.name.clone(),
                    index,
                    total,
                });
                match scan_rule(rule, &run) {
                    Outcome::Stat(stat) => {
                        let _ = run.tx.send(ScanEvent::RuleDone(stat.clone()));
                        if stat.incomplete {
                            incomplete_count.fetch_add(1, Ordering::Relaxed);
                        }
                        Some(*stat)
                    }
                    Outcome::NotFound => {
                        not_found.fetch_add(1, Ordering::Relaxed);
                        None
                    }
                    Outcome::Skip => None,
                }
            })
            .collect()
    });

    let mut stats: Vec<RuleStat> = results.into_iter().flatten().collect();
    stats.sort_by(|a, b| b.size.cmp(&a.size).then_with(|| a.rule_id.cmp(&b.rule_id)));

    // 未提权时汇总一条提示，让用户知道还有多少空间要提权才能清。
    if !run.ctx.elevated {
        let admin_count = stats.iter().filter(|stat| stat.needs_admin).count();
        if admin_count > 0 {
            let _ = run.tx.send(ScanEvent::Notice(format!(
                "{admin_count} 条规则需要管理员权限，统计可能不完整"
            )));
        }
    }

    ScanReport {
        started_at,
        elapsed: started.elapsed(),
        disk_before: crate::disk::system_disk(),
        elevated: run.ctx.elevated,
        stats,
        cancelled: run.cancel.load(Ordering::Relaxed),
        not_found: not_found.load(Ordering::Relaxed),
        incomplete: incomplete_count.load(Ordering::Relaxed),
    }
}

fn scan_rule(rule: &Rule, run: &ScanRun) -> Outcome {
    if rule.targets.is_empty() {
        return Outcome::NotFound;
    }
    let started = Instant::now();

    // 特殊规则（回收站、WinSxS）自带计量与判定。
    if crate::catalog::special_kind(&rule.spec).is_some() {
        return match scan_special(rule, run.ctx, started) {
            Some(stat) => Outcome::Stat(Box::new(stat)),
            None => Outcome::NotFound,
        };
    }

    let live: Vec<PathBuf> = rule.targets.iter().filter(|target| target.exists()).cloned().collect();
    if live.is_empty() {
        return Outcome::NotFound;
    }

    // 仅报告的规则只做只读计量，不走清理校验：它的目标本身就是保护根，
    // 走完整校验会把自己挡掉。特征识别的条目多一层自己的校验（仍在应用数据区内、名字仍对得上）。
    // 其它规则逐个目标过安全校验，只计量通过的。
    let report_only = rule.spec.clean == CleanAction::ReportOnly;
    let discovered = rule.source == RuleSource::Discovered;
    let targets: Vec<PathBuf> = live
        .into_iter()
        .filter(|target| {
            let verdict = if report_only {
                safety::check_measure_target(target)
            } else if discovered {
                crate::discover::check_target(rule, target, &run.options.excluded_paths, run.ctx)
            } else {
                safety::check_target(rule, target, &run.options.excluded_paths, run.ctx)
            };
            match verdict {
                safety::Verdict::Allow => true,
                safety::Verdict::Deny(reason) => {
                    log::debug!("跳过 {} 的目标 {}：{reason}", rule.id, target.display());
                    false
                }
            }
        })
        .collect();
    if targets.is_empty() {
        return Outcome::NotFound;
    }

    let retention_days = run.options.temp_retention_days;
    let mut measure = Measure::new(cutoff_for(rule, retention_days), run.ctx);
    // 仅报告的规则只做统计：它自己的目标就是保护根，里面的内容要照常计入。
    measure.prune_protected = !report_only;
    let mut tally = Tally::default();
    let mut samples: Vec<FileSample> = Vec::new();
    if !rule.spec.skip_size {
        let tx = &run.tx;
        let rule_id = &rule.id;
        let mut progress = |files: u64, bytes: u64, current: &Path| {
            let _ = tx.send(ScanEvent::RuleProgress {
                rule_id: rule_id.clone(),
                files,
                bytes,
                current: current.to_path_buf(),
            });
        };
        for target in &targets {
            if run.cancel.load(Ordering::Relaxed) {
                tally.incomplete = true;
                break;
            }
            let (part, found) = measure_target(rule, target, &measure, &mut progress);
            tally.add(part);
            samples.extend(found);
        }
    }

    let mut stat = base_stat(rule, targets, tally, started);
    stat.samples = finalize_samples(samples, &rule.spec.desc);

    // 特征识别的条目先说依据（几处目录、有没有做结构校验），再说它是什么。
    let mut parts = Vec::new();
    if discovered {
        if let Some(evidence) = &rule.spec.class {
            parts.push(evidence.clone());
        }
    }
    parts.push(rule.spec.desc.clone());
    if let Some(days) = min_age_days(rule, retention_days) {
        parts.push(format!("只清理 {days} 天前的文件"));
    }
    if !rule.spec.guard_processes.is_empty() {
        parts.push(format!("{} 运行时自动跳过", rule.spec.guard_processes[0]));
    }
    if rule.needs_admin {
        parts.push("需要管理员权限".to_string());
    }
    if rule.spec.skip_size {
        parts.push("清理时由系统命令处理，无法预先计量".to_string());
    }
    if tally.protected > 0 {
        parts.push(format!("其中 {} 处受保护的用户数据不会动", tally.protected));
    }
    stat.reason = join_reason(&parts);

    // 识别出来却没多少东西的缓存目录不值得占一行：几十上百个应用加起来全是噪音。详见 MIN_LISTED_BYTES。
    if discovered && stat.size < crate::discover::MIN_LISTED_BYTES {
        return Outcome::Skip;
    }

    let block = |stat: &mut RuleStat, reason: String| {
        stat.selectable = false;
        stat.default_checked = false;
        stat.blocked = Some(reason);
    };
    if report_only {
        block(&mut stat, "仅报告，不清理".to_string());
        return Outcome::Stat(Box::new(stat));
    }
    if let Some(running) = crate::guard::first_running(&run.ctx.processes, &rule.spec.guard_processes) {
        block(&mut stat, format!("{running} 正在运行，已跳过"));
        return Outcome::Stat(Box::new(stat));
    }
    if rule.needs_admin && !run.ctx.elevated {
        block(&mut stat, "需要管理员权限".to_string());
        return Outcome::Stat(Box::new(stat));
    }
    if stat.size == 0 && !rule.spec.skip_size {
        if tally.kept_files > 0 {
            let days = min_age_days(rule, retention_days).unwrap_or(retention_days);
            block(&mut stat, format!("最近 {days} 天的文件已保留"));
        } else {
            block(&mut stat, "没有可清理的内容".to_string());
        }
        return Outcome::Stat(Box::new(stat));
    }

    stat.selectable = true;
    stat.default_checked = rule.default_checked(run.ctx.elevated);
    Outcome::Stat(Box::new(stat))
}

// ---------- 计量 ----------

/// 一次计量的累计结果。
#[derive(Debug, Default, Clone, Copy, PartialEq, Eq)]
pub(crate) struct Tally {
    /// 可以清理的字节数。
    pub size: u64,
    pub files: u64,
    /// 因未到保留期而留下的字节数与文件数。
    pub kept_bytes: u64,
    pub kept_files: u64,
    /// 因受保护（仅报告根、neverTouch、LocalHistory）而跳过的条目数。
    pub protected: u64,
    /// 被跳过的链接与联接点数量。
    pub links: u64,
    /// 有目录或文件因为读不到而没有计入。
    pub incomplete: bool,
}

impl Tally {
    pub(crate) fn add(&mut self, other: Tally) {
        self.size += other.size;
        self.files += other.files;
        self.kept_bytes += other.kept_bytes;
        self.kept_files += other.kept_files;
        self.protected += other.protected;
        self.links += other.links;
        self.incomplete |= other.incomplete;
    }
}

/// 计量参数。
pub(crate) struct Measure<'a> {
    /// 修改时间不早于这个 Unix 毫秒的文件保留。
    pub cutoff: Option<i64>,
    pub ctx: &'a SystemCtx,
    /// 是否跳过受保护的子目录与文件。默认跳过；仅报告的规则只做统计，不跳过。
    pub prune_protected: bool,
    /// 保护根的小写键，构造时算好一次：逐文件查保护时不必把几十个保护根反复规范化。
    protected_keys: Vec<String>,
}

impl<'a> Measure<'a> {
    pub(crate) fn new(cutoff: Option<i64>, ctx: &'a SystemCtx) -> Self {
        Self {
            cutoff,
            ctx,
            prune_protected: true,
            protected_keys: safety::protected_keys(ctx),
        }
    }

    fn is_skipped(&self, path: &Path) -> bool {
        self.prune_protected && safety::is_protected_keyed(path, &self.protected_keys)
    }
}

/// 目录下一层的一个条目。元数据直接来自目录枚举，不额外访问磁盘。
#[derive(Debug, Clone)]
pub(crate) struct Entry {
    pub path: PathBuf,
    pub is_dir: bool,
    /// 任何带重解析点属性的东西：符号链接、联接点、按需文件的占位符。
    pub reparse: bool,
    pub len: u64,
    /// 最后修改时间，Unix 毫秒。
    pub modified: Option<i64>,
}

impl Entry {
    /// 是否还在保留期内。
    pub(crate) fn is_within_retention(&self, cutoff: Option<i64>) -> bool {
        match cutoff {
            Some(cutoff) => self.modified.map_or(false, |modified| modified >= cutoff),
            None => false,
        }
    }
}

pub(crate) fn unix_ms(time: SystemTime) -> Option<i64> {
    time.duration_since(SystemTime::UNIX_EPOCH)
        .ok()
        .map(|elapsed| elapsed.as_millis() as i64)
}

/// 列出目录下一层的条目。读不到的目录把 `incomplete` 置真，绝不静默吞掉。
pub(crate) fn read_entries(dir: &Path, incomplete: &mut bool) -> Vec<Entry> {
    let entries = match std::fs::read_dir(dir) {
        Ok(entries) => entries,
        Err(_) => {
            *incomplete = true;
            return Vec::new();
        }
    };
    let mut out = Vec::new();
    for entry in entries {
        let entry = match entry {
            Ok(entry) => entry,
            Err(_) => {
                *incomplete = true;
                continue;
            }
        };
        let meta = match entry.metadata() {
            Ok(meta) => meta,
            Err(_) => {
                *incomplete = true;
                continue;
            }
        };
        out.push(Entry {
            path: entry.path(),
            is_dir: meta.is_dir(),
            reparse: is_reparse_meta(&meta),
            len: meta.len(),
            modified: meta.modified().ok().and_then(unix_ms),
        });
    }
    out
}

fn build_matcher(patterns: &[String]) -> Option<globset::GlobSet> {
    if patterns.is_empty() {
        return None;
    }
    let mut builder = globset::GlobSetBuilder::new();
    for pattern in patterns {
        if let Ok(glob) = globset::GlobBuilder::new(pattern)
            .case_insensitive(true)
            .literal_separator(false)
            .build()
        {
            builder.add(glob);
        }
    }
    builder.build().ok()
}

fn file_name(path: &Path) -> String {
    path.file_name()
        .map(|name| name.to_string_lossy().into_owned())
        .unwrap_or_default()
}

fn push_tally_file(tally: &mut Tally, entry: &Entry) {
    tally.size += entry.len;
    tally.files += 1;
}

fn push_tally_kept(tally: &mut Tally, entry: &Entry) {
    tally.kept_bytes += entry.len;
    tally.kept_files += 1;
}

/// 计量一个目录树的全部文件。受保护的子目录整棵剪掉，重解析点不跟随也不计入。
/// 每计入一个文件就回调一次 `on_file`，带上截至当时的文件数与字节数。
pub(crate) fn measure_dir(
    dir: &Path,
    measure: &Measure<'_>,
    on_file: &mut dyn FnMut(&Entry, u64, u64),
) -> Tally {
    let mut tally = Tally::default();
    let mut stack = vec![dir.to_path_buf()];
    while let Some(dir) = stack.pop() {
        for entry in read_entries(&dir, &mut tally.incomplete) {
            if entry.reparse {
                tally.links += 1;
                continue;
            }
            if measure.is_skipped(&entry.path) {
                tally.protected += 1;
                continue;
            }
            if entry.is_dir {
                stack.push(entry.path);
                continue;
            }
            if entry.is_within_retention(measure.cutoff) {
                push_tally_kept(&mut tally, &entry);
                continue;
            }
            push_tally_file(&mut tally, &entry);
            on_file(&entry, tally.files, tally.size);
        }
    }
    tally
}

/// 文件模式：只看匹配 `filesPatterns` 的文件；`recursive` 为假时只看目标目录这一层。
fn walk_files(
    rule: &Rule,
    target: &Path,
    measure: &Measure<'_>,
    on_file: &mut dyn FnMut(&Entry, u64, u64),
) -> Tally {
    let matcher = build_matcher(&rule.spec.files_patterns);
    let mut tally = Tally::default();
    let mut stack = vec![(target.to_path_buf(), 0usize)];
    while let Some((dir, depth)) = stack.pop() {
        for entry in read_entries(&dir, &mut tally.incomplete) {
            if entry.reparse {
                tally.links += 1;
                continue;
            }
            if measure.is_skipped(&entry.path) {
                tally.protected += 1;
                continue;
            }
            if entry.is_dir {
                if rule.spec.recursive {
                    stack.push((entry.path, depth + 1));
                }
                continue;
            }
            let name = file_name(&entry.path);
            if !matcher.as_ref().map_or(true, |set| set.is_match(name.as_str())) {
                continue;
            }
            if entry.is_within_retention(measure.cutoff) {
                push_tally_kept(&mut tally, &entry);
                continue;
            }
            push_tally_file(&mut tally, &entry);
            on_file(&entry, tally.files, tally.size);
        }
    }
    tally
}

/// 按规则的清理方式遍历一个目标，回调每个计入的文件。目标是一个文件时只回调它自己。
fn walk_target(
    rule: &Rule,
    target: &Path,
    measure: &Measure<'_>,
    on_file: &mut dyn FnMut(&Entry, u64, u64),
) -> Tally {
    let meta = match std::fs::symlink_metadata(target) {
        Ok(meta) => meta,
        Err(_) => return Tally { incomplete: true, ..Default::default() },
    };
    if is_reparse_meta(&meta) {
        return Tally { links: 1, ..Default::default() };
    }
    if meta.is_dir() {
        return if rule.spec.clean == CleanAction::Files {
            walk_files(rule, target, measure, on_file)
        } else {
            measure_dir(target, measure, on_file)
        };
    }

    // 目标本身是一个文件（kind = file 的规则）。
    let entry = Entry {
        path: target.to_path_buf(),
        is_dir: false,
        reparse: false,
        len: meta.len(),
        modified: meta.modified().ok().and_then(unix_ms),
    };
    let mut tally = Tally::default();
    if measure.is_skipped(target) {
        tally.protected = 1;
    } else if entry.is_within_retention(measure.cutoff) {
        tally.kept_bytes = entry.len;
        tally.kept_files = 1;
    } else {
        tally.size = entry.len;
        tally.files = 1;
        on_file(&entry, 1, entry.len);
    }
    tally
}

/// 计量一条规则的一个目标，返回累计结果与体积最大的若干样本。
pub(crate) fn measure_target(
    rule: &Rule,
    target: &Path,
    measure: &Measure<'_>,
    progress: &mut dyn FnMut(u64, u64, &Path),
) -> (Tally, Vec<FileSample>) {
    let mut samples: Vec<FileSample> = Vec::new();
    let mut throttle = Throttle::new();
    let tally = walk_target(rule, target, measure, &mut |entry, files, bytes| {
        push_sample(
            &mut samples,
            FileSample {
                path: entry.path.clone(),
                size: entry.len,
                modified: entry.modified,
                is_dir: false,
                reason: String::new(),
            },
        );
        if throttle.due() {
            progress(files, bytes, &entry.path);
        }
    });
    (tally, samples)
}

/// 计量一条规则的全部目标。预览演算也走这里，所以演算结果与扫描一致。
pub(crate) fn measure_rule(rule: &Rule, targets: &[PathBuf], measure: &Measure<'_>) -> Tally {
    let mut total = Tally::default();
    for target in targets {
        total.add(walk_target(rule, target, measure, &mut |_, _, _| {}));
    }
    total
}

/// 文件模式下收集全部匹配的文件，供清理逐个删除。
pub(crate) fn collect_files(rule: &Rule, target: &Path, measure: &Measure<'_>) -> (Tally, Vec<PathBuf>) {
    let mut paths = Vec::new();
    let tally = walk_target(rule, target, measure, &mut |entry, _, _| paths.push(entry.path.clone()));
    (tally, paths)
}
