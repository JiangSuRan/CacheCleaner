//! CleanX 清理引擎：规则加载、并行扫描、安全校验与删除执行。
//!
//! 界面（crates/cleanx）只依赖 `cleanx_model::Backend`；命令行可直接用
//! [`rules`]、[`scan_blocking`]、[`clean_blocking`]。

pub mod audit_log;
pub mod catalog;
pub mod clean;
pub mod discover;
pub mod disk;
pub mod elevation;
pub mod guard;
pub mod paths;
pub mod safety;
pub mod scan;
pub mod specials;
pub mod sysctx;

use std::any::Any;
use std::collections::BTreeSet;
use std::panic::{catch_unwind, AssertUnwindSafe};
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Mutex};
use std::time::Duration;

use cleanx_model::*;

use sysctx::SystemCtx;

/// 保证 `Finished` 恰好发一次。
///
/// 正常路径用 [`FinishGuard::finish`] 登记结果；之后无论是正常返回还是 panic 展开，
/// `Drop` 都会把登记的结果发出去。界面因此永远不会停在“扫描中”。
struct FinishGuard<E: 'static> {
    result: Mutex<Option<E>>,
    tx: crossbeam_channel::Sender<E>,
    sent: AtomicBool,
}

impl<E: 'static> FinishGuard<E> {
    fn new(tx: crossbeam_channel::Sender<E>) -> Self {
        Self {
            result: Mutex::new(None),
            tx,
            sent: AtomicBool::new(false),
        }
    }

    fn finish(&self, event: E) {
        *self.lock() = Some(event);
    }

    fn lock(&self) -> std::sync::MutexGuard<'_, Option<E>> {
        self.result.lock().unwrap_or_else(|poisoned| poisoned.into_inner())
    }
}

impl<E: 'static> Drop for FinishGuard<E> {
    fn drop(&mut self) {
        if !self.sent.swap(true, Ordering::SeqCst) {
            if let Some(event) = self.lock().take() {
                let _ = self.tx.send(event);
            }
        }
    }
}

fn panic_message(panic: Box<dyn Any + Send>) -> String {
    if let Some(text) = panic.downcast_ref::<&str>() {
        (*text).to_string()
    } else if let Some(text) = panic.downcast_ref::<String>() {
        text.clone()
    } else {
        "未知错误".to_string()
    }
}

/// 运行 `body`。无论它是正常返回还是 panic，都恰好发一次 `Finished`：
/// 正常时发它的结果，panic 时发 `fallback` 的结果。
fn run_guarded<R: Clone, E: 'static>(
    tx: &crossbeam_channel::Sender<E>,
    wrap: fn(R) -> E,
    fallback: impl FnOnce() -> R,
    body: impl FnOnce() -> R,
) -> R {
    let guard = FinishGuard::new(tx.clone());
    let result = catch_unwind(AssertUnwindSafe(body));
    let report = result.unwrap_or_else(|panic| {
        log::error!("引擎内部出错：{}", panic_message(panic));
        fallback()
    });
    guard.finish(wrap(report.clone()));
    report
}

/// 加载全部规则（真实环境）。返回的规则同时已填充保护根。
pub fn rules() -> Vec<Rule> {
    let mut ctx = SystemCtx::real();
    catalog::load_rules(&mut ctx)
}

/// 规则清单之外，再按特征识别找出没登记的缓存，并到规则列表里。
/// 已有规则覆盖的目录不再重复识别，所以同一个目录只会出现在一个地方。
/// 扫描与清理都走这里，两边看到的 `auto:` 条目因此一致。
fn with_discovered(
    rules: Vec<Rule>,
    ctx: &SystemCtx,
    options: &ScanOptions,
    cancel: &AtomicBool,
) -> Vec<Rule> {
    let covered: BTreeSet<String> = rules
        .iter()
        .flat_map(|rule| rule.targets.iter().map(|target| paths::norm_key(target)))
        .collect();
    let threads = scan::effective_threads(options);
    let discovered = discover::discover(ctx, &options.excluded_paths, &covered, cancel, threads);
    let mut rules = rules;
    if !discovered.is_empty() {
        log::info!("特征识别出 {} 组规则清单之外的缓存", discovered.len());
        rules.extend(discovered);
    }
    rules
}

