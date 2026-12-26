//! 集成测试共用的小工具。全部在 `std::env::temp_dir()` 下的自建目录里进行，
//! 绝不触碰真实系统路径，也绝不调用真实的回收站。

#![allow(dead_code)]

use std::path::{Path, PathBuf};
use std::sync::atomic::AtomicBool;
use std::sync::Mutex;
use std::time::{Duration, SystemTime};

use cleanx_core::sysctx::SystemCtx;
use cleanx_core::{clean_with_ctx, scan_rules_with_ctx};
use cleanx_model::{
    CleanEvent, CleanRequest, CleaningRule, Rule, RuleBase, RuleKind, RuleSource, RiskLevel,
    ScanEvent, ScanOptions,
};

pub fn temp_root(tag: &str) -> PathBuf {
    let root = std::env::temp_dir().join(format!("cleanx-test-{}-{}", tag, std::process::id()));
    let _ = std::fs::remove_dir_all(&root);
    std::fs::create_dir_all(&root).unwrap();
    root
}

/// 一条最普通的规则：删目录内容，安全档。
pub fn spec(name: &str, base: RuleBase, rel: &str) -> CleaningRule {
    CleaningRule {
        name: name.into(),
        category: "测试".into(),
        base: Some(base),
        path: Some(rel.into()),
        desc: "测试规则".into(),
        risk: RiskLevel::Safe,
        kind: RuleKind::Path,
        clean: cleanx_model::CleanAction::Directory,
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

/// 目标就是 `base` 下的 `rel` 这一个目录。
pub fn rule(id: &str, ctx: &SystemCtx, base: RuleBase, rel: &str, spec: CleaningRule) -> Rule {
    let target = ctx.base(base).unwrap().join(rel);
    Rule {
        id: id.into(),
        spec,
        source: RuleSource::Builtin,
        targets: vec![target],
        never_touch: vec![],
        needs_admin: false,
    }
}

pub fn write_file(path: &Path, size: usize) {
    if let Some(parent) = path.parent() {
        std::fs::create_dir_all(parent).unwrap();
    }
    std::fs::write(path, vec![0u8; size]).unwrap();
}

/// 把文件的最后修改时间改到 `days_ago` 天前。
pub fn age_file(path: &Path, days_ago: u64) {
    let file = std::fs::OpenOptions::new().write(true).open(path).unwrap();
    file.set_modified(SystemTime::now() - Duration::from_secs(86_400 * days_ago))
        .unwrap();
}

pub fn scan(rules: &[Rule], ctx: &SystemCtx, options: ScanOptions) -> (cleanx_model::ScanReport, Vec<ScanEvent>) {
    let (tx, rx) = crossbeam_channel::unbounded();
    let report = scan_rules_with_ctx(rules, ctx, &options, tx, &AtomicBool::new(false));
    (report, rx.iter().collect())
}

pub fn request(rule_ids: &[&str], mode: cleanx_model::DeleteMode, dry_run: bool) -> CleanRequest {
    CleanRequest {
        rule_ids: rule_ids.iter().map(|id| id.to_string()).collect(),
        mode,
        dry_run,
        options: ScanOptions::default(),
        approved_targets: Default::default(),
    }
}

/// 回收站的替身：把送来的东西挪进 `stash`，并记下每一个被送走的路径。
pub fn stash_recycle<'a>(
    stash: &'a Path,
    sent: &'a Mutex<Vec<PathBuf>>,
) -> impl Fn(&[&Path]) -> std::io::Result<()> + 'a {
    move |paths: &[&Path]| {
        for (index, path) in paths.iter().enumerate() {
            let name = path
                .file_name()
                .map(|name| name.to_string_lossy().into_owned())
                .unwrap_or_default();
            std::fs::rename(path, stash.join(format!("{index}-{name}")))?;
            sent.lock().unwrap().push(path.to_path_buf());
        }
        Ok(())
    }
}

pub fn clean(
    rules: &[Rule],
    ctx: &SystemCtx,
    request: &CleanRequest,
    recycle: &dyn Fn(&[&Path]) -> std::io::Result<()>,
) -> (cleanx_model::CleanReport, Vec<CleanEvent>) {
    let (tx, rx) = crossbeam_channel::unbounded();
    let report = clean_with_ctx(rules, ctx, request, tx, &AtomicBool::new(false), recycle);
    (report, rx.iter().collect())
}

/// 一律拒绝的回收站替身。用到它的测试不应该触达回收站。
pub fn no_recycle(_paths: &[&Path]) -> std::io::Result<()> {
    Err(std::io::Error::new(std::io::ErrorKind::Other, "这个测试不应触达回收站"))
}

/// 同 [`clean`]，但外部命令交给 `runner` 执行，测试用它避免跑真实的 DISM。
pub fn clean_with_runner(
    rules: &[Rule],
    ctx: &SystemCtx,
    request: &CleanRequest,
    recycle: &dyn Fn(&[&Path]) -> std::io::Result<()>,
    runner: cleanx_core::clean::CommandRunner<'_>,
) -> (cleanx_model::CleanReport, Vec<CleanEvent>) {
    let (tx, rx) = crossbeam_channel::unbounded();
    let report = cleanx_core::clean_with_runner(rules, ctx, request, tx, &AtomicBool::new(false), recycle, runner);
    (report, rx.iter().collect())
}
