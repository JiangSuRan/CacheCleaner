//! 清理执行：逐条规则处理，删除前逐项复核，事件节流，审计日志。
//!
//! 三条底线：
//! 1. 任何路径在删除前都再过一遍 [`safety::check_target`]，任何文件在删除前都再查一次是否受保护。
//! 2. 重解析点一律不跟随也不删除；含链接或受保护内容的目录绝不整体送回收站。
//! 3. 回收站放不下就如实报错，绝不改成永久删除。

use std::io::{self, Read};
use std::path::{Path, PathBuf};
use std::process::{Command, Stdio};
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Mutex};
use std::time::{Duration, Instant};

use cleanx_model::{
    CleanAction, CleanEvent, CleanReport, CleanRequest, DeleteMode, ItemOutcome, ItemStatus, Rule,
    RuleKind, RuleSource,
};

use crate::catalog::SpecialKind;
use crate::paths::{display_path, is_reparse_meta, norm_key, to_extended};
use crate::safety;
use crate::scan::{
    collect_files, measure_dir, measure_rule, read_entries, unix_ms, Entry, Measure, Throttle,
};
use crate::specials::cutoff_for;
use crate::sysctx::SystemCtx;

/// 每条规则最多记这么多条说明，避免刷屏。
const MAX_NOTES_PER_RULE: usize = 12;
/// 每条规则最多记这么多条失败样例，其余只计数。
const MAX_FAILURE_SAMPLES: usize = 3;
/// 一次送回收站的最多条目数。
const RECYCLE_CHUNK: usize = 64;
/// 外部命令的输出只保留末尾这么多字符。
const COMMAND_OUTPUT_TAIL: usize = 4096;
/// WinSxS 组件清理的时限与命令，与旧版一致。
const WINSXS_TIMEOUT: Duration = Duration::from_secs(20 * 60);
const WINSXS_COMMAND: &str = "Dism /Online /Cleanup-Image /StartComponentCleanup";
/// Windows 的 ERROR_DIR_NOT_EMPTY。
const ERROR_DIR_NOT_EMPTY: i32 = 145;

/// 清理一次的全部依赖。回收站删除与外部命令的执行方式都可注入，测试不碰真实回收站，也不跑真实命令。
pub struct CleanRun<'a> {
    pub ctx: &'a SystemCtx,
    pub tx: crossbeam_channel::Sender<CleanEvent>,
    pub cancel: &'a AtomicBool,
    /// 送回收站的实现。真实环境用 trash crate。
    pub recycle: &'a dyn Fn(&[&Path]) -> std::io::Result<()>,
    /// 外部命令的执行方式。真实环境用 [`run_command_with_timeout`]。
    pub run_command: CommandRunner<'a>,
    /// 审计日志目录。`None` 表示不写日志，测试用。
    pub audit_dir: Option<PathBuf>,
}

/// 执行一条外部命令：交给 `cmd /C`，至多运行给定的时限，可被取消。
pub type CommandRunner<'a> = &'a dyn Fn(&str, Duration, &AtomicBool) -> CommandOutcome;

/// 外部命令的执行结果。
#[derive(Debug, Clone)]
pub struct CommandOutcome {
    pub exit_code: Option<i32>,
    pub timed_out: bool,
    pub output: String,
}

/// 一条规则的清理过程：累计计数、节流的进度事件、取消标志。
struct Sweep<'a> {
    run: &'a CleanRun<'a>,
    rule: &'a Rule,
    outcome: ItemOutcome,
    throttle: Throttle,
    cancelled: bool,
    failure_samples: usize,
}

impl<'a> Sweep<'a> {
    fn note(&mut self, text: String) {
        if self.outcome.notes.len() < MAX_NOTES_PER_RULE {
            self.outcome.notes.push(text);
        }
    }

    /// 记一次失败：总是计数，样例只留前几个。
    fn failure(&mut self, text: String) {
        self.outcome.failed += 1;
        if self.failure_samples < MAX_FAILURE_SAMPLES {
            self.failure_samples += 1;
            self.note(text);
        }
    }

    fn cancelled(&mut self) -> bool {
        if self.run.cancel.load(Ordering::Relaxed) {
            self.cancelled = true;
        }
        self.cancelled
    }

    fn kept(&mut self) {
        self.outcome.files_kept += 1;
    }

    fn locked(&mut self) {
        self.outcome.files_locked += 1;
    }