fn scan_run<'a>(
    ctx: &'a SystemCtx,
    options: &'a ScanOptions,
    tx: &crossbeam_channel::Sender<ScanEvent>,
    cancel: &'a AtomicBool,
) -> scan::ScanRun<'a> {
    scan::ScanRun {
        ctx,
        options,
        tx: tx.clone(),
        cancel,
    }
}

/// 引擎没能正常完成时返回的扫描报告：空的，标记为已取消。
fn aborted_scan_report() -> ScanReport {
    ScanReport {
        started_at: now_unix_ms(),
        elapsed: Duration::ZERO,
        disk_before: disk::system_disk(),
        elevated: elevation::is_elevated(),
        stats: Vec::new(),
        cancelled: true,
        not_found: 0,
        incomplete: 0,
    }
}

/// 引擎没能正常完成时返回的清理报告：没有任何条目，标记为已取消。
fn aborted_clean_report(request: &CleanRequest) -> CleanReport {
    let disk = disk::system_disk();
    CleanReport {
        dry_run: request.dry_run,
        mode: request.mode,
        started_at: now_unix_ms(),
        elapsed: Duration::ZERO,
        disk_before: disk.clone(),
        disk_after: disk,
        items: Vec::new(),
        cancelled: true,
    }
}

/// 阻塞版扫描：最终恰好收到一次 `Finished`。
pub fn scan_blocking(
    options: &ScanOptions,
    tx: crossbeam_channel::Sender<ScanEvent>,
    cancel: &AtomicBool,
) -> ScanReport {
    // 规则加载也放在兜底之内：数据有问题时调用方拿到一份“已取消”的报告，而不是永远等着。
    run_guarded(
        &tx,
        |report| ScanEvent::Finished(Box::new(report)),
        aborted_scan_report,
        || {
            // 加载规则时会顺手填好保护根，所以扫描必须用同一个上下文。
            let mut ctx = SystemCtx::real();
            let rules = catalog::load_rules(&mut ctx);
            let rules = with_discovered(rules, &ctx, options, cancel);
            scan::run_scan(rules, scan_run(&ctx, options, &tx, cancel))
        },
    )
}

/// 用外部给定的规则与环境扫描（测试注入用）。
pub fn scan_rules_with_ctx(
    rules: &[Rule],
    ctx: &SystemCtx,
    options: &ScanOptions,
    tx: crossbeam_channel::Sender<ScanEvent>,
    cancel: &AtomicBool,
) -> ScanReport {
    run_guarded(
        &tx,
        |report| ScanEvent::Finished(Box::new(report)),
        aborted_scan_report,
        || scan::run_scan(rules.to_vec(), scan_run(ctx, options, &tx, cancel)),
    )
}

/// 阻塞版清理。回收站走真实 trash crate，审计日志写到用户目录。
pub fn clean_blocking(
    request: &CleanRequest,
    tx: crossbeam_channel::Sender<CleanEvent>,
    cancel: &AtomicBool,
) -> CleanReport {
    run_guarded(
        &tx,
        |report| CleanEvent::Finished(Box::new(report)),
        || aborted_clean_report(request),
        || {
            let mut ctx = SystemCtx::real();
            let rules = catalog::load_rules(&mut ctx);
            // 特征识别的条目不在清单里，只能重新识别一遍才能按 id 找到。
            let rules = with_discovered(rules, &ctx, &request.options, cancel);
            clean::run_clean(
                &rules,
                request,
                clean::CleanRun {
                    ctx: &ctx,
                    tx: tx.clone(),
                    cancel,
                    recycle: &real_recycle,
                    run_command: &clean::run_command_with_timeout,
                    audit_dir: audit_log::log_dir(),
                },
            )
        },
    )
}

fn real_recycle(paths: &[&Path]) -> std::io::Result<()> {
    trash::delete_all(paths.iter().copied())
        .map_err(|error| std::io::Error::new(std::io::ErrorKind::Other, format!("回收站操作失败：{error}")))
}

