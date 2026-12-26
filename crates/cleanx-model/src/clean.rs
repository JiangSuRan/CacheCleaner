//! 清理请求与结果模型。

use std::collections::BTreeMap;
use std::path::PathBuf;
use std::time::Duration;

use serde::{Deserialize, Serialize};

use crate::backend::ScanOptions;
use crate::report::DiskInfo;

/// 删除方式。
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum DeleteMode {
    /// 移到回收站，可恢复，缺省值。放不下时如实报错，不静默改成永久删除。
    #[default]
    RecycleBin,
    /// 直接删除，不可恢复。
    Permanent,
}

impl DeleteMode {
    pub fn label(self) -> &'static str {
        match self {
            DeleteMode::RecycleBin => "移到回收站",
            DeleteMode::Permanent => "永久删除",
        }
    }
}

/// 用户确认后的一次清理请求。
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct CleanRequest {
    /// 要清理的规则 id，来自 `ScanReport`。
    pub rule_ids: Vec<String>,
    pub mode: DeleteMode,
    /// 只演算不删除。
    pub dry_run: bool,
    /// 必须与产生这份报告的扫描用同一组参数，否则预览数字会对不上。
    pub options: ScanOptions,
    /// 特征识别的条目（`auto:` 开头）在扫描报告里出现过的目标，按规则 id 归集。
    ///
    /// 这些条目在清理时会重新识别一遍；只处理用户当时确实看到并勾选的目录，
    /// 扫描之后才新冒出来的目录不在名单里，不会被顺手删掉。
    /// 留空表示认这条 id 当前的全部目标，适合命令行里直接按 id 清理。
    #[serde(default)]
    pub approved_targets: BTreeMap<String, Vec<PathBuf>>,
}

/// 一条规则的清理结局。
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum ItemStatus {
    /// 全部处理完。
    Cleaned,
    /// 预览模式，未实际删除。
    DryRun,
    /// 有一部分文件因占用等原因没删掉。
    Partial,
    /// 整条被跳过，原因见 `notes`。
    Skipped,
    /// 没有删除任何文件。
    Failed,
}

impl ItemStatus {
    pub fn label(self) -> &'static str {
        match self {
            ItemStatus::Cleaned => "已清理",
            ItemStatus::DryRun => "预览",
            ItemStatus::Partial => "部分完成",
            ItemStatus::Skipped => "已跳过",
            ItemStatus::Failed => "失败",
        }
    }
}

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct ItemOutcome {
    pub rule_id: String,
    pub name: String,
    pub status: ItemStatus,
    /// 实际移除的字节数；预览模式下是预计可移除的量。
    pub bytes_freed: u64,
    pub files_deleted: u64,
    /// 因被其它进程占用而删不掉的文件数。
    pub files_locked: u64,
    /// 因未到保留天数或命中保护规则而刻意保留的文件数。
    pub files_kept: u64,
    pub failed: u32,
    pub elapsed: Duration,
    /// 失败原因分组，每组一条，条数有上限。
    pub notes: Vec<String>,
}

/// 一次完整清理的结果。
#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct CleanReport {
    pub dry_run: bool,
    pub mode: DeleteMode,
    pub started_at: i64,
    pub elapsed: Duration,
    pub disk_before: DiskInfo,
    pub disk_after: DiskInfo,
    pub items: Vec<ItemOutcome>,
    pub cancelled: bool,
}

impl CleanReport {
    pub fn bytes_freed(&self) -> u64 {
        self.items.iter().map(|item| item.bytes_freed).sum()
    }

    pub fn files_deleted(&self) -> u64 {
        self.items.iter().map(|item| item.files_deleted).sum()
    }

    pub fn files_locked(&self) -> u64 {
        self.items.iter().map(|item| item.files_locked).sum()
    }

    pub fn files_kept(&self) -> u64 {
        self.items.iter().map(|item| item.files_kept).sum()
    }

    /// 没有全部完成的条数。
    pub fn unfinished_items(&self) -> usize {
        self.items
            .iter()
            .filter(|item| {
                matches!(
                    item.status,
                    ItemStatus::Partial | ItemStatus::Skipped | ItemStatus::Failed
                )
            })
            .count()
    }

    /// 磁盘可用空间的真实变化，以卷容量为准，而不是各项之和。
    pub fn disk_free_delta(&self) -> i64 {
        self.disk_after.free as i64 - self.disk_before.free as i64
    }
}