    fn deleted(&mut self, bytes: u64, current: &Path) {
        self.outcome.files_deleted += 1;
        self.outcome.bytes_freed += bytes;
        self.progress(current);
    }

    fn progress(&mut self, current: &Path) {
        if self.throttle.due() {
            let _ = self.run.tx.send(CleanEvent::ItemProgress {
                rule_id: self.rule.id.clone(),
                files_done: self.outcome.files_deleted,
                bytes_done: self.outcome.bytes_freed,
                current: current.to_path_buf(),
            });
        }
    }

    fn recycle(&self, paths: &[&Path]) -> io::Result<()> {
        (self.run.recycle)(paths)
    }
}

fn blank_outcome(rule_id: &str, name: &str) -> ItemOutcome {
    ItemOutcome {
        rule_id: rule_id.to_string(),
        name: name.to_string(),
        status: ItemStatus::Cleaned,
        bytes_freed: 0,
        files_deleted: 0,
        files_locked: 0,
        files_kept: 0,
        failed: 0,
        elapsed: Duration::ZERO,
        notes: Vec::new(),
    }
}

fn finish(mut sweep: Sweep<'_>, started: Instant) -> ItemOutcome {
    sweep.outcome.elapsed = started.elapsed();
    sweep.outcome
}

fn skip(mut sweep: Sweep<'_>, reason: String, started: Instant) -> ItemOutcome {
    sweep.outcome.status = ItemStatus::Skipped;
    sweep.outcome.notes.insert(0, reason);
    finish(sweep, started)
}

/// 按累计计数定最终状态。
fn resolve_status(mut sweep: Sweep<'_>, started: Instant) -> ItemOutcome {
    let outcome = &mut sweep.outcome;
    outcome.status = if sweep.cancelled {
        ItemStatus::Partial
    } else if outcome.failed > 0 || outcome.files_locked > 0 {
        if outcome.files_deleted > 0 {
            ItemStatus::Partial
        } else {
            ItemStatus::Failed
        }
    } else if outcome.files_deleted == 0 {
        outcome.notes.insert(0, "没有可删除的内容".to_string());
        ItemStatus::Skipped
    } else {
        ItemStatus::Cleaned
    };
    finish(sweep, started)
}

pub fn run_clean(rules: &[Rule], request: &CleanRequest, run: CleanRun) -> CleanReport {
    let started = Instant::now();
    let started_at = cleanx_model::now_unix_ms();
    let disk_before = crate::disk::system_disk();
    let total = request.rule_ids.len();
    let mut items: Vec<ItemOutcome> = Vec::new();

    for (index, rule_id) in request.rule_ids.iter().enumerate() {
        if run.cancel.load(Ordering::Relaxed) {
            break;
        }
        let Some(rule) = rules.iter().find(|rule| &rule.id == rule_id) else {
            let mut outcome = blank_outcome(rule_id, rule_id);
            outcome.status = ItemStatus::Failed;
            outcome.failed = 1;
            outcome.notes.push("规则不存在，请重新扫描后再清理".to_string());
            items.push(outcome);
            continue;
        };
        let _ = run.tx.send(CleanEvent::ItemStarted {
            rule_id: rule.id.clone(),
            name: rule.spec.name.clone(),
            index,
            total,
        });
        let outcome = clean_rule(rule, request, &run);
        let _ = run.tx.send(CleanEvent::ItemDone(Box::new(outcome.clone())));
        items.push(outcome);
    }

    let report = CleanReport {
        dry_run: request.dry_run,
        mode: request.mode,
        started_at,
        elapsed: started.elapsed(),
        disk_before,
        disk_after: crate::disk::system_disk(),
        items,
        cancelled: run.cancel.load(Ordering::Relaxed),
    };
    if let Some(dir) = &run.audit_dir {
        crate::audit_log::record_clean(dir, &report, &failure_samples(&report.items));
    }
    report
}

