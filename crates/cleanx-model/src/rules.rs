//! 规则数据模型。字段命名与旧版 CacheCleaner 的 `rules.default.json`、`agents.catalog.json`
//! 兼容，旧规则数据可以原样读入。

use std::path::PathBuf;
use std::time::Duration;

use serde::{Deserialize, Serialize};

/// 路径基址：规则里的相对 `path` 从哪个目录起算。取值与旧版 `base` 字段一致。
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum RuleBase {
    /// `%LOCALAPPDATA%`
    LocalAppData,
    /// `%APPDATA%`
    AppData,
    /// `%USERPROFILE%\AppData\LocalLow`
    LocalLow,
    /// `%USERPROFILE%`
    UserProfile,
    /// `%WINDIR%`
    Windows,
    /// `%PROGRAMDATA%`
    ProgramData,
    /// 系统盘根目录，运行时推导，不写死盘符。
    DriveRoot,
    /// 桌面。按 Known Folder 解析，文件夹被重定向时也正确。
    Desktop,
    /// 文档。
    Documents,
    /// 下载。
    Downloads,
    /// 图片。
    Pictures,
    /// 音乐。
    Music,
    /// 视频。
    Videos,
}

impl RuleBase {
    /// 写在规则数据里的名字。
    pub fn label(self) -> &'static str {
        match self {
            RuleBase::LocalAppData => "localAppData",
            RuleBase::AppData => "appData",
            RuleBase::LocalLow => "localLow",
            RuleBase::UserProfile => "userProfile",
            RuleBase::Windows => "windows",
            RuleBase::ProgramData => "programData",
            RuleBase::DriveRoot => "driveRoot",
            RuleBase::Desktop => "desktop",
            RuleBase::Documents => "documents",
            RuleBase::Downloads => "downloads",
            RuleBase::Pictures => "pictures",
            RuleBase::Music => "music",
            RuleBase::Videos => "videos",
        }
    }

    /// 系统目录下的基址，读写通常需要管理员权限。
    pub fn is_system(self) -> bool {
        matches!(
            self,
            RuleBase::Windows | RuleBase::ProgramData | RuleBase::DriveRoot
        )
    }
}

/// 风险等级，取值与旧版 `risk` 字段一致。
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, PartialOrd, Ord, Serialize, Deserialize)]
#[serde(rename_all = "lowercase")]
pub enum RiskLevel {
    /// 可直接再生成的缓存，默认勾选。
    Safe,
    /// 删除有副作用或取决于使用习惯，默认不勾选。
    Warn,
    /// 可能造成不可恢复的后果，默认不勾选，必须二次确认。
    Danger,
}

impl RiskLevel {
    pub fn label(self) -> &'static str {
        match self {
            RiskLevel::Safe => "安全",
            RiskLevel::Warn => "需注意",
            RiskLevel::Danger => "高风险",
        }
    }

    /// 旧版语义：只有“安全”档允许默认勾选。
    pub fn default_selected(self) -> bool {
        matches!(self, RiskLevel::Safe)
    }
}

/// 目标类型。
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default, Serialize, Deserialize)]
#[serde(rename_all = "lowercase")]
pub enum RuleKind {
    /// 目录，缺省值。
    #[default]
    Path,
    /// 单个文件。
    File,
    /// 由引擎内置的特殊处理器执行，`path` 为空。
    Special,
}

/// 清理动作。
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum CleanAction {
    /// 删除目标目录的内容，再尝试移除空目录本身，缺省值。
    #[default]
    Directory,
    /// 只删除匹配 `filesPatterns` 的文件，目录结构保留。
    Files,
    /// 执行 `command` 指定的外部命令。
    Command,
    /// 只统计体积并展示，绝不删除。
    ReportOnly,
}

