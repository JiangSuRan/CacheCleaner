//! 状态机与界面骨架：空闲 → 扫描中 → 结果 →（确认）→ 清理中 → 完成。
//!
//! 这里只管状态和数据流；各个区域的画法在同目录的其它文件里。
//! 界面只通过 `Backend` trait 和引擎打交道，换一个假后端就能脱机演示。

mod bottom;
mod detail;
mod dialogs;
mod list;
mod overview;
mod settings;

use std::collections::{BTreeMap, BTreeSet};
use std::path::{Path, PathBuf};
use std::sync::atomic::Ordering;
use std::sync::Arc;
use std::time::{Duration, Instant};

use egui::{Align2, Id, Order, ViewportCommand};
use cleanx_model as model;
use cleanx_model::{
    Backend, CleanAction, CleanEvent, CleanRequest, DeleteMode, ItemOutcome, RiskLevel, RuleStat,
    ScanEvent, ScanOptions,
};

use crate::mock_backend;
use crate::theme::{self, Theme};

/// 自动发现的条目归在这个分类下，列表里要单独说明一句。
pub const DISCOVERED_CATEGORY: &str = cleanx_core::discover::CATEGORY;
/// 窗口窄于这个宽度就收起右栏，详情改用抽屉。
pub const NARROW_WIDTH: f32 = 1080.0;
/// 提示条停留的时间（秒）。
const TOAST_SECS: f32 = 4.0;