fn clean_rule(rule: &Rule, request: &CleanRequest, run: &CleanRun) -> ItemOutcome {
    let started = Instant::now();
    let sweep = Sweep {
        run,
        rule,
        outcome: blank_outcome(&rule.id, &rule.spec.name),
        throttle: Throttle::new(),
        cancelled: false,
        failure_samples: 0,
    };

    // 仅报告的条目任何情况下都不清理，哪怕有人手工把它的 id 传进来。
    if rule.spec.clean == CleanAction::ReportOnly {
        return skip(sweep, "仅报告的条目不会被清理".to_string(), started);
    }
    if let Some(running) = crate::guard::first_running(&run.ctx.processes, &rule.spec.guard_processes) {
        return skip(sweep, format!("{running} 正在运行，已跳过"), started);
    }
    if rule.needs_admin && !run.ctx.elevated {
        return skip(sweep, "需要管理员权限".to_string(), started);
    }

    let mut sweep = sweep;

    // WinSxS 不经过按路径的校验：它不删任何文件，只把工作交给 Windows 自带的 DISM。
    // 按路径校验会把它当“系统关键子树”拒掉，那样提权之后也永远走不到 DISM。
    if crate::catalog::special_kind(&rule.spec) == Some(SpecialKind::WinSxS) {
        if request.dry_run {
            sweep.outcome.status = ItemStatus::DryRun;
            sweep.outcome.notes.push("预览模式，未执行 DISM".to_string());
            return finish(sweep, started);
        }
        return run_command(WINSXS_COMMAND, WINSXS_TIMEOUT, &[], sweep, started);
    }

    // 安全校验逐个目标重做一遍：从扫描到清理之间，磁盘可能已经变了。
    // 特征识别的条目有两点不同：只处理用户在报告里确认过的目录（重新识别时新冒出来的不碰），
    // 并且多过一层它自己的校验（仍在应用数据区内、目录名仍对得上）。
    let discovered = rule.source == RuleSource::Discovered;
    let approved = request.approved_targets.get(&rule.id);
    let mut targets: Vec<PathBuf> = Vec::new();
    for target in &rule.targets {
        if discovered && approved.is_some_and(|approved| {
            !approved.iter().any(|path| norm_key(path) == norm_key(target))
        }) {
            sweep.note(format!("不在已确认的名单里，跳过：{}", display_path(target)));
            continue;
        }
        let verdict = if discovered {
            crate::discover::check_target(rule, target, &request.options.excluded_paths, run.ctx)
        } else {
            safety::check_target(rule, target, &request.options.excluded_paths, run.ctx)
        };
        match verdict {
            safety::Verdict::Allow => targets.push(target.clone()),
            safety::Verdict::Deny(reason) => sweep.note(format!(
                "目标被安全校验拒绝（{reason}）：{}",
                display_path(target)
            )),
        }
    }
    if targets.is_empty() {
        return skip(sweep, "没有通过安全校验的目标".to_string(), started);
    }

    let measure = Measure::new(cutoff_for(rule, request.options.temp_retention_days), run.ctx);

    // 预览演算与扫描走同一个计量函数，所以演算数字与扫描报告一致。
    if request.dry_run {
        let tally = measure_rule(rule, &targets, &measure);
        sweep.outcome.bytes_freed = tally.size;
        sweep.outcome.files_deleted = tally.files;
        sweep.outcome.files_kept = tally.kept_files;
        sweep.outcome.status = ItemStatus::DryRun;
        sweep.outcome.notes.push("预览模式，未实际删除".to_string());
        return finish(sweep, started);
    }

    let mode = request.mode;
    if crate::catalog::special_kind(&rule.spec) == Some(SpecialKind::RecycleBin) {
        // 回收站里的东西本来就已删除，清空就是永久删除其内容，保留回收站目录本身。
        let no_cutoff = Measure::new(None, run.ctx);
        for target in &targets {
            if sweep.cancelled() {
                break;
            }
            if let Some(root) = canonical_root(target, &mut sweep) {
                sweep_dir(target, &root, &no_cutoff, DeleteMode::Permanent, &mut sweep);
            }
        }
        return resolve_status(sweep, started);
    }

    match rule.spec.clean {
        CleanAction::Command => run_command(
            rule.spec.command.as_deref().unwrap_or_default(),
            rule.spec.timeout(),
            &targets,
            sweep,
            started,
        ),
        _ => {
            for target in &targets {
                if sweep.cancelled() {
                    break;
                }
                if rule.spec.kind == RuleKind::File {
                    clean_file_target(target, &measure, mode, &mut sweep);
                } else {
                    clean_directory(rule, target, &measure, mode, &mut sweep);
                }
            }
            resolve_status(sweep, started)
        }
    }
}

fn canonical_root(target: &Path, sweep: &mut Sweep<'_>) -> Option<PathBuf> {
    match target.canonicalize() {
        Ok(root) => Some(root),
        Err(error) => {
            sweep.failure(format!("无法定位目标 {}：{error}", display_path(target)));
            None
        }
    }
}

