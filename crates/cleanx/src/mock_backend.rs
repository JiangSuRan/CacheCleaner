//! 演示后端：生成一份确定、贴近真实的报告，扫描约 3 秒逐条推进。
//! 不碰任何真实磁盘文件。

use std::path::PathBuf;
use std::sync::Arc;
use std::time::Duration;

use serde::{Deserialize, Serialize};

use cleanx_model as model;
use cleanx_model::{
    Backend, CleanAction, CleanEvent, CleanHandle, CleanReport, CleanRequest,
    DiskInfo, FileSample, ItemOutcome, ItemStatus, RiskLevel, RuleStat, ScanEvent, ScanHandle,
    ScanOptions,
};

/// 与 GUI 共享的演示报告（--report 读入后也走这个结构）。
#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct DemoData {
    pub disk: DiskInfo,
    pub stats: Vec<RuleStat>,
}

/// 组装演示扫描的最终报告。`scan_ms` 只影响事件推进节奏。
pub fn demo_report() -> DemoData {
    let disk = DiskInfo {
        root: "C:\\".into(),
        total: 512_110_190_592,
        free: 23_456_000_000,
    };
    let stats = vec![
        rule(
            "builtin:cargo-registry", "Cargo 注册表缓存", "开发与AI",
            "Rust Cargo crate 压缩包缓存，下次编译按需重下",
            RiskLevel::Safe, CleanAction::Directory,
            [user(".cargo\\registry\\cache")], 3_180_000_000, 5_871,
            "上次编译留下的 crate 压缩包，按需自动重新下载",
            SampleMode::Normal, false, false, None,
        ),
        rule(
            "builtin:npm-cache", "npm 缓存", "开发与AI",
            "Node.js 包管理器缓存",
            RiskLevel::Safe, CleanAction::Directory,
            [user("AppData\\Local\\npm-cache")], 2_412_000_000, 15_204,
            "npm install 的下载缓存，与已安装项目无关",
            SampleMode::Normal, false, false, None,
        ),
        rule(
            "builtin:pip-cache", "pip 缓存", "开发与AI",
            "Python 包管理器缓存，清理后不影响已安装的包",
            RiskLevel::Safe, CleanAction::Directory,
            [user("AppData\\Local\\pip\\cache")], 1_934_000_000, 8_432,
            "最近 1 天内下载的包已按保留策略排除",
            SampleMode::Normal, false, false, None,
        ),
        rule(
            "agent:claude-code:sessions", "AI 会话日志", "开发与AI",
            "AI 编程助手的历史会话与日志",
            RiskLevel::Safe, CleanAction::Files,
            [user(".claude\\projects\\*.log")], 321_000_000, 1_042,
            "仅删除日志与会话备份，配置与凭据绝不触碰",
            SampleMode::Normal, false, false, None,
        ),
        rule(
            "builtin:recycle-bin", "回收站", "文件与回收站",
            "回收站中已删除超过 30 天的文件",
            RiskLevel::Safe, CleanAction::Command,
            [], 1_312_000_000, 217,
            "整站清空，清空后不可恢复",
            SampleMode::Normal, false, false, None,
        ),
        rule(
            "builtin:chrome-cache", "Chrome 浏览器缓存", "浏览器",
            "Chrome 网页缓存与缩略图",
            RiskLevel::Safe, CleanAction::Directory,
            [user("AppData\\Local\\Google\\Chrome\\User Data\\Default\\Cache")],
            1_642_000_000, 9_318,
            "chrome 正在运行，本次已跳过；关闭后重扫可清理",
            SampleMode::Normal, false, false,
            Some("chrome 正在运行，已跳过".into()),
        ),
        rule(
            "builtin:windows-temp", "Windows 临时文件", "系统与驱动",
            "%WINDIR%\\Temp 下的临时文件",
            RiskLevel::Safe, CleanAction::Directory,
            [windows("Temp")], 1_108_000_000, 3_844,
            "系统目录，需要管理员权限才能完整清理",
            SampleMode::Normal, true, false, None,
        ),
        rule(
            "builtin:update-cache", "Windows 更新缓存", "系统与驱动",
            "Windows 更新下载与备份文件",
            RiskLevel::Warn, CleanAction::Directory,
            [windows("SoftwareDistribution\\Download")], 2_104_000_000, 1_260,
            "已安装的更新不受影响，但清空后无法卸载最近的更新",
            SampleMode::Normal, true, false, None,
        ),
        rule(
            "builtin:dump-files", "系统错误转储", "系统与驱动",
            "系统崩溃时生成的内存转储与小型转储",
            RiskLevel::Warn, CleanAction::Files,
            [windows("Minidump"), windows("MEMORY.DMP")], 486_000_000, 12,
            "排查蓝屏问题前请先保留最新一份",
            SampleMode::Normal, true, false, None,
        ),
        rule(
            "builtin:playwright", "Playwright 浏览器内核", "开发与AI",
            "Playwright 下载的 Chromium/Firefox/WebKit 测试内核",
            RiskLevel::Warn, CleanAction::Directory,
            [user("AppData\\Local\\ms-playwright")], 1_438_000_000, 342,
            "删除后可用 playwright install 重新下载，单内核约 300 MB",
            SampleMode::Normal, false, false, None,
        ),
        rule(
            "builtin:cookies", "浏览器 Cookie 与登录数据", "浏览器",
            "各浏览器的 Cookie、自动登录与表单数据",
            RiskLevel::Danger, CleanAction::Files,
            [user("AppData\\Local\\Google\\Chrome\\User Data\\Default\\Cookies")],
            118_000_000, 46,
            "删除后所有网站的登录状态丢失，必须逐项确认",
            SampleMode::Normal, false, true, None,
        ),
        rule(
            "agent:edge-locked", "Edge 浏览器缓存", "浏览器",
            "Edge 网页缓存与服务工作线程",
            RiskLevel::Safe, CleanAction::Directory,
            [user("AppData\\Local\\Microsoft\\Edge\\User Data\\Default\\Cache")],
            902_000_000, 4_506,
            "msedge 正在运行，部分文件被占用",
            SampleMode::Normal, false, false,
            Some("msedge 正在运行，预计部分文件删不掉".into()),
        ),
        rule(
            "report:hiberfil", "休眠文件（仅报告）", "系统与驱动",
            "hiberfil.sys 占用约内存 40% 的空间",
            RiskLevel::Warn, CleanAction::ReportOnly,
            [PathBuf::from("C:\\hiberfil.sys")], 6_540_000_000, 1,
            "执行 powercfg /h off 可释放，界面不代删",
            SampleMode::Normal, false, false, None,
        ),
        rule(
            "report:dism", "组件存储清理（仅报告）", "系统与驱动",
            "DISM 可分析并压缩 WinSxS 组件存储",
            RiskLevel::Warn, CleanAction::ReportOnly,
            [windows("WinSxS")], 0, 0,
            "需要以管理员身份运行 DISM /Online /Cleanup-Image /StartComponentCleanup",
            SampleMode::Normal, true, false, None,
        ),
    ];
    DemoData { disk, stats }
}

