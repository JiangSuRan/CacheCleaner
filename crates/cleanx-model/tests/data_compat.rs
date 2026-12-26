//! 契约必须能原样读入随程序发布的规则数据。数据文件与解析结构分开维护，
//! 任何一边改动让另一边读不进来，这个测试会先报错。

use std::path::PathBuf;

use cleanx_model::{AgentCatalog, CleaningRule, RuleBase};

fn data_dir() -> PathBuf {
    PathBuf::from(env!("CARGO_MANIFEST_DIR"))
        .join("..")
        .join("cleanx-core")
        .join("data")
}

fn load_rules(file: &str) -> Vec<CleaningRule> {
    let path = data_dir().join(file);
    let bytes = std::fs::read(&path).unwrap_or_else(|error| panic!("读不到 {}: {error}", path.display()));
    serde_json::from_slice(&bytes)
        .unwrap_or_else(|error| panic!("{} 不是合法的规则数组: {error}", path.display()))
}

#[test]
fn builtin_rules_parse() {
    let rules = load_rules("rules.default.json");
    assert!(rules.len() >= 150, "内置规则应有 150 条以上，实际 {}", rules.len());
    for rule in &rules {
        assert!(!rule.name.trim().is_empty(), "规则缺少名称: {rule:?}");
        assert!(!rule.category.trim().is_empty(), "{} 缺少分类", rule.name);
        if rule.base.is_none() {
            assert!(
                rule.path.is_none(),
                "{} 没有基址却写了路径，解析时会指向当前目录",
                rule.name
            );
        }
        if rule.base.is_some() {
            assert!(rule.path.is_some(), "{} 有基址却没有路径", rule.name);
        }
    }
}

#[test]
fn extra_rules_parse_and_are_well_formed() {
    let rules = load_rules("rules.extra.json");
    for rule in &rules {
        assert_ne!(rule.risk, cleanx_model::RiskLevel::Safe, "新增规则先按保守档位收录: {}", rule.name);
        let base = rule
            .base
            .unwrap_or_else(|| panic!("{} 缺少 base", rule.name));
        assert_ne!(base, RuleBase::DriveRoot, "{} 不应直接以系统盘根为基址", rule.name);
        let path = rule
            .path
            .as_deref()
            .unwrap_or_else(|| panic!("{} 缺少 path", rule.name));
        let mut segments = path.split('\\');
        let first = segments.next().unwrap_or_default();
        assert!(
            first.chars().any(|ch| ch != '*' && ch != '?'),
            "{} 的 path 第一级不能只有通配符，至少要带一个确定的字符",
            rule.name
        );
        assert!(
            segments.all(|segment| !segment.is_empty()),
            "{} 的 path 含有空路径段: {path}",
            rule.name
        );
        assert!(
            rule.desc.trim().len() >= 12,
            "{} 的 desc 要写清依据和副作用",
            rule.name
        );
    }
}

#[test]
fn rule_names_are_unique() {
    let mut names: Vec<String> = Vec::new();
    for file in ["rules.default.json", "rules.extra.json"] {
        names.extend(load_rules(file).into_iter().map(|rule| rule.name));
    }
    let mut sorted = names.clone();
    sorted.sort();
    let duplicates: Vec<String> = sorted
        .windows(2)
        .filter(|pair| pair[0] == pair[1])
        .map(|pair| pair[0].clone())
        .collect();
    assert!(duplicates.is_empty(), "规则名重复: {duplicates:?}");
}

#[test]
fn agent_catalog_parses() {
    let path = data_dir().join("agents.catalog.json");
    let catalog: AgentCatalog = serde_json::from_slice(&std::fs::read(&path).unwrap()).unwrap();
    assert!(catalog.agents.len() >= 15, "agent 目录应有 15 项以上");
    for agent in &catalog.agents {
        assert!(!agent.id.is_empty());
        assert!(!agent.home.is_empty(), "{} 缺少主目录", agent.id);
    }
}
