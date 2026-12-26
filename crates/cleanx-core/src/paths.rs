//! 路径基址解析、通配展开与长路径处理。

use std::path::{Component, Path, PathBuf};

use cleanx_model::RuleBase;

/// 解析规则基址为绝对路径。取不到的基址返回 `None`，对应规则直接跳过。
pub fn resolve_base(base: RuleBase) -> Option<PathBuf> {
    match base {
        RuleBase::LocalAppData => dirs::data_local_dir(),
        RuleBase::AppData => dirs::data_dir(),
        RuleBase::UserProfile => dirs::home_dir(),
        RuleBase::LocalLow => dirs::home_dir().map(|home| home.join("AppData").join("LocalLow")),
        RuleBase::Windows => std::env::var_os("WINDIR").map(PathBuf::from),
        RuleBase::ProgramData => std::env::var_os("PROGRAMDATA").map(PathBuf::from),
        RuleBase::DriveRoot => Some(system_drive_root()),
        RuleBase::Desktop => dirs::desktop_dir(),
        RuleBase::Documents => dirs::document_dir(),
        RuleBase::Downloads => dirs::download_dir(),
        RuleBase::Pictures => dirs::picture_dir(),
        RuleBase::Music => dirs::audio_dir(),
        RuleBase::Videos => dirs::video_dir(),
    }
}

/// 系统盘根目录，如 `C:\`。来自 `%SystemDrive%`，缺省 `C:`。
pub fn system_drive_root() -> PathBuf {
    let drive = std::env::var("SystemDrive").unwrap_or_else(|_| "C:".to_string());
    PathBuf::from(drive).join("\\")
}

/// 系统盘符，如 `C:`。
pub fn system_drive() -> String {
    std::env::var("SystemDrive").unwrap_or_else(|_| "C:".to_string())
}

/// 相对路径里是否含通配符。
pub fn has_wildcard(segment: &str) -> bool {
    segment.contains('*') || segment.contains('?')
}

/// 把 `path`（反斜杠或斜杠分隔、可含 `*` / `?`）逐段展开成存在的绝对路径。
/// 通配段按目录逐项匹配（大小写不敏感）；字面段直接拼接。
/// 没有匹配时返回空列表，按“目标不存在”处理。
pub fn expand_wildcards(base: &Path, path: &str) -> Vec<PathBuf> {
    let mut current: Vec<PathBuf> = vec![base.to_path_buf()];
    let mut iter: Box<dyn Iterator<Item = &str>> = Box::new(path.split('\\'));
    if path.contains('/') {
        iter = Box::new(path.split(['\\', '/']));
    }
    for segment in iter {
        if segment.is_empty() || segment == "." {
            continue;
        }
        let mut next = Vec::new();
        if has_wildcard(segment) {
            let matcher = globset::GlobBuilder::new(segment)
                .case_insensitive(true)
                .literal_separator(false)
                .build()
                .map(|glob| glob.compile_matcher());
            let matcher = match matcher {
                Ok(m) => m,
                Err(_) => return Vec::new(),
            };
            for dir in &current {
                if let Ok(entries) = std::fs::read_dir(dir) {
                    for entry in entries.flatten() {
                        let name = entry.file_name();
                        let name = name.to_string_lossy();
                        if matcher.is_match(std::path::Path::new(name.as_ref())) {
                            next.push(entry.path());
                        }
                    }
                }
            }
        } else {
            for dir in &current {
                next.push(dir.join(segment));
            }
        }
        current = next;
        if current.is_empty() {
            return current;
        }
    }
    current
}

/// Windows 长路径形式：绝对路径加 `\\?\` 前缀。
pub fn to_extended(path: &Path) -> PathBuf {
    let text = path.as_os_str().to_string_lossy();
    if text.starts_with(r"\\?\") {
        path.to_path_buf()
    } else if path.is_absolute() {
        PathBuf::from(format!(r"\\?\{}", text.trim_end_matches('\\')))
    } else {
        path.to_path_buf()
    }
}