// ---- 构造辅助 ----

/// 演示数据里的用户目录取当前用户的，源码里不写死某个用户名。
fn home() -> PathBuf {
    std::env::var_os("USERPROFILE")
        .map(PathBuf::from)
        .unwrap_or_else(|| PathBuf::from(r"C:\Users\Example"))
}

fn user(rel: &str) -> PathBuf {
    home().join(rel.replace('\\', std::path::MAIN_SEPARATOR_STR))
}
fn windows(rel: &str) -> PathBuf {
    PathBuf::from(r"C:\Windows").join(rel.replace('\\', std::path::MAIN_SEPARATOR_STR))
}

#[derive(Clone, Copy)]
enum SampleMode { Normal }

#[allow(clippy::too_many_arguments)]
fn rule(
    id: &str,
    name: &str,
    category: &str,
    desc: &str,
    risk: RiskLevel,
    action: CleanAction,
    targets: impl IntoIterator<Item = PathBuf>,
    size: u64,
    file_count: u64,
    reason: &str,
    _mode: SampleMode,
    needs_admin: bool,
    never_auto_check: bool,
    blocked: Option<String>,
) -> RuleStat {
    let targets: Vec<PathBuf> = targets.into_iter().collect();
    let selectable = action != CleanAction::ReportOnly && size > 0;
    let samples: Vec<FileSample> = if size == 0 {
        Vec::new()
    } else {
        let n = targets.len().max(1);
        (0..4)
            .map(|i| {
                let base = targets.first().cloned().unwrap_or_else(|| user("AppData\\Local\\Temp"));
                FileSample {
                    path: base.join(format!("item_{}.dat", i + 1)),
                    size: size / (4 + n) as u64,
                    modified: Some(1_766_000_000_000 - 86_400_000 * i as i64 * 3),
                    is_dir: false,
                    reason: match risk {
                        RiskLevel::Safe => "缓存可再生，无用户数据".into(),
                        RiskLevel::Warn => "删除有副作用，需注意".into(),
                        RiskLevel::Danger => "包含用户数据，默认不勾选".into(),
                    },
                }
            })
            .collect()
    };
    RuleStat {
        rule_id: id.into(),
        name: name.into(),
        category: category.into(),
        desc: desc.into(),
        risk,
        action,
        targets: targets.into_iter().collect(),
        size,
        file_count,
        kept_size: if id == "builtin:pip-cache" { 84_000_000 } else { 0 },
        elapsed: Duration::from_millis(120 + (size % 900) as u64 / 3),
        incomplete: false,
        selectable,
        default_checked: selectable
            && risk == RiskLevel::Safe
            && !never_auto_check
            && !needs_admin
            && blocked.is_none(),
        blocked,
        reason: reason.into(),
        samples,
        never_auto_check,
        needs_admin,
    }
}