/// `kind = file`：目标本身就是单个文件。
fn clean_file_target(target: &Path, measure: &Measure<'_>, mode: DeleteMode, sweep: &mut Sweep<'_>) {
    let meta = match std::fs::symlink_metadata(target) {
        Ok(meta) => meta,
        Err(_) => return,
    };
    if is_reparse_meta(&meta) || !meta.is_file() {
        sweep.kept();
        return;
    }
    let within_retention = measure
        .cutoff
        .zip(meta.modified().ok().and_then(unix_ms))
        .map_or(false, |(cutoff, modified)| modified >= cutoff);
    if within_retention {
        sweep.kept();
        return;
    }
    delete_verified(target, mode, None, sweep);
}

/// 目录类目标的入口：文件模式只删匹配的文件，目录模式删内容并保留目标本身。
fn clean_directory(rule: &Rule, target: &Path, measure: &Measure<'_>, mode: DeleteMode, sweep: &mut Sweep<'_>) {
    if rule.spec.clean == CleanAction::Files {
        let (_tally, files) = collect_files(rule, target, measure);
        for file in files {
            if sweep.cancelled() {
                break;
            }
            delete_verified(&file, mode, None, sweep);
        }
        return;
    }
    // 特征识别的目标在动手前再看一眼内容：目录名还认得出来，里面仍然像缓存，没有混进数据库或文档。
    if rule.source == RuleSource::Discovered && !crate::discover::still_junk(target) {
        sweep.note(format!("内容已不像缓存目录，跳过：{}", display_path(target)));
        return;
    }
    let Some(root) = canonical_root(target, sweep) else {
        return;
    };
    if mode == DeleteMode::RecycleBin && measure.cutoff.is_none() {
        recycle_children(target, &root, &Measure::new(None, sweep.run.ctx), sweep);
    } else {
        sweep_dir(target, &root, measure, mode, sweep);
    }
}

/// 删除一个文件前的复核与执行。`root` 是规则目标的规范化路径，用来确认文件仍在目标之下。
fn delete_verified(path: &Path, mode: DeleteMode, root: Option<&Path>, sweep: &mut Sweep<'_>) {
    let meta = match std::fs::symlink_metadata(path) {
        Ok(meta) => meta,
        Err(_) => return, // 已经不在了
    };
    if is_reparse_meta(&meta) || !meta.is_file() {
        sweep.kept();
        return;
    }
    if safety::is_protected_path(path, sweep.run.ctx) {
        sweep.kept();
        return;
    }
    if root.is_some_and(|root| !still_under(path, root)) {
        sweep.kept();
        return;
    }
    let result = match mode {
        DeleteMode::RecycleBin => sweep.recycle(&[path]),
        DeleteMode::Permanent => permanent_delete_file(path),
    };
    match result {
        Ok(()) => sweep.deleted(meta.len(), path),
        Err(error) if is_locked(&error) => sweep.locked(),
        Err(error) => sweep.failure(format!("删除失败 {}：{error}", display_path(path))),
    }
}

/// 没有保留期且送回收站时，把能整体送的直接子项成批送走，比逐个文件快得多。
/// 含链接、受保护内容或读不到的子目录不能整体送，留给逐项处理。
fn recycle_children(target: &Path, root: &Path, measure: &Measure<'_>, sweep: &mut Sweep<'_>) {
    let mut incomplete = false;
    let children = read_entries(target, &mut incomplete);
    if incomplete {
        sweep.note(format!("{} 里有内容读不到", display_path(target)));
    }

    let mut whole: Vec<(Entry, u64, u64)> = Vec::new();
    let mut deferred: Vec<Entry> = Vec::new();
    for child in children {
        if child.reparse || safety::is_protected_path(&child.path, measure.ctx) {
            sweep.kept();
            continue;
        }
        if child.is_dir {
            let sub = measure_dir(&child.path, measure, &mut |_, _, _| {});
            if sub.links > 0 || sub.protected > 0 || sub.incomplete {
                deferred.push(child);
            } else {
                whole.push((child, sub.files, sub.size));
            }
        } else {
            let len = child.len;
            whole.push((child, 1, len));
        }
    }

    for chunk in whole.chunks(RECYCLE_CHUNK) {
        if sweep.cancelled() {
            return;
        }
        let paths: Vec<&Path> = chunk.iter().map(|(entry, _, _)| entry.path.as_path()).collect();
        let files: u64 = chunk.iter().map(|(_, files, _)| files).sum();
        let bytes: u64 = chunk.iter().map(|(_, _, bytes)| bytes).sum();
        match sweep.recycle(&paths) {
            Ok(()) => {
                sweep.outcome.files_deleted += files;
                sweep.outcome.bytes_freed += bytes;
                sweep.progress(target);
            }
            Err(error) => {
                // 成批送失败时，这一批里可能有一部分已经送走。逐项重试，已不在的会被跳过。
                sweep.note(format!("成批送回收站失败，改为逐项处理：{error}"));
                for (entry, _, _) in chunk {
                    if sweep.cancelled() {
                        return;
                    }
                    handle_entry(entry.clone(), root, measure, DeleteMode::RecycleBin, sweep);
                }
            }
        }
    }

    for entry in deferred {
        if sweep.cancelled() {
            return;
        }
        handle_entry(entry, root, measure, DeleteMode::RecycleBin, sweep);
    }
}