/// 运行配置，来自命令行。
#[derive(Debug, Clone, Default)]
pub struct RunConfig {
    pub screenshot: Option<PathBuf>,
    pub state: Option<String>,
    pub report: Option<PathBuf>,
    /// 摆状态时选中的条目 id。
    pub select: Option<String>,
    pub demo: bool,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum UiState {
    Idle,
    Scanning,
    Results,
    Cleaning,
    Done,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Filter {
    All,
    Safe,
    Warn,
    Danger,
    ReportOnly,
}

impl Filter {
    /// 这个筛选下要不要显示 `stat`。
    pub fn matches(self, stat: &RuleStat) -> bool {
        match self {
            Filter::All => true,
            Filter::Safe => stat.risk == RiskLevel::Safe,
            Filter::Warn => stat.risk == RiskLevel::Warn,
            Filter::Danger => stat.risk == RiskLevel::Danger,
            Filter::ReportOnly => stat.action == CleanAction::ReportOnly,
        }
    }
}

pub struct App {
    backend: Arc<dyn Backend>,
    /// 启动时取一次的系统盘容量，空闲态的仪表用。
    system_disk: model::DiskInfo,
    /// 启动时取一次的提权状态。
    elevated: bool,
    settings: model::Settings,
    /// 上一次写盘时的设置内容，用来判断有没有改动。
    saved_settings: String,
    scan_options: ScanOptions,
    state: UiState,
    report: Option<Arc<model::ScanReport>>,
    /// 扫描过程中已经完成的条目。
    scanning: Arc<Vec<RuleStat>>,
    scan_total: usize,
    scan_current: PathBuf,
    scan_started: Instant,
    /// 清理之后手里的报告数字就过时了，列表上要说明。
    report_stale: bool,
    selected: BTreeMap<String, bool>,
    /// 收起的分类。扫描中是空的（全部展开），扫完只留体积最大的三类展开；搜索时一律展开。
    collapsed: BTreeSet<String>,
    detail_rule: Option<String>,
    filter: Filter,
    search: String,
    sort_by_size: bool,
    show_settings: bool,
    scan_handle: Option<model::ScanHandle>,
    clean_handle: Option<model::CleanHandle>,
    /// 开始清理时勾选项的总量，进度条按字节算。
    clean_total_bytes: u64,
    /// 清理期间各条目已经释放的字节数。
    clean_item_bytes: BTreeMap<String, u64>,
    /// 清理期间正在处理的条目。
    clean_current: Option<String>,
    /// 已经处理完的条目及其结局。留着它，回到列表时能标出哪些已经清掉。
    clean_done: BTreeMap<String, ItemOutcome>,
    clean_report: Option<Arc<model::CleanReport>>,
    clean_started_at: Option<Instant>,
    show_confirm: bool,
    confirm_mode: DeleteMode,
    show_done: bool,
    toast: Option<(String, Instant)>,
    demo: bool,
    /// 这次运行是为了摆状态或截图启动的：不写设置，提示条和悬停效果也不出现。
    posed: bool,
    boot: Instant,
    shot_path: Option<PathBuf>,
    shot_sent: bool,
    frames: u32,
    titled: bool,
    exclude_input: String,
}

impl App {
    pub fn new(cc: &eframe::CreationContext<'_>, cfg: RunConfig) -> Self {
        // 必须固定成深色。egui 默认跟随系统主题，系统是浅色时，没显式指定颜色的控件会露出内置浅色主题的原形。
        cc.egui_ctx.set_theme(egui::ThemePreference::Dark);
        theme::install(&cc.egui_ctx);
        crate::fonts::install(&cc.egui_ctx);
        let report = cfg.report.as_deref().and_then(load_report);
        // 摆状态的运行（截图，或用 --state 指定了要展示的状态）一律用内存里的假后端。
        // 曾经有一次截图运行为了摆“清理完成”的姿势接上了真实引擎，真的开始往回收站里删文件。
        // 这类运行只是给人看画面的，没有任何理由接触磁盘。
        let posed = cfg.screenshot.is_some() || cfg.state.is_some();
        let backend: Arc<dyn Backend> = if posed || cfg.demo {
            // 摆状态时让假后端认识报告里的条目，清理流程才有东西可演示。
            match &report {
                Some(report) => Arc::new(mock_backend::MockBackend::from_report(report)),
                None => Arc::new(mock_backend::MockBackend::new()),
            }
        } else {
            Arc::new(cleanx_core::CoreBackend)
        };
        // 演示、摆状态与截图运行不读也不写用户设置。
        let settings = if posed || cfg.demo {
            model::Settings::default()
        } else {
            model::Settings::load()
        };
        let mut app = Self {
            backend,
            system_disk: model::DiskInfo { root: String::new(), total: 0, free: 0 },
            elevated: false,
            saved_settings: String::new(),
            settings,
            scan_options: ScanOptions::default(),
            state: UiState::Idle,
            report: None,
            scanning: Arc::new(Vec::new()),
            scan_total: 0,
            scan_current: PathBuf::new(),
            scan_started: Instant::now(),
            report_stale: false,
            selected: BTreeMap::new(),
            collapsed: BTreeSet::new(),
            detail_rule: None,
            filter: Filter::All,
            search: String::new(),
            sort_by_size: true,
            show_settings: false,
            scan_handle: None,
            clean_handle: None,
            clean_total_bytes: 0,
            clean_item_bytes: BTreeMap::new(),
            clean_current: None,
            clean_done: BTreeMap::new(),
            clean_report: None,
            clean_started_at: None,
            show_confirm: false,
            confirm_mode: DeleteMode::RecycleBin,
            show_done: false,
            toast: None,
            demo: cfg.demo,
            posed,
            boot: Instant::now(),
            shot_path: cfg.screenshot.clone(),
            shot_sent: false,
            frames: 0,
            titled: false,
            exclude_input: String::new(),
        };
        app.system_disk = app.backend.system_disk();
        app.elevated = app.backend.is_elevated();
        app.saved_settings = app.settings_json();
        app.confirm_mode = app.settings.delete_mode;
        app.apply_initial_state(cfg, report);
        app
    }

    fn apply_initial_state(&mut self, cfg: RunConfig, report: Option<model::ScanReport>) {
        match cfg.state.as_deref() {
            // 只给了 --report：直接展示这份报告。
            None if report.is_some() => {
                self.finish_scan_into(Arc::new(report.unwrap()));
                self.select_initial(&cfg);
            }
            None | Some("idle" | "") => {}
            Some("scanning") => self.begin_scan(),
            Some("settings") => {
                self.finish_scan_into(Arc::new(report.unwrap_or_else(demo_scan_report)));
                self.show_settings = true;
            }
            Some(target @ ("results" | "confirm" | "cleaning" | "done")) => {
                self.finish_scan_into(Arc::new(report.unwrap_or_else(demo_scan_report)));
                self.select_initial(&cfg);
                match target {
                    "confirm" => self.show_confirm = true,
                    "cleaning" | "done" => {
                        let ids = self.selected_ids();
                        self.begin_clean(ids);
                        if target == "done" {
                            // 排空事件直接进入完成态，供截图。
                            while let Some(handle) = &self.clean_handle {
                                match handle.events.recv_timeout(Duration::from_millis(500)) {
                                    Ok(event) => self.on_clean_event(event),
                                    Err(_) => break,
                                }
                            }
                        }
                    }
                    _ => {}
                }
            }
            Some(other) => log::warn!("未知状态 {other}，使用空闲态"),
        }
    }

    /// 摆状态时用 `--select` 指定选中的条目。id 不在报告里就只记一条日志。
    fn select_initial(&mut self, cfg: &RunConfig) {
        let Some(id) = cfg.select.as_deref() else { return };
        if self.report.as_ref().is_some_and(|report| report.find(id).is_some()) {
            self.detail_rule = Some(id.to_string());
        } else {
            log::warn!("--select 指定的条目不在报告里：{id}");
        }
    }

    // ---------- 设置 ----------

    fn settings_json(&self) -> String {
        serde_json::to_string(&self.settings).unwrap_or_default()
    }

    /// 设置有改动的地方调一下。只有内容真的变了才写盘。
    pub(crate) fn settings_changed(&mut self) {
        let json = self.settings_json();
        if json == self.saved_settings {
            return;
        }
        self.saved_settings = json;
        self.persist_settings();
    }

    /// 立即写盘。演示与摆状态的运行不写。
    fn persist_settings(&self) {
        if self.posed || self.demo {
            return;
        }
        if let Err(error) = self.settings.save() {
            log::warn!("设置保存失败：{error}");
        }
    }

    // ---------- 扫描 ----------

    pub(crate) fn begin_scan(&mut self) {
        self.scan_options = ScanOptions {
            temp_retention_days: self.settings.temp_retention_days,
            excluded_paths: self.settings.excluded_paths.clone(),
            threads: self.settings.scan_threads,
        };
        self.state = UiState::Scanning;
        self.show_settings = false;
        self.show_confirm = false;
        self.show_done = false;
        self.scanning = Arc::new(Vec::new());
        self.scan_total = 0;
        self.scan_current.clear();
        self.scan_started = Instant::now();
        self.report = None;
        self.report_stale = false;
        self.detail_rule = None;
        // 扫描中所有分类都展开，看着条目一条条进来。
        self.collapsed.clear();
        self.clean_report = None;
        self.clean_done.clear();
        let handle = self.backend.start_scan(self.scan_options.clone());
        self.scan_handle = Some(handle);
    }

    fn finish_scan_into(&mut self, report: Arc<model::ScanReport>) {
        self.state = UiState::Results;
        self.scan_handle = None;
        self.selected.clear();
        // 先按风险给默认值，再用上次扫描时用户留下的选择覆盖它。
        for stat in &report.stats {
            let mut value = stat.default_checked;
            if let Some(&remembered) = self.settings.selection_memory.get(&stat.rule_id) {
                if stat.selectable && stat.blocked.is_none() {
                    value = remembered;
                }
            }
            self.selected.insert(stat.rule_id.clone(), value);
        }
        self.collapsed = default_collapsed(&report);
        self.report = Some(report);
    }

    /// 搜索时一律展开，平时看它有没有被收起。
    fn group_expanded(&self, category: &str) -> bool {
        !self.search.trim().is_empty() || !self.collapsed.contains(category)
    }

    fn toggle_group(&mut self, category: &str) {
        if !self.collapsed.insert(category.to_string()) {
            self.collapsed.remove(category);
        }
    }

    fn poll_scan(&mut self) {
        let Some(handle) = self.scan_handle.clone() else { return };
        loop {
            match handle.events.try_recv() {
                Ok(ScanEvent::RuleStarted { total, .. }) => self.scan_total = total,
                Ok(ScanEvent::RuleProgress { current, .. }) => self.scan_current = current,
                Ok(ScanEvent::RuleDone(stat)) => Arc::make_mut(&mut self.scanning).push(*stat),
                Ok(ScanEvent::Notice(message)) => self.set_toast(message),
                Ok(ScanEvent::Finished(report)) => {
                    let cancelled = report.cancelled;
                    self.finish_scan_into(Arc::from(*report));
                    if cancelled {
                        self.set_toast("扫描已取消，列表不完整");
                    }
                    return;
                }
                Err(crossbeam_channel::TryRecvError::Empty) => return,
                Err(crossbeam_channel::TryRecvError::Disconnected) => {
                    self.scan_handle = None;
                    return;
                }
            }
        }
    }

    // ---------- 勾选 ----------

    pub(crate) fn is_checked(&self, stat: &RuleStat) -> bool {
        stat.selectable
            && stat.blocked.is_none()
            && self.selected.get(&stat.rule_id).copied().unwrap_or(false)
    }

    fn can_clean(&self, id: &str) -> bool {
        self.report
            .as_ref()
            .and_then(|report| report.find(id))
            .is_some_and(|stat| stat.selectable && stat.blocked.is_none())
    }

    pub(crate) fn set_checked(&mut self, id: &str, on: bool) {
        self.selected.insert(id.to_string(), on);
        self.settings.selection_memory.insert(id.to_string(), on);
        self.settings_changed();
    }

    pub(crate) fn set_group_checked(&mut self, stats: &[&RuleStat], on: bool) {
        for stat in stats {
            if stat.selectable && stat.blocked.is_none() {
                self.set_checked(&stat.rule_id, on);
            }
        }
    }

    /// 勾选了、而且现在能清理的条目 id。
    pub(crate) fn selected_ids(&self) -> Vec<String> {
        self.selected
            .iter()
            .filter(|(id, on)| **on && self.can_clean(id))
            .map(|(id, _)| id.clone())
            .collect()
    }

    pub(crate) fn selected_size(&self) -> u64 {
        self.report
            .as_ref()
            .map(|report| report.stats.iter().filter(|stat| self.is_checked(stat)).map(|stat| stat.size).sum())
            .unwrap_or(0)
    }

    pub(crate) fn selected_count(&self) -> usize {
        self.report
            .as_ref()
            .map(|report| report.stats.iter().filter(|stat| self.is_checked(stat)).count())
            .unwrap_or(0)
    }

    /// 当前筛选和搜索下该显示的条目。
    pub(crate) fn visible<'a>(&self, stats: &'a [RuleStat]) -> Vec<&'a RuleStat> {
        let query = self.search.trim().to_lowercase();
        let mut visible: Vec<&RuleStat> = stats
            .iter()
            .filter(|stat| {
                (self.settings.show_report_only || stat.action != CleanAction::ReportOnly)
                    && self.filter.matches(stat)
                    && (query.is_empty()
                        || stat.name.to_lowercase().contains(&query)
                        || stat
                            .targets
                            .iter()
                            .any(|target| target.to_string_lossy().to_lowercase().contains(&query)))
            })
            .collect();
        if !self.sort_by_size {
            visible.sort_by(|a, b| a.name.cmp(&b.name));
        }
        visible
    }

