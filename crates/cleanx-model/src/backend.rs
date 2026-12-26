//! 界面与引擎之间的接口。界面只认这个 trait，不依赖任何具体实现。

use std::path::PathBuf;
use std::sync::atomic::AtomicBool;
use std::sync::Arc;

use crossbeam_channel::Receiver;
use serde::{Deserialize, Serialize};

use crate::clean::CleanRequest;
use crate::events::{CleanEvent, ScanEvent};
use crate::report::DiskInfo;

/// 扫描参数，由界面根据用户设置组装。
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(default)]
pub struct ScanOptions {
    /// 临时文件保留天数：最近 N 天内修改过的临时文件不动。
    pub temp_retention_days: u32,
    /// 用户明确排除的路径，其下的一切都跳过。
    pub excluded_paths: Vec<PathBuf>,
    /// 并行度。为 0 时由引擎自行决定，上限 8。
    pub threads: usize,
}

impl Default for ScanOptions {
    fn default() -> Self {
        Self {
            temp_retention_days: 1,
            excluded_paths: Vec::new(),
            threads: 0,
        }
    }
}

/// 一次扫描的句柄：事件从 `events` 里取，置位 `cancel` 可以请求停止。
#[derive(Debug, Clone)]
pub struct ScanHandle {
    pub events: Receiver<ScanEvent>,
    pub cancel: Arc<AtomicBool>,
}

/// 一次清理的句柄，含义同 `ScanHandle`。
#[derive(Debug, Clone)]
pub struct CleanHandle {
    pub events: Receiver<CleanEvent>,
    pub cancel: Arc<AtomicBool>,
}

/// 引擎需要提供的全部能力。
///
/// 两个 `start_*` 方法都必须立即返回，实际工作在工作线程里进行，
/// 并保证最终发出且只发出一次 `Finished` 事件，成功、取消、出错都是如此。
pub trait Backend: Send + Sync + 'static {
    /// 当前进程是否以管理员身份运行。
    fn is_elevated(&self) -> bool;

    /// 系统盘容量。
    fn system_disk(&self) -> DiskInfo;

    fn start_scan(&self, options: ScanOptions) -> ScanHandle;

    fn start_clean(&self, request: CleanRequest) -> CleanHandle;

    /// 以管理员身份重新启动本程序。
    fn relaunch_elevated(&self) -> std::io::Result<()>;

    /// 是不是不接触磁盘的假后端。
    /// 截图运行只允许在假后端上演示清理流程，界面靠这个判断，而不是靠“这次运行是什么模式”。
    fn is_mock(&self) -> bool {
        false
    }
}
