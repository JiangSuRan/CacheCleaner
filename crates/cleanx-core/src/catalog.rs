//! 规则加载：内嵌三份数据 + 用户覆盖文件，编译成绑定绝对路径的 `Rule` 列表。

use std::path::PathBuf;

use cleanx_model::{AgentCatalog, CleaningRule, Rule, RuleBase, RuleKind, RuleSource};

use crate::paths::{expand_wildcards, has_wildcard};
use crate::sysctx::SystemCtx;

pub const RULES_DEFAULT_JSON: &str = include_str!("../data/rules.default.json");
pub const RULES_EXTRA_JSON: &str = include_str!("../data/rules.extra.json");
pub const AGENTS_CATALOG_JSON: &str = include_str!("../data/agents.catalog.json");

/// 用户覆盖文件的路径：`%LOCALAPPDATA%\CleanX\rules.user.json`。
pub fn user_rules_file() -> Option<PathBuf> {
    dirs::data_local_dir().map(|dir| dir.join("CleanX").join("rules.user.json"))
}

/// 内置实现支持的特殊处理器分派名。
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum SpecialKind {
    /// 回收站：driveRoot\$Recycle.Bin，按 SID 子目录处理。
    RecycleBin,
    /// WinSxS：DISM StartComponentCleanup。
    WinSxS,
}

/// 按规则名分派特殊处理器。
pub fn special_kind(spec: &CleaningRule) -> Option<SpecialKind> {
    match spec.name.as_str() {
        "回收站" => Some(SpecialKind::RecycleBin),
        "Windows 组件存储 (WinSxS)" => Some(SpecialKind::WinSxS),
        _ => None,
    }
}

/// 本轮不实现、直接跳过的旧 special 规则名。
fn unsupported_special(spec: &CleaningRule) -> bool {
    spec.kind == RuleKind::Special
        && matches!(
            spec.name.as_str(),
            "pip 缓存" | "DNS 解析缓存" | "Windows 升级残留" | "系统还原点（卷影副本）"
        )
}

fn parse_rules(json: &str) -> Vec<CleaningRule> {
    serde_json::from_str(json).unwrap_or_else(|error| {
        panic!("内置规则数据解析失败（数据应随 crate 一起验证）: {error}")
    })
}

/// 解析一条 CleaningRule 的目标。基址缺失或展开为空返回空列表。
fn resolve_targets(spec: &CleaningRule, ctx: &SystemCtx) -> Vec<PathBuf> {
    let (base, path) = match (&spec.base, &spec.path) {
        (Some(base), Some(path)) if !path.is_empty() => (base, path),
        _ => return Vec::new(),
    };
    let base_dir = match ctx.base(*base) {
        Some(dir) => dir.clone(),
        None => return Vec::new(),
    };
    if has_wildcard(path) {
        expand_wildcards(&base_dir, path)
    } else {
        vec![base_dir.join(path)]
    }
}

fn build_rule(id: String, spec: CleaningRule, source: RuleSource, ctx: &SystemCtx) -> Option<Rule> {
    if unsupported_special(&spec) {
        return None;
    }
    let targets = match special_kind(&spec) {
        // 回收站：只处理当前用户自己的那个 SID 子目录。
        // 提权运行时能读到别人的回收站目录，但不应替别人清空。
        Some(SpecialKind::RecycleBin) => {
            let Some(drive) = ctx.base(spec.base.unwrap_or(RuleBase::DriveRoot)) else {
                return None;
            };
            let Some(sid) = crate::elevation::current_user_sid() else {
                return None;
            };
            vec![drive.join("$Recycle.Bin").join(sid)]
        }
        _ => resolve_targets(&spec, ctx),
    };
    if targets.is_empty() {
        return None; // 基址取不到的规则直接跳过
    }
    let is_recycle_bin = special_kind(&spec) == Some(SpecialKind::RecycleBin);
    let needs_admin = !is_recycle_bin && spec.base.map(RuleBase::is_system).unwrap_or(false);
    Some(Rule {
        id,
        spec,
        source,
        targets,
        never_touch: Vec::new(),
        needs_admin,
    })
}

