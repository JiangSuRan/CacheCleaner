//! 审计日志：%LOCALAPPDATA%\CleanX\logs\clean-YYYYMMDD.log。
//! 「清理效果不理想」类问题的第一手诊断材料。写入失败绝不影响清理流程。

use std::path::{Path, PathBuf};

use cleanx_model::{format_size, CleanReport, DeleteMode};

/// 审计日志目录（真实环境）。测试可传入临时目录直接调用 `record_clean`。
pub fn log_dir() -> Option<PathBuf> {
    dirs::data_local_dir().map(|dir| dir.join("CleanX").join("logs"))
}

fn write_lines(dir: &Path, lines: &[String]) {
    let stamp = chrono::Local::now().format("%Y%m%d").to_string();
    let path = dir.join(format!("clean-{stamp}.log"));
    let text = lines.join("\n") + "\n";
    // 追加写；失败静默（不影响清理流程）
    let _ = std::fs::create_dir_all(dir);
    use std::io::Write;
    if let Ok(mut file) = std::fs::OpenOptions::new().create(true).append(true).open(&path) {
        let _ = file.write_all(text.as_bytes());
    }
}

/// 记录一次清理会话。每条规则的说明只留前几条，由 `failure_samples` 封顶（每组 3 条、总计 500 条）。
pub fn record_clean(dir: &Path, report: &CleanReport, failure_samples: &[String]) {
    let mut lines = Vec::new();
    let now = chrono::Local::now().format("%Y-%m-%d %H:%M:%S").to_string();
    let mode_label = match report.mode {
        DeleteMode::RecycleBin => "回收站",
        DeleteMode::Permanent => "永久删除",
    };
    // 以卷容量的真实变化为准，各项之和只是参考。
    let delta = report.disk_free_delta();
    let change = format!(
        "{} {}",
        if delta >= 0 { "增加" } else { "减少" },
        format_size(delta.unsigned_abs())
    );
    lines.push(format!(
        "[{now}] === 清理：{} 项，模式 {}{}，磁盘可用 {} -> {}（{change}）===",
        report.items.len(),
        mode_label,
        if report.dry_run { "，预览模式未删除" } else { "" },
        format_size(report.disk_before.free),
        format_size(report.disk_after.free),
    ));
    for item in &report.items {
        let mut parts = vec![format!("释放 {}", cleanx_model::format_size(item.bytes_freed))];
        if item.files_locked > 0 {
            parts.push(format!("占用 {}", item.files_locked));
        }
        if item.failed > 0 {
            parts.push(format!("失败 {}", item.failed));
        }
        if item.files_kept > 0 {
            parts.push(format!("保留 {}", item.files_kept));
        }
        parts.push(item.status.label().to_string());
        lines.push(format!(
            "  {} ({}): {}",
            item.name,
            item.rule_id,
            parts.join("，")
        ));
    }
    if !failure_samples.is_empty() {
        lines.push(format!("  失败样例 {} 条：", failure_samples.len()));
        for sample in failure_samples {
            lines.push(format!("    {sample}"));
        }
    }
    write_lines(dir, &lines);
}
