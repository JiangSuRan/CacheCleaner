//! 进程名快照。进程守卫用：扫描开始取一次，清理前复查一次。

use std::collections::BTreeSet;

/// 取当前全部进程名：去扩展名、转小写。失败时返回空集合（守卫按未命中处理）。
pub fn snapshot_process_names() -> BTreeSet<String> {
    use sysinfo::{ProcessRefreshKind, RefreshKind, System};
    let mut system = System::new();
    system.refresh_specifics(
        RefreshKind::new().with_processes(ProcessRefreshKind::new()),
    );
    system
        .processes()
        .values()
        .filter_map(|process| {
            let name = process.name().to_string_lossy().to_string();
            match name.rfind('.') {
                // 只去掉扩展名（常见 3-4 位），名字本身带点的不误伤
                Some(pos) if name.len() - pos <= 5 => Some(name[..pos].to_lowercase()),
                _ => Some(name.to_lowercase()),
            }
        })
        .collect()
}

/// `guards` 里第一个正在运行的进程名，原样返回，用来写进“某某正在运行，已跳过”。
pub fn first_running<'a>(snapshot: &BTreeSet<String>, guards: &'a [String]) -> Option<&'a str> {
    guards
        .iter()
        .map(String::as_str)
        .find(|name| snapshot.contains(&name.to_lowercase()))
}

/// `guards` 里任一进程名在快照中即命中（大小写不敏感）。
pub fn any_running(snapshot: &BTreeSet<String>, guards: &[String]) -> bool {
    first_running(snapshot, guards).is_some()
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn guard_matching() {
        let mut snapshot = BTreeSet::new();
        snapshot.insert("chrome".to_string());
        snapshot.insert("code".to_string());
        assert!(any_running(&snapshot, &["chrome".into()]));
        assert!(any_running(&snapshot, &["CHROME".into()]));
        assert!(!any_running(&snapshot, &["firefox".into()]));
        assert!(!any_running(&snapshot, &[]));
    }
}