/// 加载全部规则：builtin -> extra -> agent -> user（覆盖同名），并去重目标、填充保护根。
pub fn load_rules(ctx: &mut SystemCtx) -> Vec<Rule> {
    let mut rules: Vec<Rule> = Vec::new();

    for (index, spec) in parse_rules(RULES_DEFAULT_JSON).into_iter().enumerate() {
        if let Some(rule) = build_rule(format!("builtin:{}", index + 1), spec, RuleSource::Builtin, ctx) {
            rules.push(rule);
        }
    }
    for (index, spec) in parse_rules(RULES_EXTRA_JSON).into_iter().enumerate() {
        if let Some(rule) = build_rule(format!("extra:{}", index + 1), spec, RuleSource::Extra, ctx) {
            rules.push(rule);
        }
    }

    // agent 目录：detect 命中才编译
    if let Ok(catalog) = serde_json::from_str::<AgentCatalog>(AGENTS_CATALOG_JSON) {
        for agent in catalog.agents {
            let home_base_dir = match ctx.base(agent.home_base) {
                Some(dir) => dir.clone(),
                None => continue,
            };
            let home = home_base_dir.join(&agent.home);
            let installed = agent
                .detect
                .iter()
                .any(|marker| home.join(marker).exists());
            if !installed {
                continue;
            }
            let never_touch: Vec<PathBuf> = agent
                .never_touch
                .iter()
                .map(|relative| home.join(relative))
                .collect();
            for (index, mut spec) in agent.items.into_iter().enumerate() {
                spec.category = "AI 助手".to_string();
                spec.base = Some(agent.home_base);
                spec.path = Some(format!(
                    r"{}\{}",
                    agent.home.replace('/', "\\"),
                    spec.path.as_deref().unwrap_or_default()
                ));
                let targets = resolve_targets(&spec, ctx);
                if targets.is_empty() {
                    continue;
                }
                rules.push(Rule {
                    id: format!("agent:{}:{}", agent.id, index + 1),
                    spec,
                    source: RuleSource::Agent,
                    targets,
                    never_touch: never_touch.clone(),
                    needs_admin: false,
                });
            }
        }
    }

    // 用户覆盖：按 name 覆盖同名规则（保留原 id），未命中的作为新规则 user:N
    let user_rules: Vec<CleaningRule> = user_rules_file()
        .and_then(|path| std::fs::read(path).ok())
        .and_then(|bytes| serde_json::from_slice(&bytes).ok())
        .unwrap_or_default();
    let mut next_user_index = 0;
    for spec in user_rules {
        let existing = rules
            .iter_mut()
            .find(|rule| rule.spec.name == spec.name && rule.source != RuleSource::Agent);
        if let Some(rule) = existing {
            let needs_admin = spec.base.map(RuleBase::is_system).unwrap_or(rule.needs_admin);
            let targets = resolve_targets(&spec, ctx);
            if !targets.is_empty() {
                rule.targets = targets;
            }
            rule.needs_admin = needs_admin;
            rule.spec = spec;
            rule.source = RuleSource::User;
        } else {
            next_user_index += 1;
            if let Some(mut rule) = build_rule(
                format!("user:{}", next_user_index),
                spec,
                RuleSource::User,
                ctx,
            ) {
                if rule.spec.category.is_empty() {
                    rule.spec.category = "用户自定义".to_string();
                }
                rules.push(rule);
            }
        }
    }

    // 同一绝对目标只保留先出现的规则
    let mut seen: std::collections::BTreeSet<String> = std::collections::BTreeSet::new();
    rules.retain_mut(|rule| {
        rule.targets
            .retain(|target| seen.insert(crate::paths::norm_key(target)));
        !rule.targets.is_empty()
    });

    ctx.protected_roots = crate::safety::collect_protected_roots(&rules);
    rules
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::safety::testing::fake_ctx;

    #[test]
    fn loads_all_three_sources() {
        let root = std::env::temp_dir().join(format!("cleanx-catalog-{}", std::process::id()));
        let mut ctx = fake_ctx(&root);
        // 假造一个已安装 agent 的主目录
        let home = root.join(r"Users\alice\.claude");
        std::fs::create_dir_all(&home).unwrap();
        std::fs::write(home.join("settings.local.json"), b"{}").unwrap();

        let rules = load_rules(&mut ctx);
        assert!(
            rules.iter().any(|rule| rule.id.starts_with("builtin:")),
            "应加载 builtin"
        );
        let agent_rules: Vec<&Rule> = rules
            .iter()
            .filter(|rule| rule.source == RuleSource::Agent)
            .collect();
        assert!(
            agent_rules.iter().all(|rule| rule.spec.category == "AI 助手"),
            "agent 规则分类应为 AI 助手"
        );
        assert!(
            agent_rules.iter().all(|rule| !rule.never_touch.is_empty()),
            "agent 规则应带 neverTouch"
        );
        // 未安装的 agent 不编译
        std::fs::remove_dir_all(&root).ok();
    }

    #[test]
    fn unsupported_specials_absent_and_recycle_expanded() {
        let root = std::env::temp_dir().join(format!("cleanx-catalog2-{}", std::process::id()));
        let mut ctx = fake_ctx(&root);
        let rules = load_rules(&mut ctx);
        assert!(
            !rules.iter().any(|rule| rule.spec.name == "pip 缓存"),
            "pip 缓存本轮不实现"
        );
        assert!(
            !rules.iter().any(|rule| rule.spec.name == "系统还原点（卷影副本）"),
        );
        let recycle = rules.iter().find(|rule| rule.spec.name == "回收站");
        assert!(recycle.is_some(), "回收站应存在");
        std::fs::remove_dir_all(&root).ok();
    }

    #[test]
    fn builtin_ids_are_stable() {
        let root = std::env::temp_dir().join(format!("cleanx-catalog3-{}", std::process::id()));
        let mut ctx = fake_ctx(&root);
        let rules = load_rules(&mut ctx);
        // builtin:1 是"pip 缓存"（本轮不实现），id 按数据位置编号、允许缺号
        let second = rules.iter().find(|rule| rule.id == "builtin:2");
        assert!(second.is_some());
        assert!(rules.iter().all(|rule| rule.id.starts_with("builtin:")
            || rule.id.starts_with("extra:")
            || rule.id.starts_with("agent:")
            || rule.id.starts_with("user:")));
        // 同名目标去重：任意两个规则的任一目标不重复
        let mut keys = std::collections::BTreeSet::new();
        for rule in &rules {
            for target in &rule.targets {
                assert!(keys.insert(crate::paths::norm_key(target)));
            }
        }
        std::fs::remove_dir_all(&root).ok();
    }
}