/// 一条清理规则。字段与旧版 `rules.default.json` 的条目一一对应，缺省字段可以省略。
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct CleaningRule {
    pub name: String,
    /// agent 目录里的条目不带分类，沿用所属 agent 的分类，所以允许缺省。
    #[serde(default)]
    pub category: String,
    #[serde(default)]
    pub base: Option<RuleBase>,
    /// 相对 `base` 的路径，反斜杠分隔，可含 `*` / `?` 通配符。
    #[serde(default)]
    pub path: Option<String>,
    #[serde(default)]
    pub desc: String,
    pub risk: RiskLevel,
    #[serde(default)]
    pub kind: RuleKind,
    #[serde(default)]
    pub clean: CleanAction,
    /// 仅 `clean = files` 时生效，如 `["*.log", "thumbcache_*"]`。
    #[serde(default)]
    pub files_patterns: Vec<String>,
    /// 只处理最后修改时间早于 N 天的文件。
    #[serde(default)]
    pub min_age_days: Option<u32>,
    /// `clean = files` 时是否递归子目录。
    #[serde(default)]
    pub recursive: bool,
    /// 跳过体积统计，用于 DISM 这类无法事先计量的目标。
    #[serde(default)]
    pub skip_size: bool,
    /// 不参与默认勾选，也不被“全选安全项”选中。
    #[serde(default)]
    pub never_auto_check: bool,
    #[serde(default)]
    pub command: Option<String>,
    #[serde(default)]
    pub command_timeout_ms: Option<u64>,
    /// 其中任一进程正在运行时整条规则跳过。进程名不含扩展名，不区分大小写。
    #[serde(default)]
    pub guard_processes: Vec<String>,
    /// agent 目录里条目的分类标记，如 `sessions`，仅用于展示。
    #[serde(default)]
    pub class: Option<String>,
}

impl CleaningRule {
    /// 外部命令的时限，缺省 10 分钟，与旧版一致。
    pub fn timeout(&self) -> Duration {
        Duration::from_millis(self.command_timeout_ms.unwrap_or(600_000))
    }
}

/// 规则来自哪份数据。
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "lowercase")]
pub enum RuleSource {
    /// 旧版沿用的内置规则。
    Builtin,
    /// 本次重构新增的规则。
    Extra,
    /// 用户自定义或覆盖，`rules.user.json`。
    User,
    /// AI agent 目录编译出的规则。
    Agent,
    /// 特征识别：不在任何清单里，按目录名与内容结构找出来的。
    Discovered,
}

/// `agents.catalog.json` 的顶层结构。
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
pub struct AgentCatalog {
    pub agents: Vec<AgentEntry>,
}

/// 一个 AI agent 的目录项。
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct AgentEntry {
    pub id: String,
    pub name: String,
    #[serde(default)]
    pub vendor: String,
    pub home_base: RuleBase,
    /// 相对 `homeBase` 的主目录，如 `.claude`。
    pub home: String,
    /// 任一文件存在才认为该 agent 已安装。
    #[serde(default)]
    pub detect: Vec<String>,
    /// 相对主目录、绝不允许删除的路径。
    #[serde(default)]
    pub never_touch: Vec<String>,
    pub items: Vec<CleaningRule>,
}

/// 绑定到绝对路径后、可以执行的规则。
#[derive(Debug, Clone, Serialize)]
pub struct Rule {
    /// 稳定且唯一的标识，形如 `builtin:12`、`extra:3`、`agent:claude-code:1`、`user:7`。
    pub id: String,
    pub spec: CleaningRule,
    pub source: RuleSource,
    /// 解析后的绝对目标。路径含通配符、一条规则展开成多个目录时会有多项。
    pub targets: Vec<PathBuf>,
    /// 绝不允许删除的绝对路径，来自 agent 目录的 `neverTouch`。
    pub never_touch: Vec<PathBuf>,
    /// 需要管理员权限才能完整清理。
    pub needs_admin: bool,
}

impl Rule {
    pub fn name(&self) -> &str {
        &self.spec.name
    }

    pub fn category(&self) -> &str {
        &self.spec.category
    }

    pub fn risk(&self) -> RiskLevel {
        self.spec.risk
    }

    /// 能否出现在可清理列表里。仅报告项和没有解析出目标的项不可选。
    pub fn is_selectable(&self) -> bool {
        !self.targets.is_empty() && self.spec.clean != CleanAction::ReportOnly
    }

    /// 扫描后是否允许默认勾选。
    pub fn default_checked(&self, elevated: bool) -> bool {
        self.is_selectable()
            && self.spec.risk.default_selected()
            && !self.spec.never_auto_check
            && (elevated || !self.needs_admin)
    }
}