    // ---------- 清理 ----------

    fn begin_clean(&mut self, ids: Vec<String>) {
        // 第二道锁：摆状态的运行只允许在假后端上演示清理流程，接真实引擎时无论怎样都不清理。
        // 判断的是“后端会不会碰磁盘”，不是“这次运行是什么模式”，所以改坏了上面的后端选择也拦得住。
        if self.posed && !self.backend.is_mock() {
            log::error!("摆状态的运行接了真实引擎，不执行清理，已拒绝");
            self.set_toast("截图运行不会执行清理");
            return;
        }
        // 特征识别的条目只清理用户在报告里看到的那些目录：把它们当时的目标随请求带上。
        let approved_targets = self
            .report
            .as_ref()
            .map(|report| {
                report
                    .stats
                    .iter()
                    .filter(|stat| ids.contains(&stat.rule_id) && stat.rule_id.starts_with("auto:"))
                    .map(|stat| (stat.rule_id.clone(), stat.targets.clone()))
                    .collect()
            })
            .unwrap_or_default();
        self.clean_total_bytes = self
            .report
            .as_ref()
            .map(|report| ids.iter().filter_map(|id| report.find(id)).map(|stat| stat.size).sum())
            .unwrap_or(0);
        let request = CleanRequest {
            rule_ids: ids,
            mode: self.confirm_mode,
            dry_run: self.settings.preview_mode,
            // 必须与产生报告的这次扫描参数一致，否则演算数字对不上。
            options: self.scan_options.clone(),
            approved_targets,
        };
        self.state = UiState::Cleaning;
        self.clean_item_bytes.clear();
        self.clean_done.clear();
        self.clean_current = None;
        self.clean_report = None;
        self.clean_started_at = Some(Instant::now());
        self.show_confirm = false;
        self.clean_handle = Some(self.backend.start_clean(request));
    }