/// 展示用路径：去掉 `\\?\` 前缀。
pub fn display_path(path: &Path) -> String {
    let text = path.as_os_str().to_string_lossy().to_string();
    text.strip_prefix(r"\\?\").map(str::to_string).unwrap_or(text)
}

/// 规范化：统一小写、去掉尾部反斜杠，用于大小写不敏感的比较。
pub fn norm_key(path: &Path) -> String {
    let text = display_path(path);
    let text = text.trim_end_matches(['\\', '/']);
    text.replace('/', "\\").to_lowercase()
}

/// `path` 是否等于 `root` 或位于其之下（大小写不敏感）。
pub fn is_within_ci(path: &Path, root: &Path) -> bool {
    let full = norm_key(path);
    let parent = norm_key(root);
    if full.is_empty() || parent.is_empty() {
        return false;
    }
    full == parent || full.starts_with(&format!("{}\\", parent))
}

/// 路径段数（去掉盘符冒号后的分隔符计数），与 C# 的 `Split('\\').Length` 同口径。
/// `C:\a\b` -> 3，`C:\` -> 1。
pub fn depth(path: &Path) -> usize {
    norm_key(path).split('\\').count()
}

/// 目标是否绝对路径、不含 `.` / `..` 段。
pub fn is_clean_absolute(path: &Path) -> bool {
    if !path.is_absolute() {
        return false;
    }
    path.components().all(|c| {
        !matches!(
            c,
            Component::CurDir | Component::ParentDir
        )
    })
}

/// 元数据是否带重解析点属性。
///
/// 符号链接、目录联接点、OneDrive 按需文件的占位符都算。它们一律不跟随、不删除，
/// 与旧版“重解析点一律不动”一致；只看 `is_symlink()` 会漏掉后两类。
#[cfg(windows)]
pub fn is_reparse_meta(meta: &std::fs::Metadata) -> bool {
    use std::os::windows::fs::MetadataExt;
    const FILE_ATTRIBUTE_REPARSE_POINT: u32 = 0x0400;
    meta.file_attributes() & FILE_ATTRIBUTE_REPARSE_POINT != 0
}

#[cfg(not(windows))]
pub fn is_reparse_meta(meta: &std::fs::Metadata) -> bool {
    meta.file_type().is_symlink()
}

/// 路径本身（不跟随链接）是否为重解析点。取不到元数据时按“不是”处理。
pub fn is_reparse(path: &Path) -> bool {
    std::fs::symlink_metadata(path)
        .map(|meta| is_reparse_meta(&meta))
        .unwrap_or(false)
}

/// 任一祖先（不含自身）是链接或联接点。与旧版 `PathProtection.HasLinkedAncestor` 同义。
pub fn has_linked_ancestor(path: &Path) -> bool {
    let mut current = path.to_path_buf();
    loop {
        match current.parent() {
            Some(parent) => current = parent.to_path_buf(),
            None => return false,
        }
        let text = norm_key(&current);
        if text.len() <= 3 || text.ends_with(':') {
            return false;
        }
        if is_reparse(&current) {
            return true;
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn norm_and_within() {
        assert!(is_within_ci(Path::new(r"C:\A\b"), Path::new(r"c:\a")));
        assert!(!is_within_ci(Path::new(r"C:\Abb"), Path::new(r"c:\a")));
        assert!(is_within_ci(Path::new(r"c:\a"), Path::new(r"C:\A\")));
        assert_eq!(depth(Path::new(r"C:\a\b")), 3);
        assert_eq!(depth(Path::new(r"C:\")), 1);
    }

    #[test]
    fn extended_prefix_roundtrip() {
        let p = Path::new(r"C:\x\y");
        assert_eq!(display_path(&to_extended(p)), r"C:\x\y");
        assert_eq!(display_path(p), r"C:\x\y");
    }

    #[test]
    fn clean_absolute_rejects_dotdot() {
        assert!(!is_clean_absolute(Path::new(r"C:\a\..\b")));
        assert!(!is_clean_absolute(Path::new(r"a\b")));
        assert!(is_clean_absolute(Path::new(r"C:\a\b")));
    }

    #[test]
    fn wildcard_expansion_in_temp() {
        let dir = std::env::temp_dir().join(format!("cleanx-paths-{}", std::process::id()));
        let sub = dir.join("alpha").join("cache1");
        std::fs::create_dir_all(&sub).unwrap();
        std::fs::create_dir_all(dir.join("alpha").join("cache2")).unwrap();
        let hits = expand_wildcards(&dir, r"alpha\cache?");
        let keys: Vec<String> = hits.iter().map(|p| norm_key(p)).collect();
        assert!(keys.contains(&norm_key(&sub)));
        assert_eq!(hits.len(), 2);
        // 字面段不做存在性检查，按拼接返回；由调用方按“目标不存在”处理
        assert!(
            expand_wildcards(&dir, r"alpha\nothing\z")
                .iter()
                .all(|p| !p.exists())
        );
        std::fs::remove_dir_all(&dir).unwrap();
    }
}