/// 测试入口里的外部命令执行方式：一律拒绝。
///
/// 曾经有一条测试因为漏设了提权标志，一路走到真实执行器，在开发机上启动了 DISM 组件清理。
/// 所以默认的测试入口不允许执行任何外部命令；要验证命令行为的测试必须显式改用
/// [`clean_with_runner`] 并自己注入执行器。
fn refuse_command(command: &str, _timeout: Duration, _cancel: &AtomicBool) -> clean::CommandOutcome {
    panic!("测试入口 clean_with_ctx 不执行外部命令，却收到了：{command}");
}

/// 用外部给定的规则、环境与回收站实现清理（测试注入用）。不写审计日志，也不执行外部命令。
pub fn clean_with_ctx(
    rules: &[Rule],
    ctx: &SystemCtx,
    request: &CleanRequest,
    tx: crossbeam_channel::Sender<CleanEvent>,
    cancel: &AtomicBool,
    recycle: &dyn Fn(&[&Path]) -> std::io::Result<()>,
) -> CleanReport {
    clean_with_runner(rules, ctx, request, tx, cancel, recycle, &refuse_command)
}

/// 同 [`clean_with_ctx`]，但外部命令交给 `run_command` 执行。
/// 只有确实要验证命令行为的测试才用它，并且必须清楚这条测试会启动真实进程。
pub fn clean_with_runner(
    rules: &[Rule],
    ctx: &SystemCtx,
    request: &CleanRequest,
    tx: crossbeam_channel::Sender<CleanEvent>,
    cancel: &AtomicBool,
    recycle: &dyn Fn(&[&Path]) -> std::io::Result<()>,
    run_command: clean::CommandRunner<'_>,
) -> CleanReport {
    run_guarded(
        &tx,
        |report| CleanEvent::Finished(Box::new(report)),
        || aborted_clean_report(request),
        || {
            clean::run_clean(
                rules,
                request,
                clean::CleanRun {
                    ctx,
                    tx: tx.clone(),
                    cancel,
                    recycle,
                    run_command,
                    audit_dir: None,
                },
            )
        },
    )
}

/// 在工作线程里跑 `work`。线程起不来时立即放入 `fallback` 并置取消位，
/// 返回的接收端照样能等到 `Finished`。
fn spawn_worker<E: Send + 'static>(
    fallback: E,
    work: impl FnOnce(crossbeam_channel::Sender<E>, Arc<AtomicBool>) + Send + 'static,
) -> (crossbeam_channel::Receiver<E>, Arc<AtomicBool>) {
    let (tx, events) = crossbeam_channel::unbounded();
    let cancel = Arc::new(AtomicBool::new(false));
    let worker_cancel = Arc::clone(&cancel);
    let worker_tx = tx.clone();
    let spawned = std::thread::Builder::new()
        .name("cleanx-worker".into())
        .spawn(move || work(worker_tx, worker_cancel));
    if spawned.is_err() {
        log::error!("后台线程启动失败");
        cancel.store(true, Ordering::SeqCst);
        let _ = tx.send(fallback);
    }
    (events, cancel)
}

/// 默认后端实现。
#[derive(Debug, Default, Clone, Copy)]
pub struct CoreBackend;

impl Backend for CoreBackend {
    fn is_elevated(&self) -> bool {
        elevation::is_elevated()
    }

    fn system_disk(&self) -> DiskInfo {
        disk::system_disk()
    }

    fn start_scan(&self, options: ScanOptions) -> ScanHandle {
        let (events, cancel) = spawn_worker(
            ScanEvent::Finished(Box::new(aborted_scan_report())),
            move |tx, cancel| {
                scan_blocking(&options, tx, &cancel);
            },
        );
        ScanHandle { events, cancel }
    }

    fn start_clean(&self, request: CleanRequest) -> CleanHandle {
        let fallback = CleanEvent::Finished(Box::new(aborted_clean_report(&request)));
        let (events, cancel) = spawn_worker(fallback, move |tx, cancel| {
            clean_blocking(&request, tx, &cancel);
        });
        CleanHandle { events, cancel }
    }

    fn relaunch_elevated(&self) -> std::io::Result<()> {
        elevation::relaunch_elevated()
    }
}

/// 审计日志所在的目录，供界面“查看日志”用。
pub fn audit_log_dir() -> Option<PathBuf> {
    audit_log::log_dir()
}