    fn poll_clean(&mut self) {
        let Some(handle) = self.clean_handle.clone() else { return };
        loop {
            match handle.events.try_recv() {
                Ok(event) => {
                    self.on_clean_event(event);
                    if self.clean_handle.is_none() {
                        return;
                    }
                }
                Err(crossbeam_channel::TryRecvError::Empty) => return,
                Err(crossbeam_channel::TryRecvError::Disconnected) => {
                    self.clean_handle = None;
                    return;
                }
            }
        }
    }

    fn on_clean_event(&mut self, event: CleanEvent) {
        match event {
            CleanEvent::ItemStarted { rule_id, .. } => self.clean_current = Some(rule_id),
            CleanEvent::ItemProgress { rule_id, bytes_done, .. } => {
                self.clean_item_bytes.insert(rule_id, bytes_done);
            }
            CleanEvent::ItemDone(outcome) => {
                let outcome = *outcome;
                self.clean_item_bytes.remove(&outcome.rule_id);
                self.clean_done.insert(outcome.rule_id.clone(), outcome);
            }
            CleanEvent::Notice(message) => self.set_toast(message),
            CleanEvent::Finished(report) => {
                self.clean_handle = None;
                self.clean_current = None;
                self.clean_item_bytes.clear();
                let report = Arc::from(*report);
                if report.cancelled {
                    self.state = UiState::Results;
                    self.set_toast("清理已取消");
                } else {
                    // 真的删了东西，手里的扫描报告就过时了。
                    let deleted = !report.dry_run && report.items.iter().any(|item| item.bytes_freed > 0);
                    self.report_stale |= deleted;
                    self.state = UiState::Done;
                    self.show_done = true;
                }
                self.clean_report = Some(report);
            }
        }
    }

