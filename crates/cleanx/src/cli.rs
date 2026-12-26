//! 命令行定义。scan / clean 子命令阻塞执行，只经由 Backend trait。

use std::path::PathBuf;
use std::sync::Arc;

use clap::{Parser, Subcommand, ValueEnum};
use cleanx_core::CoreBackend;
use cleanx_model::{
    Backend, CleanEvent, CleanRequest, DeleteMode, ScanEvent, ScanOptions,
    format_count, format_elapsed, format_size,
};

use crate::mock_backend::MockBackend;

#[derive(Parser)]
#[command(
    name = "CleanX",
    version,
    about = "C 盘清理工具：只读扫描，预览后再清理可再生的缓存与临时文件"
)]
pub struct Cli {
    /// 用演示数据代替真实引擎，不读取磁盘。
    #[arg(long, global = true)]
    pub demo: bool,

    /// 渲染到指定状态后保存一张 PNG 并退出。仅图形界面。
    #[arg(long, value_name = "PNG", global = true)]
    pub screenshot: Option<PathBuf>,

    /// 直接进入的状态：idle、scanning、results、confirm、cleaning、done。仅图形界面。
    #[arg(long, value_name = "STATE", global = true)]
    pub state: Option<String>,

    /// 窗口尺寸，如 1280x800。仅图形界面。
    #[arg(long, value_name = "WxH", global = true)]
    pub size: Option<String>,

    /// 读入一份扫描报告 JSON 并直接显示结果态。仅图形界面。
    #[arg(long, value_name = "JSON", global = true)]
    pub report: Option<PathBuf>,

    /// 摆状态时选中的条目 id，详情栏显示它。仅图形界面。
    #[arg(long, value_name = "ID", global = true)]
    pub select: Option<String>,

    #[command(subcommand)]
    pub cmd: Option<Cmd>,
}

#[derive(Subcommand)]
pub enum Cmd {
    /// 启动图形界面。
    Gui,
    /// 只读扫描：统计每条规则可清理的体积，不删除任何文件。
    Scan {
        /// 把扫描报告 JSON 写到该文件，供 gui --report 与 clean 使用。
        #[arg(long, value_name = "JSON")]
        out: Option<PathBuf>,
        /// 临时文件保留天数，最近 N 天内改过的临时文件不计入。
        #[arg(long, value_name = "N", default_value_t = 1)]
        retention_days: u32,
        /// 并行度，0 表示自动，上限 8。
        #[arg(long, value_name = "N", default_value_t = 0)]
        threads: usize,
    },
    /// 清理指定的规则。规则 id 来自 scan 的输出。
    Clean {
        /// 要清理的规则 id，逗号分隔。
        #[arg(long, value_delimiter = ',')]
        ids: Vec<String>,
        /// 删除方式。
        #[arg(long, value_enum, default_value_t = ModeArg::Recycle)]
        mode: ModeArg,
        /// 只演算不删除，用来核对将要清理的内容。
        #[arg(long)]
        dry_run: bool,
        /// 与 scan 相同的保留天数，否则演算结果对不上。
        #[arg(long, value_name = "N", default_value_t = 1)]
        retention_days: u32,
        /// 把清理结果 JSON 写到该文件。
        #[arg(long, value_name = "JSON")]
        out: Option<PathBuf>,
    },
}

#[derive(ValueEnum, Clone, Copy)]
pub enum ModeArg {
    Recycle,
    Permanent,
}

impl From<ModeArg> for DeleteMode {
    fn from(mode: ModeArg) -> Self {
        match mode {
            ModeArg::Recycle => DeleteMode::RecycleBin,
            ModeArg::Permanent => DeleteMode::Permanent,
        }
    }
}

/// 图形界面与命令行共用的后端选择。
pub fn make_backend(demo: bool) -> Arc<dyn Backend> {
    if demo {
        Arc::new(MockBackend::new())
    } else {
        Arc::new(CoreBackend)
    }
}

fn scan_options(retention_days: u32, threads: usize) -> ScanOptions {
    ScanOptions {
        temp_retention_days: retention_days,
        excluded_paths: Vec::new(),
        threads,
    }
}

fn write_json<T: serde::Serialize>(value: &T, path: &PathBuf) -> Result<(), String> {
    let bytes = serde_json::to_vec_pretty(value).map_err(|error| error.to_string())?;
    if let Some(parent) = path.parent() {
        std::fs::create_dir_all(parent).map_err(|error| error.to_string())?;
    }
    std::fs::write(path, bytes).map_err(|error| error.to_string())
}

/// 把事件流读到 `Finished` 为止，其间把进度事件转给 `on_event`。
fn drain<E, R>(events: crossbeam_channel::Receiver<E>, finished: fn(E) -> Option<R>, mut on_event: impl FnMut(E)) -> Option<R>
where
    E: Clone,
{
    // 发送端在工作线程结束时关闭；Finished 一定会先于关闭到达。
    for event in events.iter() {
        if let Some(report) = finished(event.clone()) {
            return Some(report);
        }
        on_event(event);
    }
    None
}