// ---- Backend 实现 ----

pub struct MockBackend {
    data: std::sync::RwLock<DemoData>,
}

impl MockBackend {
    pub fn new() -> Self {
        Self { data: std::sync::RwLock::new(demo_report()) }
    }

    /// 用一份现成的扫描报告当数据。摆状态时让假后端认识报告里的条目，清理流程才有东西可演示；
    /// 否则它只认自己那套演示数据的编号，拿真实报告来摆“清理完成”会得到一份空结果。
    pub fn from_report(report: &model::ScanReport) -> Self {
        Self {
            data: std::sync::RwLock::new(DemoData {
                disk: report.disk_before.clone(),
                stats: report.stats.clone(),
            }),
        }
    }
}

impl Default for MockBackend {
    fn default() -> Self {
        Self::new()
    }
}

impl Backend for MockBackend {
    fn is_mock(&self) -> bool {
        true
    }

    fn is_elevated(&self) -> bool {
        false
    }

    fn system_disk(&self) -> DiskInfo {
        self.data.read().expect("演示数据锁").disk.clone()
    }

    fn start_scan(&self, _options: ScanOptions) -> ScanHandle {
        let (tx, rx) = crossbeam_channel::unbounded();
        let cancel = Arc::new(std::sync::atomic::AtomicBool::new(false));
        let cancel2 = cancel.clone();
        let stats: Vec<RuleStat> = self.data.read().expect("演示数据锁").stats.clone();
        let disk = self.data.read().expect("演示数据锁").disk.clone();
        let final_stats = stats.clone();
        std::thread::spawn(move || {
            let total = stats.len();
            for (index, mut stat) in stats.into_iter().enumerate() {
                if cancel2.load(std::sync::atomic::Ordering::Relaxed) {
                    stat.size = 0;
                    stat.file_count = 0;
                    stat.samples.clear();
                    let _ = tx.send(ScanEvent::RuleDone(Box::new(stat)));
                    break;
                }
                let _ = tx.send(ScanEvent::RuleStarted {
                    rule_id: stat.rule_id.clone(),
                    name: stat.name.clone(),
                    index,
                    total,
                });
                // 分两步推进，制造进度感；总共约 3 秒。
                let step = Duration::from_millis((2_800 / total.max(1) as u64).max(60));
                std::thread::sleep(step);
                let _ = tx.send(ScanEvent::RuleProgress {
                    rule_id: stat.rule_id.clone(),
                    files: stat.file_count / 2,
                    bytes: stat.size / 2,
                    current: stat.targets.first().cloned().unwrap_or_else(|| PathBuf::from("C:\\")),
                });
                std::thread::sleep(step);
                let _ = tx.send(ScanEvent::RuleDone(Box::new(stat)));
            }
            let report = Self::build_report(disk, final_stats, &cancel2);
            let _ = tx.send(ScanEvent::Finished(Box::new(report)));
        });
        ScanHandle { events: rx, cancel }
    }