    /// 清理进度，按字节算。
    pub(crate) fn clean_fraction(&self) -> f32 {
        if self.clean_total_bytes == 0 {
            return 0.0;
        }
        let done = self
            .clean_item_bytes
            .values()
            .copied()
            .chain(self.clean_done.values().map(|item| item.bytes_freed))
            .sum::<u64>();
        (done as f32 / self.clean_total_bytes as f32).min(1.0)
    }

    pub(crate) fn request_clean(&mut self) {
        let ids = self.selected_ids();
        if ids.is_empty() {
            self.set_toast("还没有勾选任何可清理的项");
            return;
        }
        if self.settings.confirm_before_clean {
            self.confirm_mode = self.settings.delete_mode;
            self.show_confirm = true;
        } else {
            self.begin_clean(ids);
        }
    }

    /// 取消正在跑的扫描或清理。
    pub(crate) fn cancel_running(&self) {
        if let Some(handle) = &self.scan_handle {
            handle.cancel.store(true, Ordering::Relaxed);
        }
        if let Some(handle) = &self.clean_handle {
            handle.cancel.store(true, Ordering::Relaxed);
        }
    }

    /// 以管理员身份重新启动自己。成功之后当前进程直接退出。
    pub(crate) fn backend_relaunch(&self) -> std::io::Result<()> {
        self.backend.relaunch_elevated().inspect(|_| std::process::exit(0))
    }

    /// 关掉完成对话框，回到列表。
    pub(crate) fn close_done(&mut self) {
        self.show_done = false;
        if self.state == UiState::Done {
            self.state = UiState::Results;
        }
    }

    // ---------- 杂项 ----------

    pub(crate) fn set_toast(&mut self, message: impl Into<String>) {
        self.toast = Some((message.into(), Instant::now()));
    }

    pub(crate) fn report(&self) -> Option<&Arc<model::ScanReport>> {
        self.report.as_ref()
    }

