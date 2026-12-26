//! 扫描结果模型。

use std::path::PathBuf;
use std::time::Duration;

use serde::{Deserialize, Serialize};

use crate::rules::{CleanAction, RiskLevel};

/// 一个卷的容量。
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct DiskInfo {
    /// 卷根，如 `C:\`。
    pub root: String,
    pub total: u64,
    pub free: u64,
}

impl DiskInfo {
    pub fn used(&self) -> u64 {
        self.total.saturating_sub(self.free)
    }

    /// 已用比例，0.0 到 1.0。总容量未知时为 0.0。
    pub fn used_ratio(&self) -> f32 {
        if self.total == 0 {
            0.0
        } else {
            (self.used() as f64 / self.total as f64) as f32
        }
    }
}

/// 明细里展示的一项，可以是文件，也可以是通配展开出的目录。
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct FileSample {
    pub path: PathBuf,
    pub size: u64,
    /// Unix 毫秒。读不到修改时间时为 `None`。
    pub modified: Option<i64>,
    pub is_dir: bool,
    /// 这一项为什么被判定为可清理。
    pub reason: String,
}

/// 一条规则扫描后的统计。
#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct RuleStat {
    pub rule_id: String,
    pub name: String,
    pub category: String,
    pub desc: String,
    pub risk: RiskLevel,
    /// 清理时会做什么：删目录内容、删匹配文件，还是执行外部命令。
    pub action: CleanAction,
    pub targets: Vec<PathBuf>,
    /// 当前策略下可回收的字节数，已应用保留天数等条件。
    pub size: u64,
    pub file_count: u64,
    /// 因未到保留天数等原因被保留的字节数。
    pub kept_size: u64,
    pub elapsed: Duration,
    /// 体积统计不完整：有文件因权限、占用等原因读不到。
    pub incomplete: bool,
    /// 能否被用户勾选清理。
    pub selectable: bool,
    /// 是否应该默认勾选。
    pub default_checked: bool,
    /// 为 `None` 表示可以清理；否则是人类可读的不可清理原因，如“chrome 正在运行，已跳过”。
    pub blocked: Option<String>,
    /// 给用户看的判定说明。
    pub reason: String,
    /// 体积最大的若干项，供明细面板展示。
    pub samples: Vec<FileSample>,
    pub never_auto_check: bool,
    pub needs_admin: bool,
}

impl RuleStat {
    pub fn target_label(&self) -> String {
        match self.targets.len() {
            0 => String::new(),
            1 => self.targets[0].display().to_string(),
            _ => format!("{} 等 {} 处", self.targets[0].display(), self.targets.len()),
        }
    }
}

/// 按规则分类汇总的一组。
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct CategorySummary {
    pub name: String,
    pub size: u64,
    pub file_count: u64,
    pub rule_count: u32,
    pub selectable_rules: u32,
    pub max_risk: RiskLevel,
}

/// 一次完整扫描的结果。
#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct ScanReport {
    /// 扫描开始时间，Unix 毫秒。
    pub started_at: i64,
    pub elapsed: Duration,
    pub disk_before: DiskInfo,
    /// 扫描时是否具有管理员权限。
    pub elevated: bool,
    /// 按可回收体积降序。目标不存在的规则不在其中。
    pub stats: Vec<RuleStat>,
    pub cancelled: bool,
    /// 目标不存在而直接跳过的规则数。
    pub not_found: u32,
    /// 统计不完整的规则数。
    pub incomplete: u32,
}

impl ScanReport {
    /// 可清理的总字节数，不含仅报告项。
    pub fn selectable_size(&self) -> u64 {
        self.stats
            .iter()
            .filter(|stat| stat.selectable)
            .map(|stat| stat.size)
            .sum()
    }

    /// 默认勾选项的总字节数。
    pub fn default_checked_size(&self) -> u64 {
        self.stats
            .iter()
            .filter(|stat| stat.default_checked)
            .map(|stat| stat.size)
            .sum()
    }

    pub fn selectable_count(&self) -> usize {
        self.stats.iter().filter(|stat| stat.selectable).count()
    }

    pub fn file_count(&self) -> u64 {
        self.stats.iter().map(|stat| stat.file_count).sum()
    }

    pub fn find(&self, rule_id: &str) -> Option<&RuleStat> {
        self.stats.iter().find(|stat| stat.rule_id == rule_id)
    }

    /// 按分类汇总，体积降序。
    pub fn categories(&self) -> Vec<CategorySummary> {
        let mut out: Vec<CategorySummary> = Vec::new();
        for stat in &self.stats {
            let summary = match out.iter_mut().find(|item| item.name == stat.category) {
                Some(item) => item,
                None => {
                    out.push(CategorySummary {
                        name: stat.category.clone(),
                        size: 0,
                        file_count: 0,
                        rule_count: 0,
                        selectable_rules: 0,
                        max_risk: stat.risk,
                    });
                    out.last_mut().expect("刚推入，必然存在")
                }
            };
            summary.size += stat.size;
            summary.file_count += stat.file_count;
            summary.rule_count += 1;
            if stat.selectable {
                summary.selectable_rules += 1;
            }
            if stat.risk > summary.max_risk {
                summary.max_risk = stat.risk;
            }
        }
        out.sort_by(|a, b| b.size.cmp(&a.size));
        out
    }
}