/// 逐项处理一个目录的全部内容，自底向上。目录本身只在空了之后才删除。
fn sweep_dir(dir: &Path, root: &Path, measure: &Measure<'_>, mode: DeleteMode, sweep: &mut Sweep<'_>) {
    let mut incomplete = false;
    let entries = read_entries(dir, &mut incomplete);
    if incomplete {
        sweep.note(format!("{} 里有内容读不到", display_path(dir)));
    }
    for entry in entries {
        if sweep.cancelled() {
            return;
        }
        handle_entry(entry, root, measure, mode, sweep);
    }
}

/// 处理一个条目。目录先处理其内容，再尝试删除空目录；文件复核后删除。
fn handle_entry(entry: Entry, root: &Path, measure: &Measure<'_>, mode: DeleteMode, sweep: &mut Sweep<'_>) {
    if entry.reparse || safety::is_protected_path(&entry.path, measure.ctx) {
        sweep.kept();
        return;
    }
    if entry.is_dir {
        sweep_dir(&entry.path, root, measure, mode, sweep);
        if !sweep.cancelled {
            remove_empty_dir(&entry.path, sweep);
        }
        return;
    }
    if entry.is_within_retention(measure.cutoff) {
        sweep.kept();
        return;
    }
    delete_verified(&entry.path, mode, Some(root), sweep);
}

/// 子项处理完后，目录要么已空，要么装着被保留的东西。只删空目录，删不掉也不算失败。
fn remove_empty_dir(dir: &Path, sweep: &mut Sweep<'_>) {
    match std::fs::remove_dir(dir) {
        Ok(()) => {}
        Err(error) if is_harmless_dir_error(&error) => {}
        Err(error) => sweep.failure(format!("删除目录失败 {}：{error}", display_path(dir))),
    }
}

fn is_harmless_dir_error(error: &io::Error) -> bool {
    matches!(
        error.kind(),
        io::ErrorKind::NotFound | io::ErrorKind::DirectoryNotEmpty
    ) || error.raw_os_error() == Some(ERROR_DIR_NOT_EMPTY)
}

/// 错误码 32、33：文件正被其它程序占用。
fn is_locked(error: &io::Error) -> bool {
    matches!(error.raw_os_error(), Some(32) | Some(33))
}

/// 删除前复核：规范化后仍在目标之下，中途没有被换成指向别处的链接。
fn still_under(path: &Path, root: &Path) -> bool {
    path.canonicalize()
        .map(|canonical| canonical.starts_with(root))
        .unwrap_or(false)
}

/// 永久删除一个文件。只读属性会让删除失败，清掉只读再试一次。
fn permanent_delete_file(path: &Path) -> io::Result<()> {
    let extended = to_extended(path);
    let result = std::fs::remove_file(&extended);
    if result.is_ok() {
        return result;
    }
    if let Ok(meta) = std::fs::symlink_metadata(path) {
        let mut permissions = meta.permissions();
        if permissions.readonly() {
            permissions.set_readonly(false);
            if std::fs::set_permissions(path, permissions).is_ok() {
                return std::fs::remove_file(&extended);
            }
        }
    }
    result
}