pub fn run_scan(
    backend: Arc<dyn Backend>,
    out: Option<PathBuf>,
    retention_days: u32,
    threads: usize,
) -> i32 {
    let handle = backend.start_scan(scan_options(retention_days, threads));
    let mut notices: Vec<String> = Vec::new();
    let report = drain(
        handle.events,
        |event| match event {
            ScanEvent::Finished(report) => Some(*report),
            _ => None,
        },
        |event| {
            if let ScanEvent::Notice(message) = event {
                notices.push(message);
            }
        },
    );
    let Some(report) = report else {
        eprintln!("扫描没有正常结束。");
        return 2;
    };

    if report.cancelled {
        println!("扫描已取消，以下是不完整的结果。");
    }
    for notice in &notices {
        println!("提示：{notice}");
    }
    println!(
        "扫描完成：{} 条规则命中，可清理 {}，其中默认勾选 {}；耗时 {}；管理员权限：{}",
        report.stats.len(),
        format_size(report.selectable_size()),
        format_size(report.default_checked_size()),
        format_elapsed(report.elapsed),
        if report.elevated { "有" } else { "无" },
    );
    println!();
    println!("{:<24}{:>12}{:>10}", "分类", "可清理", "项数");
    for category in report.categories() {
        println!(
            "{:<24}{:>12}{:>10}",
            category.name,
            format_size(category.size),
            format_count(category.file_count)
        );
    }

    let mut blocked = std::collections::BTreeMap::new();
    let mut report_only = 0usize;
    let mut listed = 0;
    println!();
    println!("可清理的规则（按体积降序，最多列 40 条）：");
    println!("  {:<22}{:<8}{:>10}{:>9}  {}", "id", "档位", "可清理", "项数", "名称");
    for stat in &report.stats {
        if !stat.selectable {
            if stat.action == cleanx_model::CleanAction::ReportOnly {
                report_only += 1;
            }
            *blocked.entry(stat.blocked.clone().unwrap_or_else(|| "不可清理".into())).or_insert(0usize) += 1;
            continue;
        }
        if listed < 40 {
            println!(
                "  {:<22}{:<8}{:>10}{:>9}  {}",
                stat.rule_id,
                stat.risk.label(),
                format_size(stat.size),
                format_count(stat.file_count),
                stat.name
            );
            listed += 1;
        }
    }
    if report.stats.len() > listed {
        println!("  …… 其余 {} 条见 --out 输出的 JSON", report.stats.len() - listed);
    }
    println!();
    println!("仅报告、不清理：{report_only} 条");
    for (reason, count) in &blocked {
        println!("未列入（{reason}）：{count} 条");
    }

    if let Some(path) = out {
        match write_json(&report, &path) {
            Ok(()) => println!("报告已写入 {}", path.display()),
            Err(error) => {
                eprintln!("写入报告失败：{error}");
                return 3;
            }
        }
    }
    0
}

pub fn run_clean(
    backend: Arc<dyn Backend>,
    ids: Vec<String>,
    mode: ModeArg,
    dry_run: bool,
    retention_days: u32,
    out: Option<PathBuf>,
) -> i32 {
    if ids.is_empty() {
        eprintln!("--ids 不能为空，例如 --ids builtin:12,builtin:15");
        return 1;
    }
    let request = CleanRequest {
        rule_ids: ids,
        mode: mode.into(),
        dry_run,
        options: scan_options(retention_days, 0),
        // 命令行里直接按 id 清理：特征识别的条目认它当前识别到的全部目标。
        approved_targets: Default::default(),
    };
    if dry_run {
        println!("[预览模式] 只演算，不删除任何文件。");
    }
    let handle = backend.start_clean(request);
    let report = drain(
        handle.events,
        |event| match event {
            CleanEvent::Finished(report) => Some(*report),
            _ => None,
        },
        |event| match event {
            CleanEvent::ItemDone(outcome) => println!(
                "{:<8}{:<12}{:>10}{:>8} 个文件{}",
                outcome.status.label(),
                outcome.name,
                format_size(outcome.bytes_freed),
                format_count(outcome.files_deleted),
                if outcome.notes.is_empty() {
                    String::new()
                } else {
                    format!("  {}", outcome.notes.join("；"))
                }
            ),
            CleanEvent::Notice(message) => println!("提示：{message}"),
            _ => {}
        },
    );
    let Some(report) = report else {
        eprintln!("清理没有正常结束。");
        return 2;
    };

    println!();
    println!(
        "{}：{} 条规则，移除 {}、{} 个文件{}；耗时 {}",
        if report.dry_run { "演算完成" } else { "清理完成" },
        report.items.len(),
        format_size(report.bytes_freed()),
        format_count(report.files_deleted()),
        match report.unfinished_items() {
            0 => String::new(),
            count => format!("，{count} 条未全部完成"),
        },
        format_elapsed(report.elapsed),
    );
    if !report.dry_run {
        let delta = report.disk_free_delta();
        println!(
            "系统盘可用空间{} {}",
            if delta >= 0 { "增加" } else { "减少" },
            format_size(delta.unsigned_abs())
        );
    }
    let locked: u64 = report.files_locked();
    if locked > 0 {
        println!("有 {locked} 个文件正被其它程序占用，已跳过。");
    }

    if let Some(path) = out {
        match write_json(&report, &path) {
            Ok(()) => println!("结果已写入 {}", path.display()),
            Err(error) => {
                eprintln!("写入结果失败：{error}");
                return 3;
            }
        }
    }
    if report.unfinished_items() > 0 {
        4
    } else {
        0
    }
}