    /// 详情栏当前显示的条目。
    pub(crate) fn detail_stat(&self) -> Option<RuleStat> {
        let id = self.detail_rule.as_deref()?;
        self.report
            .as_ref()
            .and_then(|report| report.find(id).cloned())
            .or_else(|| self.scanning.iter().find(|stat| stat.rule_id == id).cloned())
    }

    pub(crate) fn is_demo(&self) -> bool {
        self.demo
    }

    /// 是否以管理员身份运行。扫描过就以扫描报告为准。
    pub(crate) fn is_elevated(&self) -> bool {
        self.report
            .as_ref()
            .map(|report| report.elevated)
            .unwrap_or(self.elevated)
    }

    /// 在资源管理器里打开 `path`：目录就打开它本身，文件就定位到它。
    pub(crate) fn open_in_explorer(&mut self, path: &Path) {
        if !path.exists() {
            self.set_toast("这个位置已经不存在了");
            return;
        }
        #[cfg(windows)]
        {
            use std::os::windows::process::CommandExt;
            let mut command = std::process::Command::new("explorer.exe");
            command.creation_flags(0x0800_0000);
            if path.is_dir() {
                command.arg(path);
            } else {
                command.raw_arg(format!("/select,\"{}\"", path.display()));
            }
            if command.spawn().is_err() {
                self.set_toast("打不开资源管理器");
            }
        }
        #[cfg(not(windows))]
        {
            let _ = path;
            self.set_toast("这个系统上暂不支持打开所在位置");
        }
    }

    fn handle_keys(&mut self, ctx: &egui::Context) {
        if !ctx.input(|input| input.key_pressed(egui::Key::Escape)) {
            return;
        }
        if self.show_confirm {
            self.show_confirm = false;
        } else if self.show_done {
            self.close_done();
        } else if self.show_settings {
            self.show_settings = false;
        } else if self.detail_rule.is_some() {
            self.detail_rule = None;
        } else if !self.search.is_empty() {
            self.search.clear();
        }
    }

    fn dismiss_toast(&mut self) {
        if self.toast.as_ref().is_some_and(|(_, shown_at)| shown_at.elapsed().as_secs_f32() > TOAST_SECS) {
            self.toast = None;
        }
    }

    // ---------- 截图 ----------

    fn handle_screenshot_events(&mut self, ctx: &egui::Context) {
        if self.shot_path.is_none() {
            return;
        }
        let events: Vec<egui::Event> = ctx.input(|input| input.events.iter().cloned().collect());
        for event in events {
            if let egui::Event::Screenshot { image, .. } = event {
                if let Some(path) = &self.shot_path {
                    match crate::screenshot::save_png(&image, path) {
                        Ok(()) => log::info!("截图已保存 {}", path.display()),
                        Err(error) => log::error!("截图保存失败：{error}"),
                    }
                }
                std::process::exit(0);
            }
        }
    }

    fn screenshot_ready(&self) -> bool {
        match self.state {
            UiState::Scanning => {
                self.boot.elapsed() > Duration::from_millis(1_500) && self.scan_handle.is_some()
            }
            UiState::Cleaning => {
                self.clean_started_at.is_some_and(|started| started.elapsed() > Duration::from_millis(900))
            }
            UiState::Done => self.clean_report.is_some() && self.show_done,
            _ => self.frames > 40,
        }
    }
}

/// 扫描完成后的默认形态：体积最大的三个分类展开，其余（含只读报告）收起。
fn default_collapsed(report: &model::ScanReport) -> BTreeSet<String> {
    let mut all = BTreeSet::new();
    let mut totals: Vec<(String, u64)> = Vec::new();
    for stat in &report.stats {
        all.insert(stat.category.clone());
        if stat.action == CleanAction::ReportOnly || stat.size == 0 {
            continue;
        }
        match totals.iter_mut().find(|(category, _)| *category == stat.category) {
            Some((_, size)) => *size += stat.size,
            None => totals.push((stat.category.clone(), stat.size)),
        }
    }
    totals.sort_by(|a, b| b.1.cmp(&a.1).then_with(|| a.0.cmp(&b.0)));
    for (category, _) in totals.into_iter().take(3) {
        all.remove(&category);
    }
    all
}

