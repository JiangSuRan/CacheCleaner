//! 用户设置，持久化在 `%LOCALAPPDATA%\CleanX\settings.json`。

use std::collections::BTreeMap;
use std::path::PathBuf;

use serde::{Deserialize, Serialize};

use crate::clean::DeleteMode;

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(default, rename_all = "camelCase")]
pub struct Settings {
    /// 预览模式：清理时只演算，不实际删除。
    pub preview_mode: bool,
    /// 临时文件保留天数：最近 N 天内修改过的临时文件不动。
    pub temp_retention_days: u32,
    /// 缺省删除方式。
    pub delete_mode: DeleteMode,
    /// 用户明确排除、绝不清理的路径。
    pub excluded_paths: Vec<PathBuf>,
    /// 关闭过渡动画。
    pub reduce_motion: bool,
    /// 清理前弹确认框。
    pub confirm_before_clean: bool,
    /// 列表里显示“仅报告”项。
    pub show_report_only: bool,
    /// 扫描并行度，0 表示自动，最大 8。
    pub scan_threads: usize,
    /// 记住用户对某条规则的手动勾选或取消，下次扫描后沿用。键是规则 id。
    pub selection_memory: BTreeMap<String, bool>,
}

impl Default for Settings {
    fn default() -> Self {
        Self {
            preview_mode: false,
            temp_retention_days: 1,
            delete_mode: DeleteMode::RecycleBin,
            excluded_paths: Vec::new(),
            reduce_motion: false,
            confirm_before_clean: true,
            show_report_only: true,
            scan_threads: 0,
            selection_memory: BTreeMap::new(),
        }
    }
}

/// 缺省并行度：CPU 逻辑核数，限制在 2 到 8 之间。
pub fn default_threads() -> usize {
    std::thread::available_parallelism()
        .map(|n| n.get())
        .unwrap_or(4)
        .clamp(2, 8)
}

impl Settings {
    /// 设置与日志所在的目录。
    pub fn dir() -> PathBuf {
        dirs::data_local_dir()
            .unwrap_or_else(std::env::temp_dir)
            .join("CleanX")
    }

    pub fn path() -> PathBuf {
        Self::dir().join("settings.json")
    }

    /// 读不到或解析失败时返回缺省值，不让设置问题挡住启动。
    pub fn load() -> Settings {
        std::fs::read(Self::path())
            .ok()
            .and_then(|bytes| serde_json::from_slice(&bytes).ok())
            .unwrap_or_default()
    }

    pub fn save(&self) -> std::io::Result<()> {
        let path = Self::path();
        if let Some(parent) = path.parent() {
            std::fs::create_dir_all(parent)?;
        }
        let mut json = serde_json::to_string_pretty(self)?;
        json.push('\n');
        std::fs::write(path, json)
    }

    /// 实际生效的扫描并行度。
    pub fn threads(&self) -> usize {
        if self.scan_threads == 0 {
            default_threads()
        } else {
            self.scan_threads.clamp(1, 8)
        }
    }
}