    fn start_clean(&self, request: CleanRequest) -> CleanHandle {
        let (tx, rx) = crossbeam_channel::unbounded();
        let cancel = Arc::new(std::sync::atomic::AtomicBool::new(false));
        let cancel2 = cancel.clone();
        let stats: Vec<RuleStat> = self
            .data
            .read()
            .expect("演示数据锁")
            .stats
            .iter()
            .filter(|s| request.rule_ids.contains(&s.rule_id))
            .cloned()
            .collect();
        let disk = self.data.read().expect("演示数据锁").disk.clone();
        let mode = request.mode;
        let dry_run = request.dry_run;
        std::thread::spawn(move || {
            let total = stats.len().max(1);
            let started = std::time::Instant::now();
            let mut items = Vec::new();
            let mut freed_total = 0u64;
            for (index, stat) in stats.iter().enumerate() {
                if cancel2.load(std::sync::atomic::Ordering::Relaxed) {
                    break;
                }
                let _ = tx.send(CleanEvent::ItemStarted {
                    rule_id: stat.rule_id.clone(),
                    name: stat.name.clone(),
                    index,
                    total,
                });
                std::thread::sleep(Duration::from_millis(180));
                let (status, freed, locked, notes) = if let Some(reason) = &stat.blocked {
                    // blocked 项整条跳过。
                    (
                        ItemStatus::Skipped,
                        0,
                        0,
                        vec![reason.clone()],
                    )
                } else if stat.needs_admin {
                    // 未提权的演示环境：系统项按部分完成处理。
                    (
                        ItemStatus::Partial,
                        stat.size * 3 / 5,
                        stat.file_count / 8,
                        vec!["3 处系统目录需要管理员权限，其余已处理".into()],
                    )
                } else if stat.risk == RiskLevel::Danger {
                    (
                        ItemStatus::Failed,
                        0,
                        0,
                        vec!["文件被浏览器进程占用，删除失败".into()],
                    )
                } else {
                    let keep = stat.kept_size;
                    (
                        if dry_run { ItemStatus::DryRun } else { ItemStatus::Cleaned },
                        stat.size.saturating_sub(keep),
                        0,
                        Vec::new(),
                    )
                };
                freed_total += freed;
                let outcome = ItemOutcome {
                    rule_id: stat.rule_id.clone(),
                    name: stat.name.clone(),
                    status,
                    bytes_freed: freed,
                    files_deleted: if dry_run { 0 } else { stat.file_count.saturating_sub(locked) },
                    files_locked: locked,
                    files_kept: stat.file_count / 10,
                    failed: if status == ItemStatus::Failed { 1 } else { 0 },
                    elapsed: Duration::from_millis(180),
                    notes,
                };
                let _ = tx.send(CleanEvent::ItemDone(Box::new(outcome.clone())));
                items.push(outcome);
            }
            let cancelled = cancel2.load(std::sync::atomic::Ordering::Relaxed);
            let disk_after = DiskInfo {
                root: disk.root.clone(),
                total: disk.total,
                free: disk.free + if cancelled { 0 } else { freed_total },
            };
            let _ = tx.send(CleanEvent::Finished(Box::new(CleanReport {
                dry_run,
                mode,
                started_at: model::now_unix_ms(),
                elapsed: started.elapsed(),
                disk_before: disk,
                disk_after,
                items,
                cancelled,
            })));
        });
        CleanHandle { events: rx, cancel }
    }

    fn relaunch_elevated(&self) -> std::io::Result<()> {
        Err(std::io::Error::new(
            std::io::ErrorKind::PermissionDenied,
            "演示模式不执行提权重启",
        ))
    }
}

impl MockBackend {
    fn build_report(
        disk: DiskInfo,
        stats: Vec<RuleStat>,
        cancel: &std::sync::atomic::AtomicBool,
    ) -> model::ScanReport {
        let cancelled = cancel.load(std::sync::atomic::Ordering::Relaxed);
        let stats = if cancelled {
            stats
                .into_iter()
                .map(|mut s| {
                    s.size = 0;
                    s.file_count = 0;
                    s.samples.clear();
                    s
                })
                .collect()
        } else {
            stats
        };
        model::ScanReport {
            started_at: model::now_unix_ms() - 3_000,
            elapsed: Duration::from_millis(2_900),
            disk_before: disk,
            elevated: false,
            stats,
            cancelled,
            not_found: 3,
            incomplete: 0,
        }
    }
}