/// 读入 `--report` 指定的扫描报告。读不了就返回 `None`，由调用方决定退回什么。
fn load_report(path: &Path) -> Option<model::ScanReport> {
    let bytes = std::fs::read(path).inspect_err(|error| log::error!("读取 --report 失败：{error}")).ok()?;
    match serde_json::from_slice::<model::ScanReport>(&bytes) {
        Ok(report) => Some(report),
        Err(error) => {
            log::error!("解析 --report 失败：{error}");
            None
        }
    }
}

fn demo_scan_report() -> model::ScanReport {
    let data = mock_backend::demo_report();
    model::ScanReport {
        started_at: model::now_unix_ms() - 3_000,
        elapsed: Duration::from_millis(2_900),
        disk_before: data.disk,
        elevated: false,
        stats: data.stats,
        cancelled: false,
        not_found: 3,
        incomplete: 0,
    }
}

impl eframe::App for App {
    fn update(&mut self, ctx: &egui::Context, _frame: &mut eframe::Frame) {
        self.poll_scan();
        self.poll_clean();
        self.handle_screenshot_events(ctx);
        self.handle_keys(ctx);
        self.dismiss_toast();
        theme::set_reduce_motion(self.settings.reduce_motion);

        if !self.titled {
            self.titled = true;
            let title = if self.elevated { "CleanX（管理员）" } else { "CleanX" };
            ctx.send_viewport_cmd(ViewportCommand::Title(title.to_string()));
            crate::darken_title_bar(title);
        }

        let narrow = ctx.screen_rect().width() < NARROW_WIDTH;
        // egui 要求中央区最后添加：先加的区会占满当时的剩余空间，后加的侧栏只能盖在它上面。
        // 空闲首页是居中排版的，旁边挂一栏空的详情没有意义。
        let idle = self.state == UiState::Idle && self.report.is_none();
        self.frame_bottom(ctx);
        self.frame_overview(ctx, narrow);
        if !idle {
            self.frame_detail(ctx, narrow);
        }
        self.frame_central(ctx, narrow);
        self.frame_dialogs(ctx);
        self.frame_toast(ctx);

        // 截图：等界面稳定若干帧后请求，等 Event::Screenshot 回来再退出。
        if self.shot_path.is_some() {
            self.frames += 1;
            if !self.shot_sent && self.frames > 40 && self.screenshot_ready() {
                log::info!("请求截图（第 {} 帧）", self.frames);
                ctx.send_viewport_cmd(ViewportCommand::Screenshot);
                self.shot_sent = true;
            }
            ctx.request_repaint_after(Duration::from_millis(50));
        } else if self.scan_handle.is_some() || self.clean_handle.is_some() {
            ctx.request_repaint_after(Duration::from_millis(100));
        }
    }
}

/// 右下角浮出的提示条，最后 0.3 秒淡出。
impl App {
    fn frame_toast(&mut self, ctx: &egui::Context) {
        // 摆状态时启动过程产生的提示（比如演示清理取消）不该出现在画面里。
        if self.posed {
            return;
        }
        let Some((message, shown_at)) = self.toast.clone() else {
            return;
        };
        let age = shown_at.elapsed().as_secs_f32();
        if age > TOAST_SECS {
            return;
        }
        let fade_out = (age - (TOAST_SECS - 0.3)).clamp(0.0, 0.3) / 0.3;
        let screen = ctx.screen_rect();
        egui::Area::new(Id::new("toast"))
            .order(Order::Foreground)
            .fixed_pos(egui::pos2(screen.center().x, screen.bottom() - Theme::BOTTOM_BAR_H - 12.0))
            .pivot(Align2::CENTER_BOTTOM)
            .interactable(false)
            .show(ctx, |ui| {
                ui.set_opacity(1.0 - fade_out);
                egui::Frame::none()
                    .fill(Theme::DIALOG)
                    .stroke(theme::stroke(1.0, Theme::STROKE_STRONG))
                    .rounding(egui::Rounding::same(10.0))
                    .inner_margin(egui::Margin::symmetric(14.0, 8.0))
                    .show(ui, |ui| {
                        ui.label(
                            egui::RichText::new(&message)
                                .size(Theme::FONT_BODY)
                                .color(Theme::TEXT),
                        );
                    });
            });
    }
}
