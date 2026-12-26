//! 运行环境快照：基址目录、提权状态、进程名快照。
//! 全部可手工构造，保证测试确定、不碰真实系统路径。

use std::collections::BTreeSet;
use std::path::PathBuf;

use cleanx_model::RuleBase;

use crate::elevation;
use crate::guard;

/// 引擎运行所需的环境快照。扫描与清理都通过它取基址与进程信息。
#[derive(Debug, Clone, Default)]
pub struct SystemCtx {
    pub local_app_data: Option<PathBuf>,
    pub app_data: Option<PathBuf>,
    pub local_low: Option<PathBuf>,
    pub user_profile: Option<PathBuf>,
    pub windows_dir: Option<PathBuf>,
    pub program_data: Option<PathBuf>,
    pub drive_root: Option<PathBuf>,
    /// 其余 Known Folder 基址（desktop 等），仅用于规则加载。
    pub known_folders: Vec<(RuleBase, PathBuf)>,
    /// 扫描开始时的进程名快照（去扩展名、转小写）。
    pub processes: BTreeSet<String>,
    /// 是否以管理员身份运行。
    pub elevated: bool,
    /// 全局保护根：reportOnly 规则目标 + agent neverTouch。由规则加载器填充。
    pub protected_roots: Vec<PathBuf>,
}

impl SystemCtx {
    /// 取一个基址。
    pub fn base(&self, base: RuleBase) -> Option<&PathBuf> {
        match base {
            RuleBase::LocalAppData => self.local_app_data.as_ref(),
            RuleBase::AppData => self.app_data.as_ref(),
            RuleBase::LocalLow => self.local_low.as_ref(),
            RuleBase::UserProfile => self.user_profile.as_ref(),
            RuleBase::Windows => self.windows_dir.as_ref(),
            RuleBase::ProgramData => self.program_data.as_ref(),
            RuleBase::DriveRoot => self.drive_root.as_ref(),
            other => self
                .known_folders
                .iter()
                .find(|(b, _)| *b == other)
                .map(|(_, p)| p),
        }
    }

    /// 设置一个基址（测试注入用）。
    pub fn set_base(&mut self, base: RuleBase, path: PathBuf) {
        match base {
            RuleBase::LocalAppData => self.local_app_data = Some(path),
            RuleBase::AppData => self.app_data = Some(path),
            RuleBase::LocalLow => self.local_low = Some(path),
            RuleBase::UserProfile => self.user_profile = Some(path),
            RuleBase::Windows => self.windows_dir = Some(path),
            RuleBase::ProgramData => self.program_data = Some(path),
            RuleBase::DriveRoot => self.drive_root = Some(path),
            other => {
                if let Some(slot) = self.known_folders.iter_mut().find(|(b, _)| *b == other) {
                    slot.1 = path;
                } else {
                    self.known_folders.push((other, path));
                }
            }
        }
    }

    /// 测试用假环境：root 下布置 user、windows、programData、盘根替身。
    /// 只用于单元/集成测试，绝不指向真实系统目录。
    pub fn fake(root: &std::path::Path) -> Self {
        let mut ctx = Self::default();
        ctx.set_base(RuleBase::UserProfile, root.join(r"Users\alice"));
        ctx.set_base(
            RuleBase::LocalAppData,
            root.join(r"Users\alice\AppData\Local"),
        );
        ctx.set_base(
            RuleBase::AppData,
            root.join(r"Users\alice\AppData\Roaming"),
        );
        ctx.set_base(RuleBase::LocalLow, root.join(r"Users\alice\AppData\LocalLow"));
        ctx.set_base(RuleBase::Windows, root.join("Windows"));
        ctx.set_base(RuleBase::ProgramData, root.join("ProgramData"));
        ctx.set_base(RuleBase::DriveRoot, root.to_path_buf());
        for (base, relative) in [
            (RuleBase::Desktop, r"Users\alice\Desktop"),
            (RuleBase::Documents, r"Users\alice\Documents"),
            (RuleBase::Downloads, r"Users\alice\Downloads"),
            (RuleBase::Pictures, r"Users\alice\Pictures"),
            (RuleBase::Music, r"Users\alice\Music"),
            (RuleBase::Videos, r"Users\alice\Videos"),
        ] {
            ctx.set_base(base, root.join(relative));
        }
        ctx
    }

    /// 从真实环境采集。
    pub fn real() -> Self {
        let mut ctx = Self::default();
        for base in [
            RuleBase::LocalAppData,
            RuleBase::AppData,
            RuleBase::LocalLow,
            RuleBase::UserProfile,
            RuleBase::Windows,
            RuleBase::ProgramData,
            RuleBase::DriveRoot,
            RuleBase::Desktop,
            RuleBase::Documents,
            RuleBase::Downloads,
            RuleBase::Pictures,
            RuleBase::Music,
            RuleBase::Videos,
        ] {
            if let Some(path) = crate::paths::resolve_base(base) {
                ctx.set_base(base, path);
            }
        }
        ctx.elevated = elevation::is_elevated();
        ctx.processes = guard::snapshot_process_names();
        ctx
    }
}
