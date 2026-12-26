//! 特殊规则：回收站与 WinSxS。这两条不走通用的“按路径删除”，各有专门的计量与执行方式。

use std::path::PathBuf;
use std::time::{Instant, SystemTime};

use cleanx_model::{FileSample, Rule, RuleSource, RuleStat};

use crate::catalog::SpecialKind;
use crate::scan::{measure_dir, Entry, Measure, Tally};
use crate::sysctx::SystemCtx;

/// 最多保留多少个“体积最大的文件”样本。
const MAX_SAMPLES: usize = 20;

pub(crate) fn push_sample(samples: &mut Vec<FileSample>, sample: FileSample) {
    if samples.len() >= MAX_SAMPLES && samples.last().map_or(false, |last| last.size >= sample.size) {
        return;
    }
    samples.push(sample);
    if samples.len() > MAX_SAMPLES {
        samples.sort_by(|a, b| b.size.cmp(&a.size));
        samples.truncate(MAX_SAMPLES);
    }
}

/// 把样本按体积降序排好，并给每个样本写上判定原因。
pub(crate) fn finalize_samples(mut samples: Vec<FileSample>, reason: &str) -> Vec<FileSample> {
    samples.sort_by(|a, b| b.size.cmp(&a.size));
    for sample in &mut samples {
        sample.reason = reason.to_string();
    }
    samples
}

pub(crate) fn join_reason(parts: &[String]) -> String {
    parts
        .iter()
        .filter(|part| !part.is_empty())
        .cloned()
        .collect::<Vec<_>>()
        .join("；")
}

/// 这条规则实际采用的保留天数。
///
/// 目标目录名为 Temp 的规则取“规则自带天数”与“临时文件保留天数”中较大的那个，
/// 所以把设置调大一定更保守，调小也不会低于规则自己写的下限。其它规则只看自带的 `min_age_days`。
/// 特征识别出的临时目录（名字可能是 Temp、Tmp 等）同样套用临时文件保留天数。
pub(crate) fn min_age_days(rule: &Rule, temp_retention_days: u32) -> Option<u32> {
    let discovered = rule.source == RuleSource::Discovered;
    let is_temp = rule.targets.iter().any(|target| {
        target.file_name().map_or(false, |name| {
            let name = name.to_string_lossy();
            name.eq_ignore_ascii_case("Temp")
                || (discovered
                    && crate::discover::classify(&name) == Some(crate::discover::Kind::Temp))
        })
    });
    let own = rule.spec.min_age_days.unwrap_or(0);
    let days = if is_temp {
        own.max(temp_retention_days)
    } else {
        own
    };
    (days > 0).then_some(days)
}

/// 保留期分界线：最后修改时间不早于它的文件保留。`None` 表示不设保留期。
pub(crate) fn cutoff_for(rule: &Rule, temp_retention_days: u32) -> Option<i64> {
    let days = min_age_days(rule, temp_retention_days)?;
    let now = SystemTime::now()
        .duration_since(SystemTime::UNIX_EPOCH)
        .ok()?
        .as_millis() as i64;
    Some(now - i64::from(days) * 86_400_000)
}

/// 其它规则共用的基础统计。
pub(crate) fn base_stat(
    rule: &Rule,
    targets: Vec<PathBuf>,
    tally: Tally,
    started: Instant,
) -> RuleStat {
    RuleStat {
        rule_id: rule.id.clone(),
        name: rule.spec.name.clone(),
        category: rule.spec.category.clone(),
        desc: rule.spec.desc.clone(),
        risk: rule.spec.risk,
        action: rule.spec.clean,
        targets,
        size: tally.size,
        file_count: tally.files,
        kept_size: tally.kept_bytes,
        elapsed: started.elapsed(),
        incomplete: tally.incomplete,
        selectable: true,
        default_checked: false,
        blocked: None,
        reason: rule.spec.desc.clone(),
        samples: Vec::new(),
        never_auto_check: rule.spec.never_auto_check,
        needs_admin: rule.needs_admin,
    }
}

/// 特殊规则的扫描计量。
pub(crate) fn scan_special(rule: &Rule, ctx: &SystemCtx, started: Instant) -> Option<RuleStat> {
    match crate::catalog::special_kind(&rule.spec)? {
        SpecialKind::RecycleBin => {
            let measure = Measure::new(None, ctx);
            let mut samples: Vec<FileSample> = Vec::new();
            let mut tally = Tally::default();
            for target in &rule.targets {
                if !target.exists() {
                    continue;
                }
                tally.add(measure_dir(target, &measure, &mut |entry: &Entry, _, _| {
                    push_sample(
                        &mut samples,
                        FileSample {
                            path: entry.path.clone(),
                            size: entry.len,
                            modified: entry.modified,
                            is_dir: false,
                            reason: String::new(),
                        },
                    );
                }));
            }
            let mut stat = base_stat(rule, rule.targets.clone(), tally, started);
            stat.samples = finalize_samples(samples, "回收站里的文件");
            stat.never_auto_check = true;
            stat.default_checked = false;
            stat.reason = join_reason(&[
                rule.spec.desc.clone(),
                "清空后无法从回收站找回".to_string(),
            ]);
            stat.blocked = if rule.needs_admin && !ctx.elevated {
                Some("需要管理员权限".to_string())
            } else if stat.size == 0 {
                Some("回收站是空的".to_string())
            } else {
                None
            };
            stat.selectable = stat.blocked.is_none();
            Some(stat)
        }
        SpecialKind::WinSxS => {
            // DISM 组件清理无法预先计量，只能事后看磁盘变化。
            let empty = Tally::default();
            let mut stat = base_stat(rule, Vec::new(), empty, started);
            stat.needs_admin = true;
            stat.never_auto_check = true;
            stat.reason = join_reason(&[
                rule.spec.desc.clone(),
                "由 Windows 自带的 DISM 执行组件清理，不直接删文件".to_string(),
                "无法预先计量，耗时可能较长".to_string(),
            ]);
            stat.blocked = if ctx.elevated { None } else { Some("需要管理员权限".to_string()) };
            stat.selectable = ctx.elevated;
            Some(stat)
        }
    }
}
