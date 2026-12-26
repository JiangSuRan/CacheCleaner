//! 扫描与清理过程中的进度事件。引擎在工作线程里产生，界面在主线程里消费。

use std::path::PathBuf;

use crate::clean::{CleanReport, ItemOutcome};
use crate::report::{RuleStat, ScanReport};

#[derive(Debug, Clone)]
pub enum ScanEvent {
    RuleStarted {
        rule_id: String,
        name: String,
        index: usize,
        total: usize,
    },
    RuleProgress {
        rule_id: String,
        files: u64,
        bytes: u64,
        current: PathBuf,
    },
    RuleDone(Box<RuleStat>),
    /// 提示性消息，例如“12 条规则需要管理员权限，统计可能不完整”。
    Notice(String),
    Finished(Box<ScanReport>),
}

#[derive(Debug, Clone)]
pub enum CleanEvent {
    ItemStarted {
        rule_id: String,
        name: String,
        index: usize,
        total: usize,
    },
    ItemProgress {
        rule_id: String,
        files_done: u64,
        bytes_done: u64,
        current: PathBuf,
    },
    ItemDone(Box<ItemOutcome>),
    Notice(String),
    Finished(Box<CleanReport>),
}

/// 扫描总是以 `Finished` 结束，无论成功、取消还是内部出错。
impl ScanEvent {
    /// 这条事件属于哪条规则。全局事件返回 `None`。
    pub fn rule_id(&self) -> Option<&str> {
        match self {
            ScanEvent::RuleStarted { rule_id, .. } | ScanEvent::RuleProgress { rule_id, .. } => {
                Some(rule_id.as_str())
            }
            ScanEvent::RuleDone(stat) => Some(&stat.rule_id),
            ScanEvent::Notice(_) | ScanEvent::Finished(_) => None,
        }
    }
}

/// 清理总是以 `Finished` 结束。
impl CleanEvent {
    /// 这条事件属于哪条规则。全局事件返回 `None`。
    pub fn rule_id(&self) -> Option<&str> {
        match self {
            CleanEvent::ItemStarted { rule_id, .. } | CleanEvent::ItemProgress { rule_id, .. } => {
                Some(rule_id.as_str())
            }
            CleanEvent::ItemDone(outcome) => Some(&outcome.rule_id),
            CleanEvent::Notice(_) | CleanEvent::Finished(_) => None,
        }
    }
}