/// 一个目标当前占用的字节数，用来核算外部命令前后腾出了多少空间。
fn tree_size(path: &Path, ctx: &SystemCtx) -> u64 {
    let measure = Measure::new(None, ctx);
    let meta = match std::fs::symlink_metadata(path) {
        Ok(meta) => meta,
        Err(_) => return 0,
    };
    if is_reparse_meta(&meta) {
        return 0;
    }
    if !meta.is_dir() {
        return meta.len();
    }
    measure_dir(path, &measure, &mut |_, _, _| {}).size
}

/// 执行一条外部命令规则：核算目标前后体积差作为释放量，退出码与输出末尾写进说明。
fn run_command(
    command: &str,
    timeout: Duration,
    targets: &[PathBuf],
    mut sweep: Sweep<'_>,
    started: Instant,
) -> ItemOutcome {
    if command.trim().is_empty() {
        sweep.outcome.status = ItemStatus::Failed;
        sweep.outcome.failed = 1;
        sweep.note("命令规则缺少 command 字段".to_string());
        return finish(sweep, started);
    }
    let ctx = sweep.run.ctx;
    let before: u64 = targets.iter().map(|target| tree_size(target, ctx)).sum();
    let result = (sweep.run.run_command)(command, timeout, sweep.run.cancel);
    let after: u64 = targets.iter().map(|target| tree_size(target, ctx)).sum();
    sweep.outcome.bytes_freed = before.saturating_sub(after);

    if result.timed_out {
        sweep.failure(format!("命令超时（超过 {} 秒），已终止", timeout.as_secs()));
    } else if sweep.run.cancel.load(Ordering::Relaxed) {
        sweep.cancelled = true;
        sweep.note("命令已取消".to_string());
    } else {
        match result.exit_code {
            Some(0) => {}
            Some(code) => sweep.failure(format!("命令以退出码 {code} 结束")),
            None => sweep.failure("命令未能启动".to_string()),
        }
    }
    let tail: String = result
        .output
        .chars()
        .rev()
        .take(200)
        .collect::<Vec<_>>()
        .into_iter()
        .rev()
        .collect();
    if !tail.trim().is_empty() {
        sweep.note(format!("输出末尾：{}", tail.trim()));
    }

    sweep.outcome.status = if sweep.cancelled {
        ItemStatus::Partial
    } else if sweep.outcome.failed > 0 {
        if sweep.outcome.bytes_freed > 0 {
            ItemStatus::Partial
        } else {
            ItemStatus::Failed
        }
    } else {
        ItemStatus::Cleaned
    };
    finish(sweep, started)
}

/// 取文本末尾至多 `max_bytes` 字节的一段，截断点落在字符边界上，不会切坏中文。
fn text_tail(text: &str, max_bytes: usize) -> &str {
    if text.len() <= max_bytes {
        return text;
    }
    let mut start = text.len() - max_bytes;
    while !text.is_char_boundary(start) {
        start += 1;
    }
    &text[start..]
}

