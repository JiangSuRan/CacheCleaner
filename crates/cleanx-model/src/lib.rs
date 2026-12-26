//! CleanX 公共契约：规则、扫描报告、清理请求与结果、后端接口、设置。
//!
//! 本 crate 是界面（`cleanx`）与引擎（`cleanx-core`）之间唯一的共享依赖。
//! 这里只放类型、常量和少量纯函数，不做任何扫描或删除。

pub mod backend;
pub mod clean;
pub mod events;
pub mod format;
pub mod report;
pub mod rules;
pub mod settings;

pub use backend::{Backend, CleanHandle, ScanHandle, ScanOptions};
pub use clean::{CleanReport, CleanRequest, DeleteMode, ItemOutcome, ItemStatus};
pub use events::{CleanEvent, ScanEvent};
pub use format::{format_count, format_datetime, format_elapsed, format_ratio, format_size, now_unix_ms};
pub use report::{CategorySummary, DiskInfo, FileSample, RuleStat, ScanReport};
pub use rules::{
    AgentCatalog, AgentEntry, CleanAction, CleaningRule, RiskLevel, Rule, RuleBase, RuleKind,
    RuleSource,
};
pub use settings::Settings;