/// 执行 `cmd /C <command>`，带时限，可被取消。
///
/// 命令进程和它启动的所有子进程都放进一个“关闭即终止”的作业：超时或取消时整棵进程树一起结束，
/// 不会留下 DISM 之类的进程在后台继续跑。两个输出管道各用一个线程持续读取，只留末尾一小段，
/// 命令输出再多也不会因为管道写满而卡住。
pub fn run_command_with_timeout(command: &str, timeout: Duration, cancel: &AtomicBool) -> CommandOutcome {
    let mut program = Command::new("cmd");
    program.arg("/C").arg(command).stdout(Stdio::piped()).stderr(Stdio::piped());
    // 图形界面进程没有控制台，不加这个标志会弹出黑色窗口。
    #[cfg(windows)]
    {
        use std::os::windows::process::CommandExt;
        const CREATE_NO_WINDOW: u32 = 0x0800_0000;
        program.creation_flags(CREATE_NO_WINDOW);
    }
    let mut child = match program.spawn() {
        Ok(child) => child,
        Err(_) => {
            return CommandOutcome {
                exit_code: None,
                timed_out: false,
                output: String::new(),
            }
        }
    };
    let mut job = kill_on_drop_job(&child);

    let tail = Arc::new(Mutex::new(String::new()));
    let mut readers = Vec::new();
    let pipes: Vec<Box<dyn Read + Send>> = [
        child.stdout.take().map(|pipe| Box::new(pipe) as Box<dyn Read + Send>),
        child.stderr.take().map(|pipe| Box::new(pipe) as Box<dyn Read + Send>),
    ]
    .into_iter()
    .flatten()
    .collect();
    for pipe in pipes {
        let tail = Arc::clone(&tail);
        readers.push(std::thread::spawn(move || {
            let mut reader = pipe;
            let mut buffer = [0u8; 4096];
            loop {
                match reader.read(&mut buffer) {
                    Ok(0) | Err(_) => break,
                    Ok(read) => {
                        let mut tail = tail.lock().unwrap_or_else(|poisoned| poisoned.into_inner());
                        tail.push_str(&String::from_utf8_lossy(&buffer[..read]));
                        let excess = tail.len().saturating_sub(COMMAND_OUTPUT_TAIL * 2);
                        if excess > 0 {
                            let kept = text_tail(&tail, COMMAND_OUTPUT_TAIL).to_string();
                            *tail = kept;
                        }
                    }
                }
            }
        }));
    }

    let deadline = Instant::now() + timeout;
    let (exit_code, timed_out) = loop {
        match child.try_wait() {
            Ok(Some(status)) => break (status.code(), false),
            Ok(None) => {}
            Err(_) => break (None, false),
        }
        if Instant::now() >= deadline || cancel.load(Ordering::Relaxed) {
            // 先关作业，把子进程树全部结束，再等命令进程本身。
            drop(job.take());
            let _ = child.kill();
            let _ = child.wait();
            break (None, Instant::now() >= deadline);
        }
        std::thread::sleep(Duration::from_millis(100));
    };
    // 正常结束时也关掉作业：命令若留下了后台子进程，不应让它们在清理结束后继续运行。
    drop(job.take());
    for reader in readers {
        let _ = reader.join();
    }

    let output = text_tail(&tail.lock().unwrap_or_else(|poisoned| poisoned.into_inner()), COMMAND_OUTPUT_TAIL).to_string();
    CommandOutcome {
        exit_code,
        timed_out,
        output,
    }
}

/// 一个作业对象的句柄。丢弃时句柄关闭，作业里的全部进程随之终止。
#[cfg(windows)]
struct KillOnDrop(windows_sys::Win32::Foundation::HANDLE);

#[cfg(windows)]
impl Drop for KillOnDrop {
    fn drop(&mut self) {
        unsafe {
            windows_sys::Win32::Foundation::CloseHandle(self.0);
        }
    }
}

/// 把 `child` 及其子孙进程放进一个作业对象。作业句柄被丢弃时，树里的进程全部终止。
/// 创建失败时返回 `None`，此时只有命令进程本身会被终止。
#[cfg(windows)]
fn kill_on_drop_job(child: &std::process::Child) -> Option<KillOnDrop> {
    use std::os::windows::io::AsRawHandle;
    use windows_sys::Win32::Foundation::{CloseHandle, HANDLE};
    use windows_sys::Win32::System::JobObjects::{
        AssignProcessToJobObject, CreateJobObjectW, JobObjectExtendedLimitInformation,
        SetInformationJobObject, JOBOBJECT_EXTENDED_LIMIT_INFORMATION,
        JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE,
    };

    unsafe {
        let job = CreateJobObjectW(std::ptr::null(), std::ptr::null());
        if job.is_null() {
            return None;
        }
        let mut limits: JOBOBJECT_EXTENDED_LIMIT_INFORMATION = std::mem::zeroed();
        limits.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
        let configured = SetInformationJobObject(
            job,
            JobObjectExtendedLimitInformation,
            (&limits as *const JOBOBJECT_EXTENDED_LIMIT_INFORMATION).cast(),
            std::mem::size_of::<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>() as u32,
        );
        if configured == 0 || AssignProcessToJobObject(job, child.as_raw_handle() as HANDLE) == 0 {
            CloseHandle(job);
            return None;
        }
        Some(KillOnDrop(job))
    }
}

#[cfg(not(windows))]
fn kill_on_drop_job(_child: &std::process::Child) -> Option<()> {
    None
}

/// 删除失败的样例，每组至多 3 条、总计至多 500 条，供审计日志使用。
pub fn failure_samples(items: &[ItemOutcome]) -> Vec<String> {
    let mut out = Vec::new();
    for item in items {
        for note in item.notes.iter().take(MAX_FAILURE_SAMPLES) {
            if out.len() >= 500 {
                return out;
            }
            out.push(format!("[{}] {}", item.name, note));
        }
    }
    out
}
